// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Net;
using System.Text;
using System.Text.Json;
using NUnit.Framework;

namespace CrestronHomeDevTools.Tests;

[TestFixture]
public sealed class RoomRemovalTests
	{
	private static readonly TimeSpan Timeout = TimeSpan.FromSeconds (5);

	[Test]
	public async Task EmptyRoomUsesExactDeleteAndVerifiesOtherRoomsAndDevices ()
		{
		using var home = new Home ();
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		var preview = await client.PreviewRoomRemovalAsync (101, "Bench", Timeout);
		Assert.That (preview.CanRemove, Is.True);
		Assert.That (home.Deletes, Is.Empty);
		var result = await client.RemoveRoomAsync (101, "Bench", Timeout);
		Assert.That (result, Is.EqualTo (new RoomRemovalResult (new (101, "Bench", "Room"), true, true, false)));
		Assert.That (home.Deletes, Is.EqualTo (new[] { "/v2/locations/101" }));
		}

	[TestCase (101, "Wrong")]
	[TestCase (101, "bench")]
	[TestCase (1, "Whole System")]
	[TestCase (201, "Group")]
	[TestCase (777, "Bench")]
	public async Task IncorrectOrProtectedIdentityCannotDelete (int id, string name)
		{
		using var home = new Home ();
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		var preview = await client.PreviewRoomRemovalAsync (id, name, Timeout);
		Assert.That (preview.CanRemove, Is.False);
		Assert.That (preview.CanCascade, Is.False);
		await Assert.ThrowsAsync<InvalidOperationException> (async () => await client.RemoveRoomAsync (id, name, Timeout));
		Assert.That (home.Deletes, Is.Empty);
		}

	[TestCase ("Device")]
	[TestCase ("LocationMembership")]
	[TestCase ("Scene")]
	[TestCase ("MediaRouting")]
	[TestCase ("Group")]
	[TestCase ("QuickAction")]
	[TestCase ("Programming")]
	[TestCase ("ChildProcessor")]
	public async Task PreviewReportsDependenciesAndRefusesDefaultRemoval (string kind)
		{
		using var home = new Home { Dependency = kind };
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		var preview = await client.PreviewRoomRemovalAsync (101, "Bench", Timeout);
		Assert.That (preview.Complete, Is.True);
		Assert.That (preview.Dependencies.Select (item => item.Kind), Does.Contain (kind));
		Assert.That (preview.CanRemove, Is.False);
		Assert.That (preview.CanCascade, Is.True);
		await Assert.ThrowsAsync<InvalidOperationException> (async () => await client.RemoveRoomAsync (101, "Bench", Timeout));
		Assert.That (home.Deletes, Is.Empty);
		}

	[Test]
	public async Task IncompleteGraphDisallowsBothRemovalModes ()
		{
		using var home = new Home { MissingGroups = true, Dependency = "Device" };
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		var preview = await client.PreviewRoomRemovalAsync (101, "Bench", Timeout);
		Assert.That (preview.Complete, Is.False);
		Assert.That (preview.Dependencies.Select (item => item.Kind), Does.Contain ("Device"));
		Assert.That (preview.CanCascade, Is.False);
		await Assert.ThrowsAsync<InvalidOperationException> (async () => await client.RemoveRoomAsync (101, "Bench", Timeout));
		Assert.That (home.Deletes, Is.Empty);
		}

	[Test]
	public async Task ChangedOccupancyDuringTheFinalPreviewRefusesDelete ()
		{
		using var home = new Home { ChangeOccupancy = true };
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		await Assert.ThrowsAsync<InvalidOperationException> (async () => await client.RemoveRoomAsync (101, "Bench", Timeout));
		Assert.That (home.Deletes, Is.Empty);
		}

	[Test]
	public async Task OccupiedRoomPreviewIncludesIncomingReferencesToItsDevice ()
		{
		using var home = new Home { Dependency = "Device", IncomingDeviceReference = true };
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		var preview = await client.PreviewRoomRemovalAsync (101, "Bench", Timeout);
		Assert.That (preview.Complete, Is.True);
		Assert.That (preview.Dependencies.Select (item => item.Kind), Does.Contain ("Device"));
		Assert.That (preview.Dependencies.Select (item => item.Kind), Does.Contain ("Programming"));
		}

	[Test]
	public async Task StringIdentifiedSceneTargetIsReportedWithoutBlockingDiscovery ()
		{
		using var home = new Home { Dependency = "Scene", StringSceneTarget = true };
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		var preview = await client.PreviewRoomRemovalAsync (101, "Bench", Timeout);
		Assert.That (preview.Complete, Is.True);
		Assert.That (preview.Dependencies.Any (item => item.Kind == "Scene" && item.ReferenceId == "target-a"), Is.True);
		Assert.That (preview.CanRemove, Is.False);
		Assert.That (preview.CanCascade, Is.True);
		}

	[Test]
	public async Task UncertainResponseWithRoomStillPresentIsNotRetried ()
		{
		using var home = new Home { LoseReply = true, DoNotRemove = true };
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		await Assert.ThrowsAsync<ProcessorApiException> (async () => await client.RemoveRoomAsync (101, "Bench", Timeout));
		Assert.That (home.Deletes, Has.Count.EqualTo (1));
		}

	[Test]
	public async Task CascadeNeedsMatchingFreshPreviewAndPreservesUnrelatedInventory ()
		{
		using var home = new Home { Dependency = "Device" };
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		var preview = await client.PreviewRoomRemovalAsync (101, "Bench", Timeout);
		await Assert.ThrowsAsync<InvalidOperationException> (async () => await client.RemoveRoomAsync (101, "Bench", Timeout, "BAD"));
		home.ExtraDevice = true;
		await Assert.ThrowsAsync<InvalidOperationException> (async () => await client.RemoveRoomAsync (101, "Bench", Timeout, preview.CascadeConfirmation!));
		Assert.That (home.Deletes, Is.Empty);
		preview = await client.PreviewRoomRemovalAsync (101, "Bench", Timeout);
		var result = await client.RemoveRoomAsync (101, "Bench", Timeout, preview.CascadeConfirmation!);
		Assert.That (result.Cascade, Is.True);
		Assert.That (home.Deletes, Has.Count.EqualTo (1));
		}

	[Test]
	public async Task UncertainResponseIsReconciledWithoutRepeatingDelete ()
		{
		using var home = new Home { LoseReply = true };
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		var result = await client.RemoveRoomAsync (101, "Bench", Timeout);
		Assert.That (result.Removed, Is.True);
		Assert.That (result.ResponseConfirmed, Is.False);
		Assert.That (home.Deletes, Has.Count.EqualTo (1));
		}

	[Test]
	public async Task UnexpectedRemovalOfOtherDeviceDoesNotReportSuccess ()
		{
		using var home = new Home { RemoveUnrelated = true };
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		await Assert.ThrowsAsync<ProcessorApiException> (async () => await client.RemoveRoomAsync (101, "Bench", Timeout));
		Assert.That (home.Deletes, Has.Count.EqualTo (1));
		}

	private static ProcessorConnection Connect (Home home) => new (new HttpClient (home, false) { BaseAddress = new Uri ("https://example.test/") });

	private sealed class Home : HttpMessageHandler
		{
		public string? Dependency;
		public bool MissingGroups, ChangeOccupancy, ExtraDevice, LoseReply, RemoveUnrelated, IncomingDeviceReference, DoNotRemove, StringSceneTarget;
		private bool _removed;
		private int _deviceReads;
		public List<string> Deletes { get; } = [];
		private static object Location (int id, string name, string category, int[]? children = null, string[]? flags = null) =>
			new { Id = id, Name = name, Category = category, ChildLocationIds = children ?? [], HandlingFlags = flags ?? [] };
		private static object Device (int id, string name, int? room, int? parent = null, object? properties = null) =>
			new { Id = id, Name = name, Model = "Synthetic", LocationId = room, ParentDeviceId = parent, PropertyValues = properties ?? new { } };
		private static readonly object Entity = new { Id = 500, EntityType = "Device", LocationId = 102, Name = "Other" };
		private static readonly string[] ProgrammingQueries = ["getProgrammableEntitiesWithEvents", "getProgrammableEvents", "getMode", "getAvailableModes", "getModeTriggers", "getModeSupportedGestures", "getModeOptions", "getSequenceProgrammingBlock", "copyProgramming"];

		protected override async Task<HttpResponseMessage> SendAsync (HttpRequestMessage request, CancellationToken cancellationToken)
			{
			string path = request.RequestUri!.AbsolutePath;
			if (request.Method == HttpMethod.Delete)
				{
				Deletes.Add (path);
				_removed = !DoNotRemove;
				if (LoseReply) throw new HttpRequestException ("Synthetic lost reply");
				return new (HttpStatusCode.NoContent);
				}
			object? value;
			if (request.Method == HttpMethod.Post)
				{
				using var command = JsonDocument.Parse (await request.Content!.ReadAsStringAsync (cancellationToken));
				string name = command.RootElement.GetProperty ("CommandName").GetString ()!;
				value = name switch
					{
					"cp.scene:getCurrentTargets" => StringSceneTarget ? new { Id = "target-a", LocationId = 101 } : (object)Array.Empty<object> (),
					"cp.programming:getProgrammableEntitiesWithEvents" => new[] { Entity },
					"cp.programming:getProgrammableEvents" => new[] { new { Entity, Events = new[] { new { Id = "on" } } } },
					"cp.programming:getMode" => new { Type = Dependency == "Programming" || IncomingDeviceReference ? "Sequence" : "None" },
					"cp.programming:getModeTriggers" => new[] { new { Gesture = "Default" } },
					"cp.programming:getAvailableModes" or "cp.programming:getModeSupportedGestures" or "cp.programming:getModeOptions" => Array.Empty<object> (),
					"cp.programming:getSequenceProgrammingBlock" => new { Steps = new[] { IncomingDeviceReference ? new { TargetId = 501 } : new { TargetId = 101 } } },
					"cp.programming:copyProgramming" => new { ProgrammingData = IncomingDeviceReference ? "{\"DeviceId\":501}" : "{\"RoomId\":101}" },
					_ => throw new InvalidDataException ("Unexpected command")
					};
				}
			else if (path == "/v2/Locations")
				{
				var rooms = new List<object> { Location (1, "Whole System", "Room", flags: ["CannotDelete"]), Location (102, "Other", "Room"), Location (201, "Group", "RoomGroup", Dependency == "LocationMembership" && !_removed ? [101] : []) };
				if (!_removed) rooms.Add (Location (101, "Bench", "Room"));
				value = rooms;
				}
			else if (path == "/v2/Devices")
				{
				_deviceReads++;
				var devices = new Dictionary<string, object> { ["400"] = Device (400, "Processor", null) };
				if (!_removed || !RemoveUnrelated) devices["500"] = Device (500, "Other", 102);
				if (!_removed && (Dependency == "Device" || ChangeOccupancy && _deviceReads > 1)) devices["501"] = Device (501, "Bench endpoint", 101);
				if (!_removed && ExtraDevice) devices["502"] = Device (502, "Extra endpoint", 101);
				if (Dependency == "ChildProcessor") devices["503"] = Device (503, "Child processor", null, properties: new Dictionary<string, object> { ["cp.multiProcessor:locations"] = _removed ? Array.Empty<int> () : new[] { 101 } });
				value = devices;
				}
			else value = path switch
				{
					"/v2/Scenes" => new { LightScenes = Dependency == "Scene" && !_removed ? new[] { new { Id = 301, Name = "Scene", DefaultLocation = 101, Commands = new[] { "cp.scene:getCurrentTargets" } } } : [], ShadeScenes = Array.Empty<object> (), ClimateScenes = Array.Empty<object> (), MediaScenes = Array.Empty<object> (), EntryScenes = Array.Empty<object> (), SecurityScenes = Array.Empty<object> () },
					"/v2/Groups" => MissingGroups ? null : new { LightGroups = Dependency == "Group" && !_removed ? new Dictionary<int, object> { [302] = new { Id = 302, Name = "Group", Location = 101 } } : new Dictionary<int, object> (), ShadeGroups = new Dictionary<int, object> () },
					"/v2/QuickActions" => Dependency == "QuickAction" && !_removed ? new[] { new { Id = 303, LocationId = 101 } } : [],
					"/v2/Media" => new { Zones = Dependency == "MediaRouting" && !_removed ? new[] { new { LocationId = 101, Destinations = new[] { 501 } } } : [], Connections = Array.Empty<object> (), Sources = Array.Empty<object> () },
					"/v2/Programming" => ProgrammingQueries.Select (query => "cp.programming:" + query).ToArray (),
					_ => throw new InvalidDataException ("Unexpected read")
				};
			return new (HttpStatusCode.OK) { Content = new StringContent (JsonSerializer.Serialize (new { Result = value }), Encoding.UTF8, "application/json") };
			}
		}
	}
