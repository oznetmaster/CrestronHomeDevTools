// Copyright (c) 2026 Neil Colvin. Licensed under the MIT License. See LICENSE.
using System.Text;
using System.Text.Json;
using NUnit.Framework;

namespace CrestronHomeDevTools.Tests;

[TestFixture]
public sealed class DriverRollbackTests
{
    private string folder = null!;
    private DriverUpdateTarget target = null!;
    private DriverRollback rollback = null!;
    private Home home = null!;
    private List<string> log = null!;
    private string PathName => rollback.FileFor (17);

    [SetUp]
    public void Setup ()
    {
        folder = Path.Combine (TestContext.CurrentContext.WorkDirectory, "rollback-" + Guid.NewGuid ().ToString ("N"));
        target = new ("test.local", 443, 49200, new string ('A', 64));
        log = [];
        rollback = new (target, folder, log.Add);
        home = new ();
    }

    [TearDown]
    public void Cleanup ()
    {
        if (Directory.Exists (folder)) Directory.Delete (folder, true);
    }

    private async Task Swap (bool down, bool restore = true)
    {
        home.Target = down ? "1.0.0.8" : "1.0.0.10";
        if (!down && restore) rollback = new (target, folder, log.Add) { RestoreRequested = true };
        await using var client = new ConfigurationClient (home) { Rollback = rollback };
        // The lost-write case must exhaust the ten-second readback window before
        // the outer operation deadline can cancel it.
        await DriverInstanceLifecycle.EnsureAsync (client, "driver", "Remote", 12, 17, TimeSpan.FromSeconds (30), down);
    }

    [TestCase (false)]
    [TestCase (true)]
    public async Task RoundTripRestoresOnlyMissingData (bool lost)
    {
        home.LoseBinding = lost;
        await Swap (true);
        Assert.That (File.Exists (PathName), Is.True);
        Assert.That (Encoding.UTF8.GetString (File.ReadAllBytes (PathName)), Does.Not.Contain ("private-setting"));
        rollback = new (target, folder, log.Add);
        await Swap (false);
        Assert.That (home.Setting, Is.EqualTo ("private-setting"));
        Assert.That (home.Binding, Is.EqualTo ("Right"));
        Assert.That (home.Pastes, Is.EqualTo (lost ? 1 : 0));
        Assert.That (home.Applies, Is.EqualTo (1));
        Assert.That (File.Exists (PathName), Is.False);
        Assert.That (Directory.GetFiles (folder, "*.verified"), Has.Length.EqualTo (1));
        Assert.That (string.Join (" ", log), Does.Not.Contain ("private-setting"));
    }

    [TestCase ("binding")]
    [TestCase ("setting")]
    [TestCase ("name")]
    [TestCase ("certificate")]
    [TestCase ("wrong-version")]
    public async Task ChangesStopBeforeReturnSwap (string changed)
    {
        await Swap (true);
        switch (changed)
        {
            case "binding": home.Binding = null; break;
            case "setting": home.Shared = "edited"; break;
            case "name": home.Name = "Another"; break;
            case "certificate": target = target with { CertificateSha256 = new string ('B', 64) }; break;
            case "wrong-version": home.Version = "1.0.0.9"; break;
        }
        await Assert.ThrowsAsync<InvalidOperationException> (async () => await Swap (false));
        Assert.That (home.Swaps, Is.EqualTo (1));
        Assert.That (File.Exists (PathName), Is.True);
    }

    [Test]
    public async Task TamperStopsBeforeSwap ()
    {
        await Swap (true);
        var bytes = File.ReadAllBytes (PathName);
        bytes[^1] ^= 1;
        File.WriteAllBytes (PathName, bytes);
        await Assert.ThrowsAsync<InvalidOperationException> (async () => await Swap (false));
        Assert.That (home.Swaps, Is.EqualTo (1));
    }

