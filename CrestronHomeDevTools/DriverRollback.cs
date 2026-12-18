// Copyright (c) 2026 Neil Colvin. Licensed under the MIT License. See LICENSE.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CrestronHomeDevTools;

// Enabled by the console while it owns the processor lease. Low-level API calls
// neither access the operator's profile nor assume they own that lease.
internal sealed class DriverRollback (DriverUpdateTarget target, string directory, Action<string> report)
{
    internal sealed record Identity (int Device, string Model, string Name, int Room, int? Parent, string? ManagedId, string? Developer);
    internal sealed record Event (JsonElement Info, JsonElement? Trigger, JsonElement? Copy);
    internal sealed record State (Identity Identity, Dictionary<string,string?> Values, string[] Masked,
        JsonElement? Entity, Dictionary<string,Event> Events);
    internal sealed record Backup (int Schema, DriverUpdateTarget Target, string Original, string Older,
        State Before, State? Lower, Guid Cycle);
    internal sealed record Pending (string Path, Backup Backup, bool Downgrading);
    internal bool RestoreRequested { get; init; }

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes ("CrestronHomeDevTools/driver-rollback/v1");
    private const string Items = "cp.driverConfiguration:configurationItems";
    private const string First = "cp.driverConfiguration:getFirstConfigurationStep";
    private const string Apply = "cp.driverConfiguration:applyConfigurationStep";
    private static InvalidOperationException Stop (string reason) => new ("Driver rollback protection: " + reason);

