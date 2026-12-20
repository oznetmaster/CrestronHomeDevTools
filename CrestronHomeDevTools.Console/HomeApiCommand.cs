// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using CrestronHomeDevTools;

internal static class HomeApiCommand
	{
	internal static async Task<int> RunAsync (string[] args, TextWriter output, TextWriter error, CancellationToken token,
		Func<HomeApiConnectionOptions, string, CancellationToken, Task<HomeApiClient>>? connect = null)
		{
		if (args.Length == 0 || args.SequenceEqual (["--help"]))
			{
			await output.WriteLineAsync ("""
            home-api rooms
            home-api media-rooms
            home-api media-room --id MEDIA_ZONE_ID
            home-api select-source --id MEDIA_ZONE_ID --source SOURCE_ID
            home-api power --id MEDIA_ZONE_ID --state on|off
            home-api volume --id MEDIA_ZONE_ID --level 0-100
            home-api mute --id MEDIA_ZONE_ID
            home-api unmute --id MEDIA_ZONE_ID

            Each command requires --processor HOST --credentials ABSOLUTE_BINDINGS_JSON.
            Optional --https-port PORT (443), --timeout SECONDS (30).
            Use --auth processor (default) with a Processor entry to open a separate Home Web API session from the authenticated V2 connection.
            Use --auth web-token with a HomeApi entry for a dedicated Web API token.
            Processor authentication also accepts --websocket-port PORT (49000).
            Media-zone IDs and ordinary room IDs can differ. Read the inventory before selecting a source.
            """);
			return 0;
			}
		try
			{
			string command = args[0];
			string[] commandOptions = command switch
				{
				"rooms" or "media-rooms" => [],
				"media-room" or "mute" or "unmute" => ["--id"],
				"select-source" => ["--id", "--source"],
				"power" => ["--id", "--state"],
				"volume" => ["--id", "--level"],
				_ => throw new ArgumentException ("Unknown Home Web API command.")
				};
			var options = new Dictionary<string, string> (StringComparer.Ordinal);
			for (int index = 1; index < args.Length; index += 2)
				if (index + 1 >= args.Length ||
					(!commandOptions.Contains (args[index]) && args[index] is not ("--processor" or "--credentials" or "--https-port" or "--timeout" or "--auth" or "--websocket-port")) ||
					!options.TryAdd (args[index], args[index + 1]))
					throw new ArgumentException ("Invalid or inapplicable Home Web API command option.");
			string Required (string name) =>
				options.GetValueOrDefault (name) is { Length: > 0 } value ? value : throw new ArgumentException ("Required Home Web API command option is missing.");
			int Number (string name, int minimum, int maximum, int? fallback = null)
				{
				if (fallback is int defaultValue && !options.ContainsKey (name)) return defaultValue;
				if (!int.TryParse (Required (name), NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < minimum || value > maximum)
					throw new ArgumentException ("Home Web API numeric option is outside its valid range.");
				return value;
				}
			string host = Required ("--processor");
			string bindingsPath = Required ("--credentials");
			if (Uri.CheckHostName (host) == UriHostNameType.Unknown || !Path.IsPathFullyQualified (bindingsPath))
				throw new ArgumentException ("Provide a valid hostname and absolute credential bindings path.");
			int port = Number ("--https-port", 1, 65535, 443);
			int timeout = Number ("--timeout", 1, 120, 30);
			string auth = options.GetValueOrDefault ("--auth", "processor");
			if (auth is not ("processor" or "web-token") || (auth == "web-token" && options.ContainsKey ("--websocket-port")))
				throw new ArgumentException ("Use processor or web-token authentication with matching connection options.");
			int websocketPort = Number ("--websocket-port", 1, 65535, 49000);
			int mediaId = commandOptions.Contains ("--id") ? Number ("--id", 1, int.MaxValue) : 0;
			int sourceId = command == "select-source" ? Number ("--source", 1, int.MaxValue) : 0;
			int level = command == "volume" ? Number ("--level", 0, 100) : 0;
			HomeApiPowerState state = command == "power" ? Required ("--state") switch
				{
				"on" => HomeApiPowerState.On,
				"off" => HomeApiPowerState.Off,
				_ => throw new ArgumentException ("Home Web API power state must be on or off.")
				} : default;

			if (!OperatingSystem.IsWindows ())
				throw new PlatformNotSupportedException ("Named encrypted Home Web API credentials require Windows.");
			var bindings = DevToolsCredentialBindings.Read (bindingsPath);
			if (auth == "processor")
				{
				var credential = bindings.Resolve (DevToolsCredentialPurpose.Processor, host);
				if ((credential.Port ?? 443) != port || string.IsNullOrWhiteSpace (credential.CertificateSha256))
					throw new InvalidOperationException ("Saved processor credentials do not match the selected HTTPS endpoint and verified pin.");
				var connection = new ProcessorConnectionOptions
					{
					Host = host, HttpsPort = port, WebSocketPort = websocketPort,
					CertificateSha256 = credential.CertificateSha256, RequestTimeout = TimeSpan.FromSeconds (timeout)
					};
				await using var processor = await ProcessorConnection.ConnectAsync (connection,
					new NetworkCredential (credential.UserName, credential.Password), token).ConfigureAwait (false);
				await using var client = await processor.OpenHomeApiAsync (token).ConfigureAwait (false);
				return await ExecuteAsync (client).ConfigureAwait (false);
				}
			else
				{
				var credential = bindings.Resolve (DevToolsCredentialPurpose.HomeApi, host, port);
				if (string.IsNullOrWhiteSpace (credential.CertificateSha256))
					throw new InvalidOperationException ("The Home Web API credential requires a verified HTTPS certificate pin.");
				var connection = new HomeApiConnectionOptions
					{
					Host = host, HttpsPort = port, CertificateSha256 = credential.CertificateSha256,
					RequestTimeout = TimeSpan.FromSeconds (timeout)
					};
				await using var client = await (connect ?? HomeApiClient.ConnectAsync) (connection, credential.Password, token).ConfigureAwait (false);
				return await ExecuteAsync (client).ConfigureAwait (false);
				}

			async Task<int> ExecuteAsync (HomeApiClient client)
				{
				object result = command switch
					{
					"rooms" => await client.GetRoomsAsync (token).ConfigureAwait (false),
					"media-rooms" => await client.GetMediaRoomsAsync (token).ConfigureAwait (false),
					"media-room" => await client.GetMediaRoomAsync (mediaId, token).ConfigureAwait (false),
					"select-source" => await client.SelectSourceAsync (mediaId, sourceId, token).ConfigureAwait (false),
					"power" => await client.SetPowerAsync (mediaId, state, token).ConfigureAwait (false),
					"volume" => await client.SetVolumeAsync (mediaId, level, token).ConfigureAwait (false),
					"mute" => await client.SetMuteAsync (mediaId, true, token).ConfigureAwait (false),
					"unmute" => await client.SetMuteAsync (mediaId, false, token).ConfigureAwait (false),
					_ => throw new InvalidOperationException ()
				};
				await output.WriteLineAsync (JsonSerializer.Serialize (result, new JsonSerializerOptions { WriteIndented = true }));
				return result is HomeApiCommandResult { Succeeded: false } ? 3 : 0;
				}
			}
		catch (ProcessorApiException exception)
			{
			await error.WriteLineAsync (exception.Message);
			return 3;
			}
		catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException or CryptographicException or PlatformNotSupportedException or JsonException)
			{
			await error.WriteLineAsync ("Home Web API command or private credential settings could not be validated. Use home-api --help.");
			return 2;
			}
		catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
			{
			await error.WriteLineAsync ("Home Web API request did not complete. No control command was automatically retried. Inspect the room state before repeating a command.");
			return 3;
			}
		}
	}