    [TestCase ("changed-sequence")]
    [TestCase ("rejected-step")]
    [TestCase ("lost-write")]
    [TestCase ("paste-failed")]
    public async Task UnexpectedReadbackKeepsRecoveryAndNeverClearsProgramming (string fault)
    {
        home.LoseBinding = fault == "paste-failed";
        await Swap (true);
        home.Fault = fault;
        await Assert.ThrowsAsync<InvalidOperationException> (async () => await Swap (false));
        Assert.That (home.Pastes, Is.LessThanOrEqualTo (1));
        Assert.That (home.Applies, Is.LessThanOrEqualTo (1));
        Assert.That (File.Exists (PathName), Is.True);
        if (fault == "changed-sequence") Assert.That (home.Applies, Is.Zero);
    }

    [Test]
    public async Task NormalUpgradeDoesNotQueryProgrammingOrCreateFiles ()
    {
        home.Version = "1.0.0.8";
        await Swap (false, false);
        Assert.That (home.Queries, Is.Zero);
        Assert.That (Directory.Exists (folder), Is.False);
    }

    [Test]
    public async Task UpgradeWithoutFlagArchivesWithoutRestoring ()
    {
        home.LoseBinding = true;
        await Swap (true);
        int queries = home.Queries;
        await Swap (false, false);
        Assert.That (home.Queries, Is.EqualTo (queries));
        Assert.That (home.Applies + home.Pastes, Is.Zero);
        Assert.That (Directory.GetFiles (folder, "*.skipped"), Has.Length.EqualTo (1));
        Assert.That (File.Exists (PathName), Is.False);
    }

    [Test]
    public async Task NoBackupRefusesExplicitRestoreBeforeUpgrade ()
    {
        home.Version = "1.0.0.8";
        await Assert.ThrowsAsync<InvalidOperationException> (async () => await Swap (false));
        Assert.That (home.Swaps, Is.Zero);
    }

    [Test]
    public async Task LoadedBeforeEventsArePublishedWaitsWithoutReplayingWrites ()
    {
        await Swap (true);
        home.Fault = "delayed";
        await Swap (false);
        Assert.That (home.Pastes, Is.Zero);
        Assert.That (home.Applies, Is.EqualTo (1));
        Assert.That (home.Setting, Is.EqualTo ("private-setting"));
    }

    [Test]
    public async Task UnknownModeStopsBeforeDowngrade ()
    {
        home.Fault = "unknown";
        await Assert.ThrowsAsync<InvalidOperationException> (async () => await Swap (true));
        Assert.That (home.Swaps, Is.Zero);
    }