    internal static DriverRollback ForConsole (ProcessorConnectionOptions options, Action<string> report, bool restore)
        => new (new (options.Host, options.HttpsPort, options.WebSocketPort,
            ProcessorConnection.NormalizePin (options.CertificateSha256) ?? ""),
            Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.LocalApplicationData),
                "CrestronHomeDevTools", "DriverRollbacks"), report) { RestoreRequested = restore };

    internal string FileFor (int id)
    {
        byte[] key = SHA256.HashData (JsonSerializer.SerializeToUtf8Bytes (new { target.Host, target.HttpsPort, id }));
        return Path.Combine (directory, Convert.ToHexString (key) + ".dpapi");
    }

    internal static Backup Read (string path)
    {
        if (!OperatingSystem.IsWindows ()) throw Stop ("Windows current-user encryption is required.");
        byte[] clear = ProtectedData.Unprotect (File.ReadAllBytes (path), Entropy, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<Backup> (clear) ?? throw Stop ("Empty backup."); }
        finally { CryptographicOperations.ZeroMemory (clear); }
    }

    internal static void Save (string path, Backup backup, bool replace)
    {
        if (!OperatingSystem.IsWindows ()) throw Stop ("Windows current-user encryption is required.");
        Directory.CreateDirectory (Path.GetDirectoryName (path)!);
        byte[] clear = JsonSerializer.SerializeToUtf8Bytes (backup);
        string tmp = path + "." + Guid.NewGuid ().ToString ("N") + ".tmp";
        try
        {
            byte[] encrypted = ProtectedData.Protect (clear, Entropy, DataProtectionScope.CurrentUser);
            using (var file = new FileStream (tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write (encrypted);
                file.Flush (true);
            }
            byte[] check = JsonSerializer.SerializeToUtf8Bytes (Read (tmp));
            try
            {
                if (!clear.AsSpan ().SequenceEqual (check)) throw Stop ("Encrypted backup failed verification.");
            }
            finally { CryptographicOperations.ZeroMemory (check); }
            File.Move (tmp, path, replace);
        }
        finally { CryptographicOperations.ZeroMemory (clear); }
    }

    internal async Task<List<Pending>> PrepareAsync (ConfigurationClient client, DriverUpdateEligibility scope, CancellationToken ct)
    {
        string from = scope.InstalledDriverVersion!, to = scope.AvailableDriverVersion!;
        bool down = DriverVersions.CheckDirection (from, to, true);
        if (RestoreRequested && (down || DriverVersions.Equal (from, to)))
            throw Stop ("--restore-backup requires a return upgrade.");
        if (scope.EligibleDeviceIds is not { Length: > 0 } ids || ids.Any (x => x <= 0) || ids.Distinct ().Count () != ids.Length)
            throw Stop ("Invalid device scope.");
        var pending = new List<Pending> ();
        foreach (int id in ids)
        {
            string path = FileFor (id);
            bool exists;
            try { File.GetAttributes (path); exists = true; }
            catch (FileNotFoundException) { exists = false; }
            catch (DirectoryNotFoundException) { exists = false; }
            if (!down && !exists)
            {
                if (RestoreRequested) throw Stop ($"No matching backup for device {id} in this Windows profile.");
                continue;
            }
            if (!OperatingSystem.IsWindows () || target.CertificateSha256.Length != 64 || !Path.IsPathFullyQualified (directory))
                throw Stop ("A pinned processor and a Windows user profile are required.");
            if (down)
            {
                if (exists) throw Stop ($"Device {id} already has a pending backup. Inspect {path} before another downgrade.");
                var before = await CaptureAsync (client, id, from, ct).ConfigureAwait (false);
                pending.Add (new (path, new (1, target, from, to, before, null, Guid.NewGuid ()), true));
            }
            else
            {
                Backup saved;
                try { saved = Read (path); }
                catch (Exception e) when (e is CryptographicException or JsonException or IOException)
                { throw Stop ($"Could not verify the encrypted backup for device {id}. Inspect {path}."); }
                if (saved.Schema != 1 || saved.Target != target || saved.Before.Identity.Device != id)
                    throw Stop ($"Backup identity mismatch for device {id}.");
                if (!RestoreRequested)
                {
                    report ($"Device {id} will upgrade without restoring. The backup will be archived.");
                    pending.Add (new (path, saved, false));
                    continue;
                }
                if (!DriverVersions.Equal (saved.Older, from) || !DriverVersions.Equal (saved.Original, to) || saved.Lower == null)
                    throw Stop ($"Device {id} has a different or incomplete rollback. Inspect {path} before proceeding.");
                var returning = await CaptureAsync (client, id, from, ct).ConfigureAwait (false);
                ValidateReturn (saved, returning);
                pending.Add (new (path, saved, false));
            }
        }
        // Inspect every instance before creating records for this swap.
        foreach (var item in pending.Where (x => x.Downgrading))
        {
            ct.ThrowIfCancellationRequested ();
            Save (item.Path, item.Backup, false);
            var before = item.Backup.Before;
            report ($"Saved device {before.Identity.Device} before downgrade. {before.Values.Count} settings, " +
                $"{before.Masked.Length} masked, {before.Events.Count} events. Backup {item.Path}");
        }
        return pending;
    }

    internal async Task CompleteAsync (ConfigurationClient client, List<Pending> pending, CancellationToken ct)
    {
        foreach (var item in pending)
        {
            var saved = item.Backup;
            int id = saved.Before.Identity.Device;
            if (Read (item.Path).Cycle != saved.Cycle) throw Stop ("Pending backup changed during the swap.");
            if (item.Downgrading)
            {
                var lower = await CaptureAsync (client, id, saved.Older, ct).ConfigureAwait (false);
                if (lower.Identity != saved.Before.Identity) throw Stop ("Device identity changed after downgrade.");
                Save (item.Path, saved with { Lower = lower }, true);
                report ($"Device {id} is on {saved.Older}. Use --restore-backup when upgrading directly to {saved.Original} with this Windows profile.");
                continue;
            }
            if (!RestoreRequested)
            {
                File.Move (item.Path, item.Path + "." + saved.Cycle.ToString ("N") + ".skipped");
                continue;
            }
            var current = await WaitForReturnAsync (client, saved.Before, saved.Original, ct).ConfigureAwait (false);
            await RestoreAsync (client, saved.Before, current, saved.Original, ct).ConfigureAwait (false);
            File.Move (item.Path, item.Path + "." + saved.Cycle.ToString ("N") + ".verified");
            report ($"Device {id} restored and verified. {saved.Before.Values.Count} readable settings, " +
                $"{saved.Before.Events.Count} event modes, {saved.Before.Events.Values.Count (e => e.Copy != null)} sequences. " +
                $"Masked fields excluded from verification: {saved.Before.Masked.Length}.");
        }
    }

    private static Dictionary<string,string?> Settings (JsonElement items, out string[] masked)
    {
        var values = new Dictionary<string,string?> (StringComparer.Ordinal);
        var hidden = new List<string> ();
        var ids = new HashSet<string> (StringComparer.Ordinal);
        foreach (var item in items.EnumerateArray ())
        {
            string key = item.GetProperty ("Id").GetString ()!;
            if (string.IsNullOrEmpty (key) || !ids.Add (key)) throw Stop ("Ambiguous configuration item.");
            var metadata = item.GetProperty ("Value");
            if (metadata.GetProperty ("ReadOnly").GetBoolean ()) continue;
            if (metadata.TryGetProperty ("Masked", out var mask) && mask.GetBoolean ()) { hidden.Add (key); continue; }
            var value = metadata.GetProperty ("CurrentValue");
            if (value.ValueKind is not (JsonValueKind.Null or JsonValueKind.String)) throw Stop ("Unsupported configuration value type.");
            values.Add (key, value.GetString ());
        }
        masked = hidden.Order (StringComparer.Ordinal).ToArray ();
        return values;
    }

    private static Task<JsonElement?> Call (ConfigurationClient client, string command, object parameters, CancellationToken ct)
        => client.ExecuteConfigurationCommandAsync ("v2/Programming", "cp.programming:" + command, parameters, ct);

    private static async Task<JsonElement> Query (ConfigurationClient client, string command, object parameters, CancellationToken ct)
        => await Call (client, command, parameters, ct).ConfigureAwait (false) ?? throw Stop ("Home omitted a programming response.");

    private static async Task<State> CaptureAsync (ConfigurationClient client, int id, string version, CancellationToken ct)
    {
        var d = await client.GetDeviceAsync (id, ct).ConfigureAwait (false) ?? throw Stop ("Missing device.");
        if (d.Id != id || d.Model == null || d.Name == null || d.LocationId == null ||
            !DriverVersions.Equal (d.PropertyValues["cp.driverInformation:version"].GetString (), version))
            throw Stop ("Device identity or installed version changed.");
        var identity = new Identity (id, d.Model, d.Name, d.LocationId.Value, d.ParentDeviceId, d.ManagedDeviceId,
            d.PropertyValues.TryGetValue ("cp.driverInformation:developer", out var developer) ? developer.GetString () : null);
        string[] masked = [];
        Dictionary<string,string?> values = [];
        if (d.PropertyValues.TryGetValue (Items, out var items)) values = Settings (items, out masked);
        else if (d.Commands.Contains (First) || d.Commands.Contains ("cp.driverConfiguration:applyConfiguration"))
            throw Stop ("Configuration is unavailable.");
        var events = new Dictionary<string,Event> (StringComparer.Ordinal);
        var entities = await Query (client, "getProgrammableEntitiesWithEvents", new { locationId = identity.Room }, ct).ConfigureAwait (false);
        var matches = entities.EnumerateArray ().Where (e => e.GetProperty ("Id").GetInt32 () == id).ToArray ();
        if (matches.Length == 0) return new (identity, values, masked, null, events);
        if (matches.Length != 1 || matches[0].GetProperty ("EntityType").GetString () != "Device")
            throw Stop ("Ambiguous programmable device.");
        var entity = matches[0];
        var groups = await Query (client, "getProgrammableEvents", new { programmableEntities = matches }, ct).ConfigureAwait (false);
        var group = groups.EnumerateArray ().Single ();
        if (group.GetProperty ("Entity").GetProperty ("Id").GetInt32 () != id) throw Stop ("Unexpected event owner.");
        foreach (var info in group.GetProperty ("Events").EnumerateArray ())
        {
            string key = info.GetProperty ("EventSource").GetString ()!;
            if (string.IsNullOrEmpty (key) || events.ContainsKey (key)) throw Stop ("Ambiguous event source.");
            var context = new { programmableEntity = entity, eventInfo = info };
            var mode = await Query (client, "getMode", context, ct).ConfigureAwait (false);
            switch (mode.GetProperty ("Type").GetString ())
            {
                case "None":
                    events.Add (key, new (info, null, null));
                    break;
                case "Sequence":
                    var triggers = await Query (client, "getModeTriggers", context, ct).ConfigureAwait (false);
                    if (triggers.GetArrayLength () != 1) throw Stop ("Only single-trigger sequences can be restored.");
                    var trigger = triggers[0];
                    var copy = await Query (client, "copyProgramming", new { sourceEntity = entity, sourceEvent = info, sourceGesture = trigger }, ct).ConfigureAwait (false);
                    try { ConfigurationProgramming.Validate (copy); }
                    catch (InvalidDataException) { throw Stop ("Unsupported programming. Only flat sequences can be restored."); }
                    events.Add (key, new (info, trigger, copy));
                    break;
                default: throw Stop ("Only unbound events and single-trigger flat sequences can be restored.");
            }
        }
        return new (identity, values, masked, entity, events);
    }

    private static bool Equal (Event a, Event b)
        => a.Info.GetProperty ("EventType").GetString () == b.Info.GetProperty ("EventType").GetString () &&
            (a.Copy == null ? b.Copy == null : b.Copy != null && JsonElement.DeepEquals (a.Trigger!.Value, b.Trigger!.Value) &&
                ConfigurationProgramming.SemanticallyEqual (a.Copy.Value, b.Copy.Value));

    internal static void ValidateReturn (Backup saved, State returning)
    {
        var lower = saved.Lower!;
        if (returning.Identity != saved.Before.Identity || lower.Identity != returning.Identity ||
            !lower.Masked.SequenceEqual (returning.Masked) || lower.Values.Count != returning.Values.Count ||
            lower.Values.Any (p => !returning.Values.TryGetValue (p.Key, out var value) || value != p.Value) ||
            lower.Events.Count != returning.Events.Count ||
            lower.Events.Any (p => !returning.Events.TryGetValue (p.Key, out var e) || !Equal (p.Value, e)))
            throw Stop ("Older-version settings, bindings or identity changed. Review the saved backup before upgrading.");
    }

    internal static string[] Check (State saved, State current)
    {
        if (current.Identity != saved.Identity || !saved.Masked.SequenceEqual (current.Masked) ||
            current.Values.Keys.Except (saved.Values.Keys).Any () || current.Events.Count != saved.Events.Count)
            throw Stop ("Returned device identity or schema differs. Backup retained.");
        var missing = new List<string> ();
        foreach (var (key, wanted) in saved.Events)
        {
            if (!current.Events.TryGetValue (key, out var found) ||
                found.Info.GetProperty ("EventType").GetString () != wanted.Info.GetProperty ("EventType").GetString ())
                throw Stop ("Missing or changed event. Backup retained.");
            if (Equal (wanted, found)) continue;
            if (found.Copy != null || wanted.Copy == null) throw Stop ("Conflicting event programming. Backup retained.");
            missing.Add (key);
        }
        return missing.ToArray ();
    }

    private static bool SettingsMatch (State saved, State current)
        => saved.Values.Count == current.Values.Count &&
            saved.Values.All (p => current.Values.TryGetValue (p.Key, out var now) && p.Value == now);

    // Loaded can precede publication of all the driver's programmable events.
    // Poll only reads. Never retry a configuration step or a programming write.
    private static async Task<State> WaitForReturnAsync (ConfigurationClient client, State saved, string version, CancellationToken ct,
        bool afterApply = false)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew ();
        while (true)
        {
            var now = await CaptureAsync (client, saved.Identity.Device, version, ct).ConfigureAwait (false);
            if (now.Identity != saved.Identity) throw Stop ("Device identity changed on return.");
            bool ready = now.Masked.SequenceEqual (saved.Masked) && now.Events.Count == saved.Events.Count &&
                saved.Events.Keys.All (now.Events.ContainsKey);
            if (ready && (!afterApply || SettingsMatch (saved, now)) &&
                (elapsed.Elapsed >= TimeSpan.FromSeconds (2) ||
                !saved.Events.Any (e => e.Value.Copy != null && now.Events[e.Key].Copy == null))) return now;
            if (elapsed.Elapsed >= TimeSpan.FromSeconds (10)) return now;
            await Task.Delay (400, ct).ConfigureAwait (false);
        }
    }

    private static async Task RestoreAsync (ConfigurationClient client, State saved, State current, string version, CancellationToken ct)
    {
        int id = saved.Identity.Device;
        var missing = Check (saved, current);
        if (!SettingsMatch (saved, current))
        {
            var step = await client.ExecuteDeviceCommandAsync (id, First, new { isReconfiguring = true }, ct).ConfigureAwait (false)
                ?? throw Stop ("No reconfiguration step was returned.");
            var available = Settings (step.GetProperty ("Items"), out var masked);
            if (!masked.SequenceEqual (saved.Masked) || !available.Keys.ToHashSet ().SetEquals (saved.Values.Keys) ||
                string.IsNullOrWhiteSpace (step.GetProperty ("Id").GetString ()) ||
                saved.Values.Values.Any (v => v == null) || step.GetProperty ("ConfigurationErrors").ValueKind != JsonValueKind.Null)
                throw Stop ("The writable configuration does not match a single saved step. Backup retained.");
            var result = await client.ExecuteDeviceCommandAsync (id, Apply, new {
                stepId = step.GetProperty ("Id").GetString (), configurationItemValues = saved.Values, isReconfiguring = true
            }, ct).ConfigureAwait (false);
            if (result is { ValueKind: not JsonValueKind.Null }) throw Stop ("Home did not confirm reconfiguration. Backup retained.");
            current = await WaitForReturnAsync (client, saved, version, ct, afterApply: true).ConfigureAwait (false);
            missing = Check (saved, current);
            if (!SettingsMatch (saved, current)) throw Stop ("Configuration readback differs. Backup retained.");
        }
        foreach (string key in missing)
        {
            var wanted = saved.Events[key];
            var info = current.Events[key].Info;
            var mode = await Query (client, "getMode", new { programmableEntity = current.Entity, eventInfo = info }, ct).ConfigureAwait (false);
            if (mode.GetProperty ("Type").GetString () != "None") throw Stop ("Event changed before paste. Backup retained.");
            await Call (client, "pasteProgramming", new { targetEntity = current.Entity, targetEvent = info,
                targetGesture = wanted.Trigger, copyPasteDto = wanted.Copy, pasteOptions = Array.Empty<string> () }, ct).ConfigureAwait (false);
            var copy = await Query (client, "copyProgramming", new { sourceEntity = current.Entity, sourceEvent = info,
                sourceGesture = wanted.Trigger }, ct).ConfigureAwait (false);
            if (!ConfigurationProgramming.SemanticallyEqual (wanted.Copy!.Value, copy)) throw Stop ("Paste readback differs. Backup retained.");
        }
        if (missing.Length > 0)
        {
            current = await CaptureAsync (client, id, version, ct).ConfigureAwait (false);
            if (Check (saved, current).Length != 0 || !SettingsMatch (saved, current))
                throw Stop ("Final readback differs. Backup retained.");
        }
    }
}
