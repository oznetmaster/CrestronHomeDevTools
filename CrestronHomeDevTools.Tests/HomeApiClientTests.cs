// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Net;
using System.Net.Http;
using System.Text;
using NUnit.Framework;

namespace CrestronHomeDevTools.Tests;

[TestFixture]
public sealed class HomeApiClientTests
	{
	private const string Token = "synthetic-web-token";
	private const string Key = "synthetic-key";
	private const string Rooms = """{"rooms":[{"id":101,"name":"Example Room"}],"version":"1.0"}""";
	private const string ModernMedia = """
		{"mediaRooms":[{"id":101,"roomId":22,"name":"Example Room","currentPowerState":"off","currentSourceId":0,"currentVolumeLevel":25,
		"currentMuteState":"unmuted","availableSources":[{"id":201,"sourceName":"Example source"}],
		"availableVolumeControls":["relative","discrete"],"availableMuteControls":["discrete","toggle"]}]}
		""";
	private const string LegacyMedia = """
		{"mediaRooms":[{"id":101,"roomId":22,"name":"Legacy Room","currentProviderId":1,"currentVolumeLevel":5898,
		"currentPowerState":"On","availableProviders":["Radio"],"availableVolumeControls":"none","availableMuteControls":["discrete"]}]}
		""";
	private const string CommandSuccess = """{"status":"success","version":"1.000.0001"}""";
	private const string CommandFailure = """{"status":"failure","errorMessage":"test detail","version":"1.000.0001"}""";
	private static HttpResponseMessage Response (string json, HttpStatusCode status = HttpStatusCode.OK) =>
		new (status) { Content = new StringContent (json, Encoding.UTF8, "application/json") };
	private static HttpResponseMessage Login (string key = Key) => Response ($$"""{"AuthKey":"{{key}}","version":"2.0"}""");
	private static HttpResponseMessage HeaderLogin ()
		{
		var response = Response ("");
		response.Headers.Add (HomeApiClient.KeyHeader, Key);
		return response;
		}
	private static HomeApiClient Create (ScriptedHandler handler, TimeProvider? clock = null) =>
		new (new HttpClient (handler) { BaseAddress = new Uri ("https://processor.example/cws/api/") }, Token, clock);

	[TestCase (false)]
	[TestCase (true)]
	public async Task LoginReadAndLogoutUseTheDocumentedTransport (bool useHeader)
		{
		var handler = new ScriptedHandler (useHeader ? HeaderLogin () : Login (), Response (Rooms), Response (ModernMedia), Response (ModernMedia), Response ("""{"status":true}"""));
		await using (var client = Create (handler))
			{
			var rooms = await client.GetRoomsAsync ();
			var media = await client.GetMediaRoomsAsync ();
			var selected = await client.GetMediaRoomAsync (101);
			Assert.That (rooms, Is.EqualTo (new[] { new HomeApiRoom (101, "Example Room") }));
			Assert.That (media.Single ().Id, Is.EqualTo (101));
			Assert.That (selected.RoomId, Is.EqualTo (22));
			Assert.That (selected.CurrentSourceId, Is.EqualTo (0));
			Assert.That (selected.CurrentVolumeLevel, Is.EqualTo (25));
			Assert.That (selected.AvailableSources!.Single (), Is.EqualTo (new HomeApiMediaSource (201, "Example source")));
			Assert.That (selected.AvailableVolumeControls, Is.EqualTo (new[] { "relative", "discrete" }));
			Assert.That (selected.AvailableMuteControls, Is.EqualTo (new[] { "discrete", "toggle" }));
			}
		Assert.That (handler.Calls.Select (c => c.Path), Is.EqualTo (new[] { "login", "rooms", "mediarooms", "mediarooms/101", "logout" }));
		Assert.That (handler.Calls.All (c => c.Method == HttpMethod.Get), Is.True);
		Assert.That (handler.Calls[0].Token, Is.EqualTo (Token));
		Assert.That (handler.Calls[0].Key, Is.Null);
		Assert.That (handler.Calls.Skip (1).All (c => c.Token == Token && c.Key == Key), Is.True);
		}

	[Test]
	public async Task LegacyFieldsKeepTheirOwnMeaning ()
		{
		var handler = new ScriptedHandler (Login (), Response (LegacyMedia), Response ("{}"));
		await using var client = Create (handler);
		var state = await client.GetMediaRoomAsync (101);
		Assert.That (state.CurrentSourceId, Is.Null);
		Assert.That (state.CurrentProviderId, Is.EqualTo (1));
		Assert.That (state.CurrentVolumeLevel, Is.EqualTo (5898));
		Assert.That (state.AvailableSources, Is.Null);
		Assert.That (state.AvailableProviders, Is.EqualTo (new[] { "Radio" }));
		Assert.That (state.AvailableVolumeControls, Is.EqualTo (new[] { "none" }));
		}

	[Test]
	public async Task MediaControlUsesExactDiscreteEndpointsAndReturnsOutcome ()
		{
		var handler = new ScriptedHandler (Login (), Response (CommandSuccess), Response (CommandSuccess), Response (CommandSuccess),
			Response (CommandSuccess), Response (CommandFailure), Response ("{}"));
		await using var client = Create (handler);
		Assert.That ((await client.SelectSourceAsync (101, 201)).Succeeded, Is.True);
		Assert.That ((await client.SetPowerAsync (101, HomeApiPowerState.On)).Succeeded, Is.True);
		Assert.That ((await client.SetVolumeAsync (101, 100)).Succeeded, Is.True);
		Assert.That ((await client.SetMuteAsync (101, true)).Succeeded, Is.True);
		Assert.That ((await client.SetMuteAsync (101, false)).Succeeded, Is.False);
		var posts = handler.Calls.Where (c => c.Method == HttpMethod.Post).ToArray ();
		Assert.That (posts.Select (c => c.Path), Is.EqualTo (new[] { "mediarooms/101/selectsource/201", "mediarooms/101/power/on",
			"mediarooms/101/volume/100", "mediarooms/101/mute", "mediarooms/101/unmute" }));
		Assert.That (posts.All (c => c.Token == Token && c.Key == Key && !c.HasContent), Is.True);
		}

	[TestCase (401)]
	[TestCase (511)]
	public async Task ExpiredReadRenewedExactlyOnce (int status)
		{
		var handler = new ScriptedHandler (Login (), Response ("{}", (HttpStatusCode)status), Login ("renewed-key"), Response (ModernMedia), Response ("{}"));
		await using var client = Create (handler);
		Assert.That ((await client.GetMediaRoomAsync (101)).Id, Is.EqualTo (101));
		Assert.That (handler.Calls.Select (c => c.Path), Is.EqualTo (new[] { "login", "mediarooms/101", "login", "mediarooms/101" }));
		Assert.That (handler.Calls[3].Key, Is.EqualTo ("renewed-key"));
		}

	[TestCase (401)]
	[TestCase (511)]
	public async Task ExpiredControlIsNeverReplayedAndNextReadRenews (int status)
		{
		var handler = new ScriptedHandler (Login (), Response ("{}", (HttpStatusCode)status), Login ("new-key"), Response (ModernMedia), Response ("{}"));
		await using var client = Create (handler);
		var failure = await Assert.ThrowsAsync<ProcessorApiException> (async () => await client.SetPowerAsync (101, HomeApiPowerState.Off));
		Assert.That (failure!.StatusCode, Is.EqualTo ((HttpStatusCode)status));
		Assert.That (handler.Calls.Select (c => c.Path), Is.EqualTo (new[] { "login", "mediarooms/101/power/off" }));
		Assert.That ((await client.GetMediaRoomAsync (101)).Id, Is.EqualTo (101));
		Assert.That (handler.Calls.Count (c => c.Method == HttpMethod.Post), Is.EqualTo (1));
		}

	[Test]
	public async Task SecondExpiredReadStopsWithoutAnotherLogin ()
		{
		var handler = new ScriptedHandler (Login (), Response ("{}", HttpStatusCode.Unauthorized), Login ("new-key"), Response ("{}", (HttpStatusCode)511));
		await using var client = Create (handler);
		await Assert.ThrowsAsync<ProcessorApiException> (async () => await client.GetMediaRoomsAsync ());
		Assert.That (handler.Calls.Count, Is.EqualTo (4));
		}

	[Test]
	public async Task IdleSessionRenewsBeforeAControlRequest ()
		{
		var clock = new TestClock ();
		var handler = new ScriptedHandler (Login (), Response (Rooms), Login ("fresh"), Response (CommandSuccess), Response ("{}"));
		await using var client = Create (handler, clock);
		await client.GetRoomsAsync ();
		clock.Now += TimeSpan.FromMinutes (10);
		Assert.That ((await client.SetPowerAsync (101, HomeApiPowerState.Off)).Succeeded, Is.True);
		Assert.That (handler.Calls.Select (c => c.Path), Is.EqualTo (new[] { "login", "rooms", "login", "mediarooms/101/power/off" }));
		Assert.That (handler.Calls[3].Key, Is.EqualTo ("fresh"));
		}

	[Test]
	public async Task DisconnectAfterSendingControlDoesNotRetry ()
		{
		var handler = new ScriptedHandler (Login (), new HttpRequestException ("synthetic loss"), Response ("{}"));
		await using var client = Create (handler);
		var exception = await Assert.ThrowsAsync<ProcessorApiException> (async () => await client.SetVolumeAsync (101, 10));
		Assert.That (exception!.Message, Does.Contain ("uncertain"));
		Assert.That (handler.Calls.Count (c => c.Method == HttpMethod.Post), Is.EqualTo (1));
		}

	[TestCase ("""{"version":"2.0"}""")]
	[TestCase ("""{"AuthKey":""}""")]
	[TestCase ("""{"AuthKey":"bad key"}""")]
	public async Task LoginWithoutValidKeyStopsBeforeAnyControl (string json)
		{
		var handler = new ScriptedHandler (Response (json));
		await using var client = Create (handler);
		await Assert.ThrowsAsync<ProcessorApiException> (async () => await client.SetMuteAsync (101, true));
		Assert.That (handler.Calls.Select (c => c.Path), Is.EqualTo (new[] { "login" }));
		}

	[TestCase ("{}")]
	[TestCase ("""{"Result":[{"id":101}]}""")]
	[TestCase ("""{"status":"other"}""")]
	[TestCase ("""{"status":null}""")]
	public async Task MalformedControlOutcomeIsNeverAccepted (string json)
		{
		var handler = new ScriptedHandler (Login (), Response (json), Response ("{}"));
		await using var client = Create (handler);
		await Assert.ThrowsAsync<ProcessorApiException> (async () => await client.SetMuteAsync (101, true));
		Assert.That (handler.Calls.Count (c => c.Method == HttpMethod.Post), Is.EqualTo (1));
		}

	[Test]
	public async Task InvalidInputsAreRejectedBeforeLogin ()
		{
		var handler = new ScriptedHandler ();
		await using var client = Create (handler);
		Assert.Throws<ArgumentOutOfRangeException> (() => client.SelectSourceAsync (101, 0));
		Assert.Throws<ArgumentOutOfRangeException> (() => client.SetMuteAsync (0, true));
		Assert.Throws<ArgumentOutOfRangeException> (() => client.SetVolumeAsync (101, 101));
		Assert.Throws<ArgumentOutOfRangeException> (() => client.SetPowerAsync (101, (HomeApiPowerState)42));
		Assert.That (handler.Calls, Is.Empty);
		}

	[Test]
	public async Task WrongMediaRoomIdentityIsRejected ()
		{
		var handler = new ScriptedHandler (Login (), Response (ModernMedia), Response ("{}"));
		await using var client = Create (handler);
		await Assert.ThrowsAsync<ProcessorApiException> (async () => await client.GetMediaRoomAsync (102));
		}

	[TestCase ("{\"id\":0,\"sourceName\":\"Invalid\"}")]
	[TestCase ("{\"id\":201,\"sourceName\":\"One\"},{\"id\":201,\"sourceName\":\"Duplicate\"}")]
	public async Task InvalidSourceInventoryIsRejected (string sources)
		{
		string json = "{\"mediaRooms\":[{\"id\":101,\"roomId\":22,\"name\":\"Example\",\"availableSources\":[" + sources + "]}]}";
		var handler = new ScriptedHandler (Login (), Response (json), Response ("{}"));
		await using var client = Create (handler);
		await Assert.ThrowsAsync<ProcessorApiException> (async () => await client.GetMediaRoomsAsync ());
		}

	[Test]
	public async Task CancelledControlIsNotRepeated ()
		{
		var handler = new ScriptedHandler (Login (), new TaskCanceledException ("synthetic timeout"), Response ("{}"));
		await using var client = Create (handler);
		await Assert.ThrowsAsync<TaskCanceledException> (async () => await client.SetMuteAsync (101, true));
		Assert.That (handler.Calls.Count (c => c.Method == HttpMethod.Post), Is.EqualTo (1));
		}

	[Test]
	public async Task DirectConnectRequiresValidTokenAndPin ()
		{
		var invalidPin = new HomeApiConnectionOptions { Host = "processor.example", CertificateSha256 = "" };
		await Assert.ThrowsAsync<ArgumentException> (async () => await HomeApiClient.ConnectAsync (invalidPin, Token));
		var validPin = invalidPin with { CertificateSha256 = new string ('A', 64) };
		await Assert.ThrowsAsync<ArgumentException> (async () => await HomeApiClient.ConnectAsync (validPin, "invalid token"));
		}

	[Test]
	public async Task ProcessorSessionBootstrapKeepsTheV2GuardAndPassesPinnedEndpoint ()
		{
		var handler = new ScriptedHandler ();
		var http = new HttpClient (handler) { BaseAddress = new Uri ("https://processor.example/cws/api/") };
		http.DefaultRequestHeaders.Add (HomeApiClient.TokenHeader, Token);
		var endpoint = new HomeApiConnectionOptions { Host = "processor.example", HttpsPort = 443, CertificateSha256 = new string ('A', 64) };
		await using var processor = new ProcessorConnection (http, homeApiOptions: endpoint);
		var publicHandler = new ScriptedHandler (Login (), Response (ModernMedia), Response ("{}"));
		await using var home = await processor.OpenHomeApiAsync ((options, token, _) =>
			{
			Assert.That (options, Is.EqualTo (endpoint));
			Assert.That (token, Is.EqualTo (Token));
			return System.Threading.Tasks.Task.FromResult (Create (publicHandler));
			}, default);
		await Assert.ThrowsAsync<ArgumentException> (async () => await processor.GetAsync<object> ("mediarooms"));
		Assert.That ((await home.GetMediaRoomAsync (101)).Id, Is.EqualTo (101));
		Assert.That (handler.Calls, Is.Empty);
		}

	private sealed record Call (HttpMethod Method, string Path, string? Token, string? Key, bool HasContent);
	private sealed class ScriptedHandler (params object[] responses) : HttpMessageHandler
		{
		private readonly Queue<object> _responses = new (responses);
		internal List<Call> Calls { get; } = [];
		protected override Task<HttpResponseMessage> SendAsync (HttpRequestMessage request, CancellationToken cancellationToken)
			{
			string? Header (string name) => request.Headers.TryGetValues (name, out var values) ? values.Single () : null;
			Calls.Add (new (request.Method, request.RequestUri!.AbsolutePath["/cws/api/".Length..], Header (HomeApiClient.TokenHeader), Header (HomeApiClient.KeyHeader), request.Content != null));
			Assert.That (request.RequestUri.Host, Is.EqualTo ("processor.example"));
			if (_responses.Count == 0)
				throw new InvalidOperationException ("Unexpected synthetic Home API request.");
			return _responses.Dequeue () switch
				{
				HttpResponseMessage response => System.Threading.Tasks.Task.FromResult (response),
				Exception exception => System.Threading.Tasks.Task.FromException<HttpResponseMessage> (exception),
				_ => throw new InvalidOperationException ()
				};
			}
		}

	private sealed class TestClock : TimeProvider
		{
		internal DateTimeOffset Now = DateTimeOffset.UnixEpoch;
		public override DateTimeOffset GetUtcNow () => Now;
		}
	}
