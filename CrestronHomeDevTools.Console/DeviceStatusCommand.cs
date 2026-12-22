// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CrestronHomeDevTools;
using Renci.SshNet.Common;

internal static class DeviceStatusCommand
	{
	internal static async Task<int> RunAsync (string[] args, TextWriter output, TextWriter error, CancellationToken token)
		{
		if (args.Length == 0 || args.SequenceEqual (["--help"]))
			{
			await output.WriteLineAsync ("""
            device-status discover
            device-status home --processor HOST --device ID --credentials ABSOLUTE_BINDINGS_JSON
                               [--https-port PORT] [--websocket-port PORT] [--timeout SECONDS]
            device-status --address HOST --credentials ABSOLUTE_BINDINGS_JSON
                          [--auth device|processor] [--ssh-port PORT] [--timeout SECONDS] [--panel true|false]
            device-status --address HOST --transport ctp [--ctp-port PORT] [--timeout SECONDS] [--panel true|false]

            Discovers Crestron network devices without authentication, or reads one selected device over pinned SSH (default) or explicitly selected legacy CTP.
            The home subcommand reads an installed Home entity's online/ready/power feedback, driver status, and panelStatus when advertised.
            Device authentication uses its own CrestronDevice entry; processor authentication uses a matching Processor entry (SSH port 22).
            CTP port 41795 is unencrypted and sends no credentials. It is for devices already allowing unauthenticated console access.
            Fixed queries: ver, ver -v, hostname, estatus, uptime, iptable; panelStatus is added for recognized touchpanels or --panel true.
            Timeout is per authentication/response (default 10 seconds). No arbitrary console commands or configuration changes.
            """);
			return 0;
			}
		var json = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter () } };
		try
			{
			if (args.SequenceEqual (["discover"]))
				{
				await output.WriteLineAsync (JsonSerializer.Serialize (await CrestronDeviceStatus.DiscoverAsync (token).ConfigureAwait (false), json));
				return 0;
				}
			if (args[0] == "home")
				return await ReadHomeAsync (args[1..], output, json, token).ConfigureAwait (false);
			var options = new Dictionary<string, string> (StringComparer.Ordinal);
			for (int index = 0; index < args.Length; index += 2)
				if (index + 1 >= args.Length || args[index] is not ("--address" or "--credentials" or "--auth" or "--transport" or "--ssh-port" or "--ctp-port" or "--timeout" or "--panel") || !options.TryAdd (args[index], args[index + 1]))
					throw new ArgumentException ("Invalid device-status options.");
			string Required (string name) => options.GetValueOrDefault (name) is { Length: > 0 } value ? value : throw new ArgumentException ($"Missing {name}.");
			int Number (string option, int maximum, int fallback)
				{
				if (!options.ContainsKey (option)) return fallback;
				if (!int.TryParse (Required (option), NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < 1 || value > maximum)
					throw new ArgumentException ("Numeric device-status option is outside its valid range.");
				return value;
				}
			string host = Required ("--address");
			if (Uri.CheckHostName (host) == UriHostNameType.Unknown)
				throw new ArgumentException ("Provide a valid device hostname or IP.");
			bool panel = options.GetValueOrDefault ("--panel", "false") switch
				{
				"true" => true,
				"false" => false,
				_ => throw new ArgumentException ("Use true or false for panel.")
				};
			int timeout = Number ("--timeout", 120, 10);
			string transport = options.GetValueOrDefault ("--transport", "ssh");
			if (transport == "ctp")
				{
				if (options.ContainsKey ("--credentials") || options.ContainsKey ("--auth") || options.ContainsKey ("--ssh-port"))
					throw new ArgumentException ("Legacy CTP accepts no authentication or SSH options.");
				return await WriteReportAsync (await CrestronDeviceStatus.ReadCtpAsync (host, Number ("--ctp-port", 65535, 41795),
					TimeSpan.FromSeconds (timeout), panel, token).ConfigureAwait (false)).ConfigureAwait (false);
				}
			if (transport != "ssh" || options.ContainsKey ("--ctp-port"))
				throw new ArgumentException ("Select ssh or ctp with its applicable options.");
			string bindingsPath = Required ("--credentials");
			if (!Path.IsPathFullyQualified (bindingsPath)) throw new ArgumentException ("Provide an absolute credential bindings path.");
			var purpose = options.GetValueOrDefault ("--auth", "device") switch
				{
				"device" => DevToolsCredentialPurpose.CrestronDevice,
				"processor" => DevToolsCredentialPurpose.Processor,
				_ => throw new ArgumentException ("Use device or processor authentication.")
				};
			if (!OperatingSystem.IsWindows ()) throw new PlatformNotSupportedException ("Named encrypted credentials require Windows.");
			var bindings = DevToolsCredentialBindings.Read (bindingsPath);
			var credential = bindings.Resolve (purpose, host);
			int boundPort = purpose == DevToolsCredentialPurpose.Processor ? 22 : credential.Port ?? throw new InvalidOperationException ("Missing device SSH port.");
			if (Number ("--ssh-port", 65535, boundPort) != boundPort || string.IsNullOrWhiteSpace (credential.SshFingerprint))
				throw new InvalidOperationException ("Saved credentials do not match the selected SSH endpoint and verified pin.");
			var report = await CrestronDeviceStatus.ReadAsync (host, boundPort, new NetworkCredential (credential.UserName, credential.Password),
				credential.SshFingerprint, TimeSpan.FromSeconds (timeout), panel, token).ConfigureAwait (false);
			return await WriteReportAsync (report).ConfigureAwait (false);

			async Task<int> WriteReportAsync (CrestronDeviceStatusReport value)
				{
				await output.WriteLineAsync (JsonSerializer.Serialize (value, json));
				return value.Sections.Any (section => section.Outcome is DeviceStatusOutcome.Failed or DeviceStatusOutcome.TimedOut or DeviceStatusOutcome.NotAttempted) ||
					value.Sections.All (section => section.Outcome != DeviceStatusOutcome.Succeeded) ? 3 : 0;
				}
			}
		catch (Exception exception) when (exception is SshException or System.Net.Sockets.SocketException or OperationCanceledException or HttpRequestException or ProcessorApiException)
			{
			await error.WriteLineAsync ("The selected device's status query did not complete. Check its endpoint and console transport.");
			return 3;
			}
		catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException or CryptographicException or PlatformNotSupportedException or JsonException)
			{
			await error.WriteLineAsync ("Device-status options or private credential settings could not be validated. Use device-status --help.");
			return 2;
			}
		}

	private static async Task<int> ReadHomeAsync (string[] args, TextWriter output, JsonSerializerOptions json, CancellationToken token)
		{
		var options = new Dictionary<string, string> (StringComparer.Ordinal);
		for (int index = 0; index < args.Length; index += 2)
			if (index + 1 >= args.Length || args[index] is not ("--processor" or "--device" or "--credentials" or "--https-port" or "--websocket-port" or "--timeout") || !options.TryAdd (args[index], args[index + 1]))
				throw new ArgumentException ("Invalid Home device-status options.");
		string Required (string name) => options.GetValueOrDefault (name) is { Length: > 0 } value ? value : throw new ArgumentException ($"Missing {name}.");
		int Number (string option, int minimum, int maximum, int fallback)
			{
			if (!options.ContainsKey (option)) return fallback;
			if (!int.TryParse (Required (option), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < minimum || value > maximum)
				throw new ArgumentException ("Numeric Home device-status option is outside its valid range.");
			return value;
			}
		string host = Required ("--processor");
		string bindingsPath = Required ("--credentials");
		if (Uri.CheckHostName (host) == UriHostNameType.Unknown || !Path.IsPathFullyQualified (bindingsPath) ||
			!int.TryParse (Required ("--device"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int deviceId))
			throw new ArgumentException ("Provide a valid processor address, numeric installed device ID and absolute credential bindings path.");
		if (!OperatingSystem.IsWindows ()) throw new PlatformNotSupportedException ("Named encrypted credentials require Windows.");
		var credential = DevToolsCredentialBindings.Read (bindingsPath).Resolve (DevToolsCredentialPurpose.Processor, host);
		int port = Number ("--https-port", 1, 65535, credential.Port ?? 443);
		if (port != (credential.Port ?? 443) || string.IsNullOrWhiteSpace (credential.CertificateSha256))
			throw new InvalidOperationException ("Saved credentials do not match the selected processor HTTPS endpoint and verified pin.");
		var connectionOptions = new ProcessorConnectionOptions
			{
			Host = host, HttpsPort = port, WebSocketPort = Number ("--websocket-port", 1, 65535, 49000),
			CertificateSha256 = credential.CertificateSha256, RequestTimeout = TimeSpan.FromSeconds (Number ("--timeout", 1, 120, 10))
			};
		await using var client = await ConfigurationClient.ConnectAsync (connectionOptions, new NetworkCredential (credential.UserName, credential.Password), token).ConfigureAwait (false);
		var report = await HomeDeviceStatus.ReadAsync (client, deviceId, token).ConfigureAwait (false);
		await output.WriteLineAsync (JsonSerializer.Serialize (report, json));
		return 0;
		}
	}