    private sealed class Home : IConfigurationConnection
    {
        public string Version = "1.0.0.10", Target = "", Name = "Remote", Shared = "unchanged", Fault = "";
        public string? Setting = "private-setting", Binding = "Right";
        public int Swaps, Applies, Pastes, Queries;
        public bool LoseBinding;
        private static readonly object Entity = new { Id = 17, EntityType = "Device" };
        private static readonly object Trigger = new { Trigger = "Default" };
        private static readonly object Info = new { EventSource = "key", EventType = "RisingEdge" };
        private static object Item (string id, string? value, bool masked = false)
            => new { Id = id, Value = new { ReadOnly = false, Masked = masked, CurrentValue = value } };
        private object[] Items (bool wizard) => Setting == null && !wizard
            ? [Item ("Token", null, true), Item ("Shared", Shared)]
            : [Item ("Token", null, true), Item ("Shared", Shared), Item ("Profile", Setting)];
        private DeviceInfo Device => new () { Id = 17, Name = Name, Model = "Tests", LocationId = 12,
            Commands = ["cp.driverConfiguration:getFirstConfigurationStep","cp.driverConfiguration:applyConfigurationStep"],
            PropertyValues = new () {
                ["cp.driverInformation:version"] = JsonSerializer.SerializeToElement (Version),
                ["cp.driverConfiguration:driverLoadingStatus"] = JsonSerializer.SerializeToElement ("Loaded"),
                ["cp.driverConfiguration:isConfigured"] = JsonSerializer.SerializeToElement (true),
                ["cp.driverConfiguration:configurationItems"] = JsonSerializer.SerializeToElement (Items (false))
            }};
        private static Task<T?> Result<T> (object? value) => Task.FromResult (JsonSerializer.Deserialize<T> (JsonSerializer.Serialize (value)));
        public Task<T?> GetAsync<T> (string path, CancellationToken ct = default)
            => Result<T> (path == "v2/Devices" ? new Dictionary<string, DeviceInfo> { ["17"] = Device } : Device);
        public Task<T?> ExecuteAsync<T> (int id, string command, object? parameters = null, CancellationToken ct = default)
        {
            switch (command.Split (':')[1])
            {
                case "getDriver": return Result<T> (new { Id = "driver", Model = "Tests", Version = Target });
                case "getDevicesEligibleForDriverUpdate": return Result<T> (new DriverUpdateEligibility {
                    EligibleDeviceIds = [17], IsSupportsSwapDriver = true, IsSwapDriverRequiresReboot = false,
                    InstalledDriverVersion = Version, AvailableDriverVersion = Target });
                case "beginSwapDriverForAllEligibleDevices":
                    Version = Target;
                    Swaps++;
                    Setting = null;
                    if (LoseBinding) Binding = null;
                    if (Fault == "changed-sequence") Binding = "Left";
                    return Result<T> ("operation");
                case "getFirstConfigurationStep":
                    return Result<T> (new { Id = "site", Items = Items (true), ConfigurationErrors = (string?)null });
                case "applyConfigurationStep":
                    Applies++;
                    var step = JsonSerializer.SerializeToElement (parameters);
                    Assert.That (step.GetProperty ("isReconfiguring").GetBoolean (), Is.True);
                    var fields = step.GetProperty ("configurationItemValues");
                    Assert.That (fields.TryGetProperty ("Token", out _), Is.False);
                    if (Fault == "rejected-step") return Result<T> (new { Error = true });
                    if (Fault != "lost-write") Setting = fields.GetProperty ("Profile").GetString ();
                    return Result<T> (null);
                default: throw new AssertionException (command);
            }
        }
        public Task<T?> ExecuteResourceCommandAsync<T> (string path, string command, object? parameters = null, CancellationToken ct = default)
        {
            Queries++;
            switch (command.Split (':')[1])
            {
                case "getProgrammableEntitiesWithEvents":
                    if (Fault == "delayed" && Swaps == 2)
                    {
                        Fault = "";
                        return Result<T> (Array.Empty<object> ());
                    }
                    return Result<T> (new[] { Entity });
                case "getProgrammableEvents": return Result<T> (new[] { new { Entity, Events = new[] { Info } } });
                case "getMode": return Result<T> (new { Type = Fault == "unknown" ? "Media" : Binding == null ? "None" : "Sequence" });
                case "getModeTriggers": return Result<T> (new[] { Trigger });
                case "copyProgramming":
                    var block = new { Id = Queries, ProgrammableEntity = Entity, EventId = "key", IsNested = false,
                        Steps = new[] { new { Id = Queries, Type = 0, Target = new { Id = 9 }, Operation = new { Id = Binding }, Arguments = Array.Empty<string> () } } };
                    var data = new { ModeActionItems = Array.Empty<string> (), SequenceProgrammingBlockJson = JsonSerializer.Serialize (block) };
                    var programming = new { Mode = new { Type = "Sequence" }, TriggerProgrammingData = new[] { new { TriggerGesture = Trigger, ProgrammingData = JsonSerializer.Serialize (data) } } };
                    return Result<T> (new { ProgrammableEvents = new[] { new { Programming = programming } } });
                case "pasteProgramming":
                    Pastes++;
                    Assert.That (Binding, Is.Null);
                    Assert.That (JsonSerializer.SerializeToElement (parameters).GetProperty ("copyPasteDto").GetRawText (), Does.Contain ("Right"));
                    if (Fault != "paste-failed") Binding = "Right";
                    return Result<T> (null);
                default: throw new AssertionException (command);
            }
        }
        public Task<OperationResult> WaitForOperationAsync (string id, TimeSpan timeout, CancellationToken ct = default)
            => Task.FromResult (new OperationResult (id, "Succeeded", null));
        public ValueTask DisposeAsync () => ValueTask.CompletedTask;
    }
}
