// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CrestronHomeDevTools;

public sealed record RoomRemovalDependency (string Kind, string Resource, int? Id, string? Name)
	{
	/// <summary>Original identifier for records whose identity is a string (for example a media zone).</summary>
	public string? ReferenceId { get; init; }
	}

public sealed record RoomRemovalPreview (int RoomId, string ExpectedName, ProcessorLocation? Room,
	bool Complete, IReadOnlyList<string> Blockers, IReadOnlyList<RoomRemovalDependency> Dependencies, string? CascadeConfirmation)
	{
	public bool CanRemove => Complete && Room != null && Blockers.Count == 0 && Dependencies.Count == 0;
	public bool CanCascade => CascadeConfirmation != null;
	}

public sealed record RoomRemovalResult (ProcessorLocation Room, bool Removed, bool ResponseConfirmed, bool Cascade);

public sealed partial class ConfigurationClient
	{
	/// <summary>Read the room identity and known configuration dependencies without changing Home.</summary>
	public async Task<RoomRemovalPreview> PreviewRoomRemovalAsync (int roomId, string expectedName, TimeSpan timeout,
		CancellationToken cancellationToken = default)
		{
		ValidateRoomRemoval (roomId, expectedName, timeout);
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource (cancellationToken);
		deadline.CancelAfter (timeout);
		return (await ReadRoomRemovalSnapshotAsync (roomId, expectedName, deadline.Token).ConfigureAwait (false)).Preview;
		}

	/// <summary>Remove one empty, unreferenced Room after re-reading its identity and dependencies.</summary>
	/// <remarks>The caller must hold the shared processor operation lease throughout this method. Never retry an uncertain DELETE without first inspecting the configuration.</remarks>
	public Task<RoomRemovalResult> RemoveRoomAsync (int roomId, string expectedName, TimeSpan timeout,
		CancellationToken cancellationToken = default)
		=> RemoveRoomCoreAsync (roomId, expectedName, timeout, cancellationToken, null, null);

	/// <summary>Explicitly authorize the native deletion cascade using the confirmation returned by a dependency preview.</summary>
	/// <remarks>The caller must hold the shared processor operation lease. The confirmation must match a fresh preview exactly.</remarks>
	public Task<RoomRemovalResult> RemoveRoomAsync (int roomId, string expectedName, TimeSpan timeout, string cascadeConfirmation,
		CancellationToken cancellationToken = default)
		{
		ArgumentException.ThrowIfNullOrWhiteSpace (cascadeConfirmation);
		return RemoveRoomCoreAsync (roomId, expectedName, timeout, cancellationToken, cascadeConfirmation, null);
		}

	internal async Task<RoomRemovalResult> RemoveRoomCoreAsync (int roomId, string expectedName, TimeSpan timeout,
		CancellationToken cancellationToken, string? cascadeConfirmation, Action? submitting)
		{
		ValidateRoomRemoval (roomId, expectedName, timeout);
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource (cancellationToken);
		deadline.CancelAfter (timeout);
		var token = deadline.Token;
		var snapshot = await ReadRoomRemovalSnapshotAsync (roomId, expectedName, token).ConfigureAwait (false);
		bool cascade = cascadeConfirmation != null;
		if (cascade ? !snapshot.Preview.CanCascade || snapshot.Preview.CascadeConfirmation != cascadeConfirmation : !snapshot.Preview.CanRemove)
			throw new InvalidOperationException ("Room removal refused. Run room-remove-preview to inspect the identity, dependencies and incomplete discovery.");
		var affectedDevices = snapshot.Preview.Dependencies.Where (dependency => dependency.Kind == "Device").Select (dependency => dependency.Id!.Value).ToHashSet ();
		var affectedProcessors = snapshot.Preview.Dependencies.Where (dependency => dependency.Kind == "ChildProcessor").Select (dependency => dependency.Id!.Value).ToHashSet ();
		token.ThrowIfCancellationRequested ();
		bool acknowledged = true;
		submitting?.Invoke ();
		try { await _connection.DeleteRoomAsync (roomId, token).ConfigureAwait (false); }
		catch (Exception error) when (error is HttpRequestException or ProcessorApiException or IOException or JsonException or OperationCanceledException or InvalidOperationException)
			{ acknowledged = false; }

		// Even an accepted response is insufficient. An uncertain response gets only readback,
		// including when the original request consumed the deadline. There is never a second DELETE.
		using var reconciliation = new CancellationTokenSource (TimeSpan.FromSeconds (15));
		var verifyToken = acknowledged && !token.IsCancellationRequested ? token : reconciliation.Token;
		while (true)
			{
			try
				{
				var locations = await ReadRoomResourceAsync ("v2/Locations", verifyToken).ConfigureAwait (false);
				var devices = await ReadRoomResourceAsync ("v2/Devices", verifyToken).ConfigureAwait (false);
				var current = LocationRecords (locations);
				var unrelated = current.Where (location => LocationId (location) != roomId);
				if (!LocationStructure (unrelated, cascade ? roomId : null).SequenceEqual (LocationStructure (snapshot.Locations.Where (location => LocationId (location) != roomId), cascade ? roomId : null)) ||
					!DeviceStructure (devices, cascade ? affectedDevices : null, cascade ? affectedProcessors : null, roomId).SequenceEqual (DeviceStructure (snapshot.Devices, cascade ? affectedDevices : null, cascade ? affectedProcessors : null, roomId)))
					throw new ProcessorApiException ("Room removal outcome is uncertain: unrelated location or device inventory changed. Inspect before any retry.");
				var match = current.SingleOrDefault (location => LocationId (location) == roomId);
				if (match.ValueKind == JsonValueKind.Undefined)
					{
					if (unrelated.Any (location => AssignedIds (location, "ChildLocationIds").Contains (roomId)) || devices.EnumerateObject ().Any (device =>
						NullableId (device.Value, "LocationId") == roomId || ChildProcessorAssignedToRoom (device.Value, roomId)))
						throw new ProcessorApiException ("The room disappeared but configuration still refers to it. Inspect before retrying.");
					return new (snapshot.Preview.Room!, true, acknowledged, cascade);
					}
				if (!JsonElement.DeepEquals (IdentityStructure (match), IdentityStructure (snapshot.Locations.Single (location => LocationId (location) == roomId))))
					throw new ProcessorApiException ("The selected room identity changed during removal. Inspect before retrying.");
				if (!acknowledged) throw new ProcessorApiException ("The DELETE response was uncertain and the room is still present. No retry was sent.");
				await Task.Delay (200, verifyToken).ConfigureAwait (false);
				}
			catch (OperationCanceledException)
				{ throw new TimeoutException ("Room removal could not be verified. Inspect the location and device inventories before retrying."); }
			catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidOperationException or ArgumentException)
				{ throw new ProcessorApiException ("Room removal readback could not be verified. Inspect before retrying."); }
			}
		}

	private static void ValidateRoomRemoval (int roomId, string expectedName, TimeSpan timeout)
		{
		if (roomId <= 0) throw new ArgumentOutOfRangeException (nameof (roomId));
		ArgumentException.ThrowIfNullOrWhiteSpace (expectedName);
		ValidateProvisioningTimeout (timeout);
		}

	private sealed record RoomGraphEntry (string Resource, string? Command, JsonElement? Parameters, JsonElement Value);
	private sealed record RoomRemovalSnapshot (RoomRemovalPreview Preview, JsonElement[] Locations, JsonElement Devices);

	private async Task<RoomRemovalSnapshot> ReadRoomRemovalSnapshotAsync (int roomId, string expectedName, CancellationToken token)
		{
		var entries = new List<RoomGraphEntry> ();
		var blockers = new List<string> ();
		var dependencies = new List<RoomRemovalDependency> ();
		ProcessorLocation? room = null;
		JsonElement[] locations = [];
		JsonElement devices = default;
		var referenceFingerprints = new List<string> ();
		long total = 0;
		bool complete = true;
		async Task<JsonElement> Read (string resource, string? command = null, object? parameters = null)
			{
			var response = command == null ? await GetConfigurationResourceAsync (resource, token).ConfigureAwait (false) :
				await ExecuteConfigurationCommandAsync (resource, command, parameters, token).ConfigureAwait (false);
			var value = response ?? JsonSerializer.SerializeToElement<object?> (null);
			total += value.GetRawText ().Length;
			if (entries.Count >= 8192 || total > 128 * 1024 * 1024) throw new InvalidDataException ("Room dependency discovery exceeded its limit.");
			entries.Add (new (resource, command, parameters == null ? null : JsonSerializer.SerializeToElement (parameters), value));
			return value;
			}
		try { await LiveConfigurationCapture.ReadGraphAsync (Read).ConfigureAwait (false); }
		catch (Exception error) when (error is not OperationCanceledException)
			{
			complete = false;
			blockers.Add ("Dependency discovery did not complete.");
			}
		try
			{
			var locationEntry = entries.Single (entry => entry.Resource == "v2/Locations" && entry.Command == null);
			locations = LocationRecords (locationEntry.Value);
			var match = locations.SingleOrDefault (location => LocationId (location) == roomId);
			if (match.ValueKind == JsonValueKind.Undefined) blockers.Add ("The selected location ID is absent.");
			else
				{
				room = new (roomId, RequiredText (match, "Name"), RequiredText (match, "Category"));
				if (room.Name != expectedName || room.Category != "Room") blockers.Add ("The location must have the exact expected name and Room category.");
				if (string.Equals (room.Name, "Whole House", StringComparison.OrdinalIgnoreCase) || string.Equals (room.Name, "Whole System", StringComparison.OrdinalIgnoreCase) ||
					(match.GetProperty ("HandlingFlags").ValueKind != JsonValueKind.Null && match.GetProperty ("HandlingFlags").EnumerateArray ().Any (flag => flag.ValueKind != JsonValueKind.String || flag.GetString () == "CannotDelete")))
					blockers.Add ("The selected location is protected or its handling flags are unknown.");
				foreach (var child in AssignedIds (match, "ChildLocationIds"))
					dependencies.Add (new ("ChildLocation", "v2/Locations", child, null));
				}
			foreach (var location in locations.Where (location => LocationId (location) != roomId))
				if (AssignedIds (location, "ChildLocationIds").Contains (roomId))
					dependencies.Add (new ("LocationMembership", "v2/Locations", LocationId (location), RequiredText (location, "Name")));

			var inventory = entries.Single (entry => entry.Resource == "v2/Devices" && entry.Command == null).Value;
			devices = inventory;
			_ = DeviceStructure (inventory);
			var allDevices = inventory.EnumerateObject ().Select (property => property.Value).ToArray ();
			var occupied = allDevices.Where (device => NullableId (device, "LocationId") == roomId).Select (LocationId).ToHashSet ();
			while (true)
				{
				int count = occupied.Count;
				occupied.UnionWith (allDevices.Where (device => NullableId (device, "ParentDeviceId") is int parent && occupied.Contains (parent)).Select (LocationId));
				if (occupied.Count == count) break;
				}
			foreach (var device in allDevices)
				{
				int id = LocationId (device);
				string? name = device.TryGetProperty ("Name", out var deviceName) && deviceName.ValueKind == JsonValueKind.String ? deviceName.GetString () : null;
				if (occupied.Contains (id)) dependencies.Add (new ("Device", "v2/Devices", id, name));
				if (ChildProcessorAssignedToRoom (device, roomId))
					dependencies.Add (new ("ChildProcessor", "v2/Devices", id, name));
				else if (HasMultiProcessorCapability (device) &&
					(!device.TryGetProperty ("PropertyValues", out var properties) || properties.ValueKind != JsonValueKind.Object || !properties.TryGetProperty ("cp.multiProcessor:locations", out _)))
					throw new InvalidDataException ("A child processor location assignment is unavailable.");
				}
			foreach (var entry in entries)
				{
				if (entry.Command == null && entry.Resource == "v2/Scenes")
					RequireCollections (entry.Value, JsonValueKind.Array, "LightScenes", "ShadeScenes", "ClimateScenes", "MediaScenes", "EntryScenes", "SecurityScenes");
				if (entry.Command == null && entry.Resource == "v2/Groups")
					RequireCollections (entry.Value, JsonValueKind.Object, "LightGroups", "ShadeGroups");
				if (entry.Command == null && entry.Resource == "v2/Media")
					RequireCollections (entry.Value, JsonValueKind.Array, "Connections", "Zones", "Sources");
				string? kind = entry.Resource switch
					{
					"v2/Scenes" => "Scene",
					"v2/Groups" => "Group",
					"v2/QuickActions" => "QuickAction",
					"v2/Media" => "MediaRouting",
					_ when entry.Resource.StartsWith ("v2/Scenes/", StringComparison.Ordinal) => "Scene",
					_ => null
					};
				if (kind != null)
					{
					if (entry.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) throw new InvalidDataException ("A dependency collection is incomplete.");
					foreach (var item in ReferenceItems (entry.Value, entry.Resource == "v2/Groups").Where (ReferencesTarget))
						{
						dependencies.Add (new (kind, entry.Resource, OptionalId (item), OptionalName (item)) { ReferenceId = OptionalStringId (item) });
						referenceFingerprints.Add (JsonSerializer.Serialize (new { entry.Resource, entry.Command, entry.Parameters, Value = item }));
						}
					}
				else if (entry.Resource == "v2/Programming" && entry.Command is "cp.programming:getMode" &&
					RequiredText (entry.Value, "Type") != "None" && (ReferencesTarget (entry.Value) || entry.Parameters is JsonElement context && ReferencesTarget (context)))
					RecordProgramming (entry);
				else if (entry.Resource == "v2/Programming" && entry.Command is "cp.programming:getSequenceProgrammingBlock" or "cp.programming:getModeActionItems" or "cp.programming:copyProgramming" or "cp.programming:getModeOptions" or "cp.programming:getModeTriggers")
					{
					if (entry.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) throw new InvalidDataException ("A programming dependency response is incomplete.");
					ValidateNestedProgramming (entry.Value, 0);
					if (ReferencesTarget (entry.Value)) RecordProgramming (entry);
					}
				}

			bool ReferencesTarget (JsonElement value) => ContainsReference (value, roomId) || occupied.Any (id => ContainsReference (value, id));
			// Compare a second inventory immediately after the full graph read. The caller's
			// lease coordinates cooperating writers, but cannot make Configure Pro transactional.
			var latestLocations = LocationRecords (await ReadRoomResourceAsync ("v2/Locations", token).ConfigureAwait (false));
			var latestDevices = DeviceStructure (await ReadRoomResourceAsync ("v2/Devices", token).ConfigureAwait (false));
			if (!LocationStructure (locations).SequenceEqual (LocationStructure (latestLocations)) || !DeviceStructure (devices).SequenceEqual (latestDevices))
				throw new InvalidDataException ("Room or device inventory changed during discovery.");
			}
		catch (Exception error) when (error is not OperationCanceledException)
			{
			complete = false;
			blockers.Add ("Room, device or reference discovery was incomplete or changed during the preview.");
			}
		var references = dependencies.Distinct ().ToArray ();
		// A child location would broaden the operation beyond a single room. All other
		// discoverable cascade dependencies require approval of the exact preview.
		string? target = (_connection as ProcessorConnection)?.RoomRemovalTarget;
		string? confirmation = complete && room != null && blockers.Count == 0 && !string.IsNullOrEmpty (target) && references.Length > 0 && references.All (reference => reference.Kind != "ChildLocation")
			? Convert.ToHexString (SHA256.HashData (Encoding.UTF8.GetBytes (JsonSerializer.Serialize (new
				{
				Target = target, Room = room, Locations = LocationStructure (locations), Devices = DeviceStructure (devices),
					References = references.OrderBy (reference => reference.Kind, StringComparer.Ordinal).ThenBy (reference => reference.Resource, StringComparer.Ordinal).ThenBy (reference => reference.Id).ThenBy (reference => reference.ReferenceId, StringComparer.Ordinal).ThenBy (reference => reference.Name, StringComparer.Ordinal),
				Data = referenceFingerprints.Order (StringComparer.Ordinal)
				})))) : null;
		return new (new (roomId, expectedName, room, complete, blockers.AsReadOnly (), references, confirmation), locations, devices);

		void RecordProgramming (RoomGraphEntry entry)
			{
			var parameters = entry.Parameters.GetValueOrDefault ();
			JsonElement entity = default;
			if (parameters.ValueKind == JsonValueKind.Object && !parameters.TryGetProperty ("programmableEntity", out entity)) parameters.TryGetProperty ("sourceEntity", out entity);
			dependencies.Add (new ("Programming", entry.Command!, OptionalId (entity), OptionalName (entity)) { ReferenceId = OptionalStringId (entity) });
			referenceFingerprints.Add (JsonSerializer.Serialize (new { entry.Command, entry.Parameters, entry.Value }));
			}
		}

	private async Task<JsonElement> ReadRoomResourceAsync (string resource, CancellationToken token)
		=> await GetConfigurationResourceAsync (resource, token).ConfigureAwait (false) ?? throw new InvalidDataException ("Room inventory is unavailable.");

	private static JsonElement[] LocationRecords (JsonElement value)
		{
		var records = value.EnumerateArray ().ToArray ();
		if (records.Length == 0 || records.Select (LocationId).Distinct ().Count () != records.Length)
			throw new InvalidDataException ("Location inventory is incomplete or ambiguous.");
		return records;
		}

	private static int LocationId (JsonElement item) => item.GetProperty ("Id").GetInt32 ();
	private static string RequiredText (JsonElement item, string field) => item.GetProperty (field).GetString () ?? throw new InvalidDataException ("Required graph field is missing.");
	private static int? NullableId (JsonElement item, string field)
		=> item.TryGetProperty (field, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetInt32 () : null;
	private static int[] AssignedIds (JsonElement item, string field)
		=> item.GetProperty (field).ValueKind == JsonValueKind.Null ? [] : item.GetProperty (field).EnumerateArray ().Select (value => value.GetInt32 ()).ToArray ();

	private static JsonElement IdentityStructure (JsonElement item, int? removedRoom = null) => JsonSerializer.SerializeToElement (new
		{
		Id = LocationId (item), Name = RequiredText (item, "Name"), Category = RequiredText (item, "Category"),
		Children = AssignedIds (item, "ChildLocationIds").Where (id => id != removedRoom).Order ().ToArray (), Flags = item.GetProperty ("HandlingFlags")
		});
	private static string[] LocationStructure (IEnumerable<JsonElement> locations, int? removedRoom = null)
		=> locations.Select (location => IdentityStructure (location, removedRoom).GetRawText ()).Order (StringComparer.Ordinal).ToArray ();
	private static string[] DeviceStructure (JsonElement devices, HashSet<int>? affected = null, HashSet<int>? processors = null, int? removedRoom = null)
		{
		var entries = devices.EnumerateObject ().ToArray ();
		if (entries.Length == 0 || entries.Select (entry => LocationId (entry.Value)).Distinct ().Count () != entries.Length ||
			entries.Any (entry => entry.Name != LocationId (entry.Value).ToString (CultureInfo.InvariantCulture)))
			throw new InvalidDataException ("Device inventory is incomplete or ambiguous.");
		return entries.Where (entry => affected?.Contains (LocationId (entry.Value)) != true).Select (entry => JsonSerializer.Serialize (new
			{
			Id = LocationId (entry.Value), Name = entry.Value.GetProperty ("Name"), Model = entry.Value.GetProperty ("Model"),
			Location = NullableId (entry.Value, "LocationId"), Parent = NullableId (entry.Value, "ParentDeviceId"),
			ChildLocations = entry.Value.TryGetProperty ("PropertyValues", out var values) && values.ValueKind == JsonValueKind.Object &&
				values.TryGetProperty ("cp.multiProcessor:locations", out var assigned) ?
					processors?.Contains (LocationId (entry.Value)) == true ? JsonSerializer.SerializeToElement (assigned.EnumerateArray ().Select (id => id.GetInt32 ()).Where (id => id != removedRoom).Order ().ToArray ()) : assigned : (JsonElement?)null
			})).Order (StringComparer.Ordinal).ToArray ();
		}
	private static bool ChildProcessorAssignedToRoom (JsonElement device, int roomId) =>
		device.TryGetProperty ("PropertyValues", out var properties) && properties.ValueKind == JsonValueKind.Object &&
		properties.TryGetProperty ("cp.multiProcessor:locations", out var associated) && ContainsReference (associated, roomId);
	private static bool HasMultiProcessorCapability (JsonElement device) =>
		new[] { "PropertyValues", "Properties", "Commands" }.Any (field => device.TryGetProperty (field, out var value) &&
			value.GetRawText ().Contains ("cp.multiProcessor:", StringComparison.Ordinal));
	private static int? OptionalId (JsonElement value) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty ("Id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt32 (out var parsed) ? parsed : null;
	private static string? OptionalStringId (JsonElement value) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty ("Id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString () : null;
	private static string? OptionalName (JsonElement value) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty ("Name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString () : null;
	private static void RequireCollections (JsonElement root, JsonValueKind kind, params string[] fields)
		{
		if (root.ValueKind != JsonValueKind.Object || fields.Any (field => !root.TryGetProperty (field, out var value) || value.ValueKind != kind))
			throw new InvalidDataException ("A required configuration collection is unavailable.");
		}
	private static IEnumerable<JsonElement> ReferenceItems (JsonElement value, bool dictionaryGroups = false)
		{
		if (value.ValueKind == JsonValueKind.Array) return value.EnumerateArray ();
		if (dictionaryGroups && value.ValueKind == JsonValueKind.Object)
			return value.EnumerateObject ().SelectMany (property => property.Value.ValueKind == JsonValueKind.Object ? property.Value.EnumerateObject ().Select (group => group.Value).ToArray () : [property.Value]);
		if (value.ValueKind == JsonValueKind.Object && OptionalId (value) == null && OptionalStringId (value) == null)
			return value.EnumerateObject ().SelectMany (property => property.Value.ValueKind == JsonValueKind.Array ? property.Value.EnumerateArray ().ToArray () : [property.Value]);
		return [value];
		}

	// In persisted reference data, even a possible opaque room ID is a reason to refuse
	// deletion. This deliberately errs on the side of preserving configuration.
	private static bool ContainsReference (JsonElement value, int roomId, int depth = 0)
		{
		if (depth > 96) throw new InvalidDataException ("Reference data nesting exceeds the discovery limit.");
		return value.ValueKind switch
			{
			JsonValueKind.Object => value.EnumerateObject ().Any (property => property.Name == roomId.ToString (CultureInfo.InvariantCulture) ||
				(property.Name is "ProgrammingData" or "SequenceProgrammingBlockJson" && property.Value.ValueKind == JsonValueKind.String
					? NestedReference (property.Value.GetString ()!, roomId, depth + 1) : ContainsReference (property.Value, roomId, depth + 1))),
			JsonValueKind.Array => value.EnumerateArray ().Any (item => ContainsReference (item, roomId, depth + 1)),
			JsonValueKind.Number => value.TryGetInt32 (out int id) && id == roomId,
			JsonValueKind.String => Regex.IsMatch (value.GetString ()!, @"(?<![0-9])" + roomId.ToString (CultureInfo.InvariantCulture) + @"(?![0-9])"),
			_ => false
			};
		}
	private static bool NestedReference (string json, int roomId, int depth)
		{
		using var document = JsonDocument.Parse (json);
		return ContainsReference (document.RootElement, roomId, depth);
		}
	private static void ValidateNestedProgramming (JsonElement value, int depth)
		{
		if (depth > 96) throw new InvalidDataException ("Reference data nesting exceeds the discovery limit.");
		if (value.ValueKind == JsonValueKind.Array)
			foreach (var item in value.EnumerateArray ()) ValidateNestedProgramming (item, depth + 1);
		else if (value.ValueKind == JsonValueKind.Object)
			foreach (var property in value.EnumerateObject ())
				{
				if (property.Name is "ProgrammingData" or "SequenceProgrammingBlockJson" && property.Value.ValueKind == JsonValueKind.String)
					{
					using var nested = JsonDocument.Parse (property.Value.GetString ()!);
					ValidateNestedProgramming (nested.RootElement, depth + 1);
					}
				else ValidateNestedProgramming (property.Value, depth + 1);
				}
		}
	}
