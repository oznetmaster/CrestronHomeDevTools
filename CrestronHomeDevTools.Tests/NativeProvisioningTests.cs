// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Net;
using System.Text;
using System.Text.Json;
using NUnit.Framework;

namespace CrestronHomeDevTools.Tests;

[TestFixture]
public sealed class NativeProvisioningTests
	{
	private static readonly IPAddress Address = IPAddress.Parse ("192.0.2.179");
	private const string Model = "CEN-IO-COM-102";

	[Test]
	public async Task RoomCreationUsesLocationsPostAndVerifiesTheReturnedId ()
		{
		using var home = new HomeApi ();
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		var result = await client.CreateRoomAsync (" Master Bedroom ", TimeSpan.FromSeconds (2));
		var existing = await client.CreateRoomAsync ("master bedroom", TimeSpan.FromSeconds (2));
		Assert.That (result, Is.EqualTo (new RoomCreationResult (new (13, "Master Bedroom", "Room"), true)));
		Assert.That (existing, Is.EqualTo (result with { Created = false }));
		Assert.That (home.Posts.Select (post => post.Path), Is.EqualTo (new[] { "/v2/locations" }));
		var body = home.Posts.Single ().Body;
		Assert.That (body.GetProperty ("Name").GetString (), Is.EqualTo ("Master Bedroom"));
		Assert.That (body.GetProperty ("Category").GetString (), Is.EqualTo ("Room"));
		Assert.That (body.GetProperty ("VoiceControlEnabled").GetBoolean (), Is.True);
		Assert.That (body.GetProperty ("HiddenFromEndUserUIs").GetBoolean (), Is.False);
		}

	[TestCase ("RoomGroup")]
	[TestCase ("Ambiguous")]
	public async Task RoomNameCollisionIsRejectedBeforePosting (string category)
		{
		using var home = new HomeApi { RoomCategory = category };
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		await Assert.ThrowsAsync<InvalidOperationException> (async () => await client.CreateRoomAsync ("Master Bedroom", TimeSpan.FromSeconds (2)));
		Assert.That (home.Posts, Is.Empty);
		}

	[Test]
	public async Task RoomPostWithLostResponseIsNeverRepeated ()
		{
		using var home = new HomeApi { LoseRoomReply = true };
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		await Assert.ThrowsAsync<HttpRequestException> (async () => await client.CreateRoomAsync ("Master Bedroom", TimeSpan.FromSeconds (2)));
		var existing = await client.CreateRoomAsync ("Master Bedroom", TimeSpan.FromSeconds (2));
		Assert.That (existing.Created, Is.False);
		Assert.That (home.Posts, Has.Count.EqualTo (1));
		}

	[TestCase (false)]
	[TestCase (true)]
	public async Task CommissionVerifiesNativeRecordAndPreservesPriorSearches (bool existingRange)
		{
		using var home = new HomeApi { ExistingRange = existingRange };
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		var result = await client.CommissionNativeEthernetDeviceAsync (Address, Model, "Serial Expander", 12, TimeSpan.FromSeconds (2));
		Assert.That (result, Is.EqualTo (new NativeEthernetCommissioningResult (new ("ethernet-test", Address.ToString (), Model, null, false), 87, "Success", true)));
		Assert.That (home.Commands, Is.EqualTo (existingRange ? new[] { HomeApi.Refresh, HomeApi.Commission }
			: new[] { HomeApi.Add, HomeApi.Refresh, HomeApi.Commission, HomeApi.Remove }));
		Assert.That (home.TemporaryAddress, Is.False);
		var body = home.Posts.Single (p => p.Body.GetProperty ("CommandName").GetString () == HomeApi.Commission).Body.GetProperty ("Parameters");
		Assert.That (body.GetProperty ("managedDeviceId").GetString (), Is.EqualTo ("ethernet-test"));
		Assert.That (body.GetProperty ("parameters").GetProperty ("Option").GetString (), Is.EqualTo ("None"));
		Assert.That (body.GetProperty ("parameters").GetProperty ("LocationId").GetInt32 (), Is.EqualTo (12));
		}

	[Test]
	public async Task ADeviceOwnedByAnotherControllerIsNeverTransferred ()
		{
		using var home = new HomeApi { CommissionStatus = "NonShareableDeviceOptionRequired" };
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		var result = await client.CommissionNativeEthernetDeviceAsync (Address, Model, "Serial Expander", 12, TimeSpan.FromSeconds (2));
		Assert.That (result.Status, Is.EqualTo ("NonShareableDeviceOptionRequired"));
		Assert.That (result.DeviceId, Is.Null);
		Assert.That (home.Commands, Is.EqualTo (new[] { HomeApi.Add, HomeApi.Refresh, HomeApi.Commission, HomeApi.Remove }));
		Assert.That (home.TemporaryAddress, Is.False);
		}

	[TestCase (false)]
	[TestCase (true)]
	public async Task WrongModelOrAmbiguousAddressPreventsCommissioning (bool ambiguous)
		{
		using var home = new HomeApi { AmbiguousAddress = ambiguous };
		await using var connection = Connect (home);
		var client = new ConfigurationClient (connection);
		await Assert.ThrowsAsync<InvalidOperationException> (async () =>
			await client.CommissionNativeEthernetDeviceAsync (Address, "Different model", "Serial Expander", 12, TimeSpan.FromSeconds (2)));
		Assert.That (home.Commands, Is.EqualTo (new[] { HomeApi.Add, HomeApi.Refresh, HomeApi.Remove }));
		Assert.That (home.TemporaryAddress, Is.False);
		}

	private static ProcessorConnection Connect (HomeApi home) => new (new HttpClient (home, disposeHandler: false) { BaseAddress = new ("https://processor.test") });

	private sealed class HomeApi : HttpMessageHandler
		{
		public const string Add = "cp.platformEthernetDiscovery:addSearchAddress";
		public const string Remove = "cp.platformEthernetDiscovery:removeSearchAddress";
		public const string Refresh = "cp.platform:refreshDevices";
		public const string Commission = "cp.platformController:commissionManagedDevice";
		public string? RoomCategory;
		public bool LoseRoomReply;
		public bool ExistingRange;
		public bool AmbiguousAddress;
		public bool TemporaryAddress;
		public string CommissionStatus = "Success";
		public List<(string Path, JsonElement Body)> Posts { get; } = [];
		public List<string> Commands { get; } = [];
		private bool _discovered;
		private bool _commissioned;

		protected override async Task<HttpResponseMessage> SendAsync (HttpRequestMessage request, CancellationToken cancellationToken)
			{
			string path = request.RequestUri!.AbsolutePath;
			object? result;
			if (request.Method == HttpMethod.Get)
				{
				result = path switch
					{
					"/v2/Locations" => Locations (),
					"/v2/Devices" => new Dictionary<string, DeviceInfo> (),
					"/v2/Devices/-5" => Gateway (),
					"/v2/Devices/87" when _commissioned => new DeviceInfo
						{
						Id = 87, ParentDeviceId = -5, ManagedDeviceId = "ethernet-test", Model = Model, LocationId = 12, Name = "Serial Expander"
						},
					_ => throw new InvalidOperationException ($"Unexpected GET {path}.")
					};
				}
			else
				{
				var body = JsonSerializer.Deserialize<JsonElement> (await request.Content!.ReadAsStringAsync (cancellationToken));
				Posts.Add ((path, body));
				if (path == "/v2/locations")
					{
					RoomCategory = "Room";
					if (LoseRoomReply) throw new HttpRequestException ("Simulated disconnect after applying POST.");
					result = new ProcessorLocation (13, "Master Bedroom", "Room");
					}
				else if (path == "/v2/Devices/-5/Command")
					{
					string command = body.GetProperty ("CommandName").GetString ()!;
					Commands.Add (command);
					switch (command)
						{
						case Add:
						case Remove:
							Assert.That (body.GetProperty ("Parameters").GetProperty ("host").GetString (), Is.EqualTo (Address.ToString ()));
							TemporaryAddress = command == Add;
							result = null;
							break;
						case Refresh:
							Assert.That (body.GetProperty ("Parameters").GetProperty ("discoveryTypes")[0].GetString (), Is.EqualTo ("crestronEthernet"));
							_discovered = true;
							result = null;
							break;
						case Commission:
							_commissioned = CommissionStatus == "Success";
							result = new { Id = _commissioned ? (int?)87 : null, CommissioningResult = CommissionStatus };
							break;
						default: throw new InvalidOperationException ($"Unexpected command {command}.");
						}
					}
				else throw new InvalidOperationException ($"Unexpected write to {path}.");
				}
			return new HttpResponseMessage (HttpStatusCode.OK)
				{
				Content = new StringContent (JsonSerializer.Serialize (new { Result = result }), Encoding.UTF8, "application/json")
				};
			}

		private ProcessorLocation[] Locations () => RoomCategory switch
			{
			null => [ new (12, "Existing Room", "Room") ],
			"Ambiguous" => [ new (13, "Master Bedroom", "Room"), new (14, "Master Bedroom", "Room") ],
			_ => [ new (12, "Existing Room", "Room"), new (13, "Master Bedroom", RoomCategory) ]
			};

		private DeviceInfo Gateway ()
			{
			var searches = new List<object> { new { IpAddress = "198.51.100.7", EndSegment = 0 } };
			if (ExistingRange) searches.Add (new { IpAddress = "192.0.2.170", EndSegment = 185 });
			if (TemporaryAddress) searches.Add (new { IpAddress = Address.ToString (), EndSegment = 0 });
			var devices = new List<object> ();
			if (_discovered)
				{
				devices.Add (new { Id = "ethernet-test", IpAddress = Address.ToString (), Model });
				if (AmbiguousAddress) devices.Add (new { Id = "ethernet-other", IpAddress = Address.ToString (), Model });
				}
			return new DeviceInfo
				{
				Id = -5, Commands = [Add, Remove, Refresh, Commission],
				PropertyValues = new ()
					{
					["cp.platformEthernetDiscovery:searchAddresses"] = JsonSerializer.SerializeToElement (searches),
					["cp.platformController:managedDevicesExtended"] = JsonSerializer.SerializeToElement (devices)
					}
				};
			}
		}
	}
