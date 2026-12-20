// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Net;
using System.Text.Json;

namespace CrestronHomeDevTools;

/// <summary>Authenticated access to the documented Crestron Home Web API for room control.</summary>
public sealed class HomeApiClient : IAsyncDisposable
	{
	internal const string TokenHeader = "Crestron-RestAPI-AuthToken";
	internal const string KeyHeader = "Crestron-RestAPI-AuthKey";
	private static readonly JsonSerializerOptions Json = new () { PropertyNameCaseInsensitive = true };
	private static readonly TimeSpan SessionIdleLimit = TimeSpan.FromMinutes (9);
	private readonly HttpClient _http;
	private readonly SemaphoreSlim _requests = new (1);
	private readonly TimeProvider _clock;
	private string? _authorizationToken;
	private string? _key;
	private DateTimeOffset _lastActivity;
	private bool _disposed;

	internal HomeApiClient (HttpClient http, string token, TimeProvider? clock = null)
		{
		ValidateToken (token);
		_http = http;
		_authorizationToken = token;
		_clock = clock ?? TimeProvider.System;
		}

	/// <summary>Start a dedicated Home Web API session using a Web Authorization Token and independently verified HTTPS certificate pin.</summary>
	public static async Task<HomeApiClient> ConnectAsync (HomeApiConnectionOptions options, string authorizationToken,
		CancellationToken cancellationToken = default)
		{
		ArgumentNullException.ThrowIfNull (options);
		ValidateToken (authorizationToken);
		if (Uri.CheckHostName (options.Host) == UriHostNameType.Unknown)
			throw new ArgumentException ("Host must be a hostname or IP address.", nameof (options));
		if (options.HttpsPort is < 1 or > 65535 || options.RequestTimeout <= TimeSpan.Zero)
			throw new ArgumentOutOfRangeException (nameof (options));
		string pin = ProcessorConnection.NormalizePin (options.CertificateSha256)
			?? throw new ArgumentException ("An independently verified HTTPS certificate SHA-256 pin is required.", nameof (options));
		var handler = new HttpClientHandler
			{
			AllowAutoRedirect = false,
			UseCookies = false,
			ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
				ProcessorConnection.ValidateCertificate (certificate, errors, pin)
			};
		var http = new HttpClient (handler)
			{
			BaseAddress = new UriBuilder ("https", options.Host, options.HttpsPort, "/cws/api/").Uri,
			Timeout = options.RequestTimeout,
			MaxResponseContentBufferSize = 8 * 1024 * 1024
			};
		var client = new HomeApiClient (http, authorizationToken);
		try
			{
			await client.LoginAsync (cancellationToken).ConfigureAwait (false);
			return client;
			}
		catch { http.Dispose (); throw; }
		}

	/// <summary>Read all ordinary rooms and their Home Web API identifiers.</summary>
	public async Task<IReadOnlyList<HomeApiRoom>> GetRoomsAsync (CancellationToken cancellationToken = default)
		{
		var response = await SendAsync<RoomsResponse> (HttpMethod.Get, "rooms", cancellationToken).ConfigureAwait (false);
		if (response.Rooms == null || response.Rooms.Any (room => room == null || room.Id <= 0 || string.IsNullOrWhiteSpace (room.Name)) ||
			response.Rooms.Select (room => room.Id).Distinct ().Count () != response.Rooms.Length)
			throw new ProcessorApiException ("Home Web API returned an invalid room inventory.");
		return response.Rooms;
		}

	/// <summary>Read the media-zone inventory and the available controls for each zone.</summary>
	public async Task<IReadOnlyList<HomeApiMediaRoom>> GetMediaRoomsAsync (CancellationToken cancellationToken = default)
		{
		var response = await SendAsync<MediaRoomsResponse> (HttpMethod.Get, "mediarooms", cancellationToken).ConfigureAwait (false);
		return ValidateMediaRooms (response);
		}

	/// <summary>Read one media zone using its media-zone ID, which may differ from the ordinary room ID.</summary>
	public async Task<HomeApiMediaRoom> GetMediaRoomAsync (int mediaRoomId, CancellationToken cancellationToken = default)
		{
		var response = await SendAsync<MediaRoomsResponse> (HttpMethod.Get, MediaPath (mediaRoomId), cancellationToken).ConfigureAwait (false);
		var rooms = ValidateMediaRooms (response);
		if (rooms.Count != 1 || rooms[0].Id != mediaRoomId)
			throw new ProcessorApiException ("Home Web API did not return the requested media zone.");
		return rooms[0];
		}

	/// <summary>Select a source advertised by the media zone.</summary>
	public Task<HomeApiCommandResult> SelectSourceAsync (int mediaRoomId, int sourceId, CancellationToken cancellationToken = default)
		=> ControlAsync (MediaPath (mediaRoomId) + "/selectsource/" + PositiveId (sourceId, nameof (sourceId)), cancellationToken);

	/// <summary>Request discrete media-zone power on or off.</summary>
	public Task<HomeApiCommandResult> SetPowerAsync (int mediaRoomId, HomeApiPowerState state, CancellationToken cancellationToken = default)
		=> ControlAsync (MediaPath (mediaRoomId) + "/power/" + (state switch
			{
			HomeApiPowerState.On => "on",
			HomeApiPowerState.Off => "off",
			_ => throw new ArgumentOutOfRangeException (nameof (state))
			}), cancellationToken);

	/// <summary>Request absolute volume as a percentage from 0 through 100.</summary>
	public Task<HomeApiCommandResult> SetVolumeAsync (int mediaRoomId, int percent, CancellationToken cancellationToken = default)
		{
		ArgumentOutOfRangeException.ThrowIfNegative (percent);
		ArgumentOutOfRangeException.ThrowIfGreaterThan (percent, 100);
		return ControlAsync (MediaPath (mediaRoomId) + "/volume/" + percent.ToString (System.Globalization.CultureInfo.InvariantCulture), cancellationToken);
		}

	/// <summary>Request discrete mute or unmute.</summary>
	public Task<HomeApiCommandResult> SetMuteAsync (int mediaRoomId, bool muted, CancellationToken cancellationToken = default)
		=> ControlAsync (MediaPath (mediaRoomId) + (muted ? "/mute" : "/unmute"), cancellationToken);

	private async Task<HomeApiCommandResult> ControlAsync (string path, CancellationToken token)
		{
		var result = await SendAsync<HomeApiCommandResult> (HttpMethod.Post, path, token).ConfigureAwait (false);
		if (!result.Succeeded && !string.Equals (result.Status, "failure", StringComparison.OrdinalIgnoreCase))
			throw new ProcessorApiException ("Home Web API returned an unrecognized command outcome. Inspect the room state before retrying.");
		return result;
		}

	private async Task<T> SendAsync<T> (HttpMethod method, string path, CancellationToken token) where T : class
		{
		await _requests.WaitAsync (token).ConfigureAwait (false);
		try
			{
			ObjectDisposedException.ThrowIf (_disposed, this);
			if (_key == null || _clock.GetUtcNow () - _lastActivity >= SessionIdleLimit)
				await LoginAsync (token).ConfigureAwait (false);
			using var response = await SendAuthenticatedAsync (method, path, token).ConfigureAwait (false);
			if (SessionExpired (response.StatusCode))
				{
				_key = null;
				if (method == HttpMethod.Post)
					throw new ProcessorApiException ("Home Web API session expired. The control command was not retried; inspect the room state.", response.StatusCode);
				await LoginAsync (token).ConfigureAwait (false);
				using var retry = await SendAuthenticatedAsync (method, path, token).ConfigureAwait (false);
				if (SessionExpired (retry.StatusCode)) _key = null;
				return await ReadResponseAsync<T> (retry, method, token).ConfigureAwait (false);
				}
			return await ReadResponseAsync<T> (response, method, token).ConfigureAwait (false);
			}
		finally { _requests.Release (); }
		}

	private async Task LoginAsync (CancellationToken token)
		{
		_key = null;
		using var request = new HttpRequestMessage (HttpMethod.Get, "login");
		request.Headers.Add (TokenHeader, _authorizationToken!);
		using var response = await _http.SendAsync (request, token).ConfigureAwait (false);
		if (!response.IsSuccessStatusCode)
			throw new ProcessorApiException ("Home Web API token authentication failed.", response.StatusCode);
		string? key;
		if (response.Headers.TryGetValues (KeyHeader, out var headerKeys))
			{
			var values = headerKeys.ToArray ();
			if (values.Length != 1)
				throw new ProcessorApiException ("Home Web API login returned ambiguous authentication keys.");
			key = values[0];
			}
		else
			key = (await ReadJsonAsync<LoginResponse> (response, token).ConfigureAwait (false)).AuthKey;
		if (!ValidHeaderValue (key))
			throw new ProcessorApiException ("Home Web API login did not return a valid authentication key.");
		_key = key;
		_lastActivity = _clock.GetUtcNow ();
		}

	private async Task<HttpResponseMessage> SendAuthenticatedAsync (HttpMethod method, string path, CancellationToken token)
		{
		using var request = new HttpRequestMessage (method, path);
		request.Headers.Add (KeyHeader, _key!);
		request.Headers.Add (TokenHeader, _authorizationToken!);
		try { return await _http.SendAsync (request, token).ConfigureAwait (false); }
		catch (HttpRequestException exception) when (method == HttpMethod.Post)
			{
			throw new ProcessorApiException ("Home Web API command outcome is uncertain. Inspect the room state before retrying.", exception.StatusCode);
			}
		}

	private async Task<T> ReadResponseAsync<T> (HttpResponseMessage response, HttpMethod method, CancellationToken token) where T : class
		{
		if (!response.IsSuccessStatusCode)
			throw new ProcessorApiException (method == HttpMethod.Post ?
				"Home Web API command was not confirmed. Inspect the room state before retrying." :
				"Home Web API read failed.", response.StatusCode);
		_lastActivity = _clock.GetUtcNow ();
		try { return await ReadJsonAsync<T> (response, token).ConfigureAwait (false); }
		catch (ProcessorApiException) when (method == HttpMethod.Post)
			{
			throw new ProcessorApiException ("Home Web API command outcome is uncertain. Inspect the room state before retrying.");
			}
		}

	private static async Task<T> ReadJsonAsync<T> (HttpResponseMessage response, CancellationToken token) where T : class
		{
		try
			{
			await using var content = await response.Content.ReadAsStreamAsync (token).ConfigureAwait (false);
			return await JsonSerializer.DeserializeAsync<T> (content, Json, token).ConfigureAwait (false)
				?? throw new ProcessorApiException ("Home Web API returned an empty response.");
			}
		catch (JsonException) { throw new ProcessorApiException ("Home Web API returned an invalid response envelope."); }
		}

	internal static void ValidateToken (string token)
		{
		if (!ValidHeaderValue (token))
			throw new ArgumentException ("Use a valid Home Web API authorization token without whitespace or control characters.", nameof (token));
		}

	private static bool ValidHeaderValue (string? value) =>
		value is { Length: > 0 and <= 4096 } && value.All (c => c is >= '!' and <= '~');
	private static bool SessionExpired (HttpStatusCode status) => status is HttpStatusCode.Unauthorized or (HttpStatusCode)511;
	private static string PositiveId (int id, string parameter) => id > 0 ? id.ToString (System.Globalization.CultureInfo.InvariantCulture) :
		throw new ArgumentOutOfRangeException (parameter);
	private static string MediaPath (int mediaRoomId) => "mediarooms/" + PositiveId (mediaRoomId, nameof (mediaRoomId));

	private static IReadOnlyList<HomeApiMediaRoom> ValidateMediaRooms (MediaRoomsResponse response)
		{
		if (response.MediaRooms == null || response.MediaRooms.Any (room => room == null || room.Id <= 0 || room.RoomId <= 0 ||
			string.IsNullOrWhiteSpace (room.Name) || !ValidSources (room.AvailableSources)) ||
			response.MediaRooms.Select (room => room.Id).Distinct ().Count () != response.MediaRooms.Length)
			throw new ProcessorApiException ("Home Web API returned an invalid media-zone inventory.");
		return response.MediaRooms;
		}

	private static bool ValidSources (IReadOnlyList<HomeApiMediaSource>? sources) =>
		sources == null || (sources.All (source => source != null && source.Id > 0 && !string.IsNullOrWhiteSpace (source.SourceName)) &&
			sources.Select (source => source.Id).Distinct ().Count () == sources.Count);

	/// <summary>End the Home Web API session, without attempting to renew it if logout fails.</summary>
	public async ValueTask DisposeAsync ()
		{
		await _requests.WaitAsync ().ConfigureAwait (false);
		try
			{
			if (_disposed) return;
			_disposed = true;
			try
				{
				if (_key != null)
					{
					using var deadline = new CancellationTokenSource (TimeSpan.FromSeconds (5));
					using var response = await SendAuthenticatedAsync (HttpMethod.Get, "logout", deadline.Token).ConfigureAwait (false);
					}
				}
			catch (Exception error) when (error is HttpRequestException or OperationCanceledException) { }
			finally { _key = null; _authorizationToken = null; _http.Dispose (); }
			}
		finally { _requests.Release (); }
		}

	private sealed record LoginResponse (string? AuthKey);
	private sealed record RoomsResponse (HomeApiRoom[]? Rooms);
	private sealed record MediaRoomsResponse (HomeApiMediaRoom[]? MediaRooms);
	}
