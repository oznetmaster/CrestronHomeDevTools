// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet;

namespace CrestronHomeDevTools;

public sealed record DiscoveredCrestronDevice (string Address, string Name);

public enum DeviceStatusOutcome { Succeeded, Unsupported, Failed, NoData, TimedOut, NotAttempted, Rejected }
public enum DeviceStatusTransport { Ssh, Ctp }

public sealed record DeviceStatusSection (string Command, DeviceStatusOutcome Outcome, string? Response);

/// <summary>Direct device information. Missing fields were not established by a successful console response.</summary>
public sealed record CrestronDeviceStatusReport (string Address, int Port, DeviceStatusTransport Transport, string ConsolePrompt, string? Model, string? FirmwareVersion,
	string? HardwareRevision, string? HomeProgramVersion, string? HostName, string? SerialNumber, string? TouchSettableId,
	IReadOnlyList<string> MacAddresses, string? PanelStatus, DateTimeOffset ObservedUtc,
	IReadOnlyList<DeviceStatusSection> Sections);

/// <summary>Discovers native network devices and reads fixed diagnostic commands over pinned SSH or explicitly selected CTP.</summary>
public static class CrestronDeviceStatus
	{
	private static readonly string[] CommonCommands = ["ver", "ver -v", "hostname", "estatus", "uptime", "iptable"];
	private static readonly Regex InitialPrompt = new (@"(?:^|[\r\n])(?<prompt>[A-Za-z0-9][A-Za-z0-9_.:-]{0,80}>)", RegexOptions.CultureInvariant);
	private static readonly Regex AuthenticationPrompt = new (@"(?:^|[\r\n])\s*(?:login|user\s*name|password)\s*:", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
	private static readonly Regex VersionLine = new (@"^(?<model>[A-Za-z0-9][A-Za-z0-9_.-]*)\s+(?:[^\[\r\n]*\s+)?\[[vV]?(?<version>[0-9][A-Za-z0-9_.-]*)(?:\s|\])", RegexOptions.CultureInvariant);
	private static readonly Regex TouchSettableId = new (@"#(?<id>[0-9A-Fa-f]{8})(?=\s|\])", RegexOptions.CultureInvariant);
	private static readonly Regex PanelModel = new (@"^(TSW|TST|TSR|TSS|TPMC|TPS|TS)-?[0-9]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
	private static readonly Regex MacLine = new (@"^\s*MAC\s+Address[\s.]*:\s*(?<mac>(?:[0-9A-Fa-f]{2}[:.-]){5}[0-9A-Fa-f]{2}|[0-9A-Fa-f]{12})(?:\s|$)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
	private static readonly Regex UnsupportedResponse = new (@"^\s*(?:ERROR:\s*)?(?:unknown command|unrecognized command|invalid command|command not (?:found|supported)|not supported|unsupported command)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
	private static readonly Regex RejectedResponse = new (@"^\s*(?:ERROR:\s*)?bad or incomplete command\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
	private const int MaxResponseLength = 65536;

	/// <summary>Find devices answering native Crestron discovery, including devices that are not Home processors.</summary>
	public static async Task<IReadOnlyList<DiscoveredCrestronDevice>> DiscoverAsync (CancellationToken token = default)
		 => (await NativeDiscovery.FindNamesAsync (token).ConfigureAwait (false))
			.Select (entry => new DiscoveredCrestronDevice (entry.Key, entry.Value))
			.OrderBy (device => device.Name, StringComparer.OrdinalIgnoreCase).ThenBy (device => device.Address).ToArray ();

	/// <summary>Read firmware, hardware/network information, uptime, and panel status when applicable.</summary>
	/// <param name="host">The explicitly selected Crestron device.</param>
	/// <param name="port">Its SSH console port.</param>
	/// <param name="credential">The login bound to that device.</param>
	/// <param name="sshFingerprint">An independently verified SSH.NET SHA-256 host key fingerprint.</param>
	/// <param name="timeout">The maximum wait for each read or authentication step.</param>
	/// <param name="includePanelStatus">Also read panelStatus on a panel whose model is not recognized automatically.</param>
	/// <param name="token">Cancellation token for the entire operation.</param>
	public static async Task<CrestronDeviceStatusReport> ReadAsync (string host, int port, NetworkCredential credential,
		string sshFingerprint, TimeSpan timeout, bool includePanelStatus = false, CancellationToken token = default)
		{
		ValidateEndpoint (host, port);
		ArgumentNullException.ThrowIfNull (credential);
		ArgumentException.ThrowIfNullOrWhiteSpace (sshFingerprint);
		ValidateTimeout (timeout);
		using var client = new SshClient (host, port, credential.UserName, credential.Password);
		client.ConnectionInfo.Timeout = timeout;
		client.HostKeyReceived += (_, e) => e.CanTrust = string.Equals (e.FingerPrintSHA256, sshFingerprint, StringComparison.Ordinal);
		using (var deadline = CancellationTokenSource.CreateLinkedTokenSource (token))
			{
			deadline.CancelAfter (timeout);
			await client.ConnectAsync (deadline.Token).ConfigureAwait (false);
			}
		using var shell = client.CreateShellStream ("xterm", 100, 24, 800, 600, MaxResponseLength);
		return await ReadCoreAsync (new SshConsole (client, shell), host, timeout, includePanelStatus, token, port).ConfigureAwait (false);
		}

	/// <summary>Read status from an explicitly selected device that already accepts unauthenticated CTP. No credentials are transmitted.</summary>
	public static async Task<CrestronDeviceStatusReport> ReadCtpAsync (string host, int port, TimeSpan timeout,
		bool includePanelStatus = false, CancellationToken token = default)
		{
		ValidateEndpoint (host, port);
		ValidateTimeout (timeout);
		using var client = new TcpClient ();
		using (var deadline = CancellationTokenSource.CreateLinkedTokenSource (token))
			{
			deadline.CancelAfter (timeout);
			await client.ConnectAsync (host, port, deadline.Token).ConfigureAwait (false);
			}
		using NetworkStream stream = client.GetStream ();
		stream.WriteTimeout = (int)Math.Ceiling (timeout.TotalMilliseconds);
		return await ReadCoreAsync (new CtpConsole (client, stream), host, timeout, includePanelStatus, token, port, DeviceStatusTransport.Ctp).ConfigureAwait (false);
		}

	internal static async Task<CrestronDeviceStatusReport> ReadCoreAsync (IUptimeSession session, string host, TimeSpan timeout,
		bool includePanelStatus, CancellationToken token, int port = 22, DeviceStatusTransport transport = DeviceStatusTransport.Ssh)
		{
		ValidateTimeout (timeout);
		string prompt = await ReadPromptAsync (session, timeout, transport == DeviceStatusTransport.Ctp, token).ConfigureAwait (false);
		var responseEnd = new Regex (@"(?:^|[\r\n])" + Regex.Escape (prompt) + @"[ \t]*(?=[\r\n]|$)", RegexOptions.CultureInvariant);
		var sections = new List<DeviceStatusSection> ();
		bool available = true;
		await ReadSectionAsync (CommonCommands[0]).ConfigureAwait (false);
		var (model, version, tsid) = ParseVersion (sections[0]);
		if (includePanelStatus || PanelModel.IsMatch (model ?? prompt.TrimEnd ('>')))
			await ReadSectionAsync ("panelStatus").ConfigureAwait (false);
		foreach (string command in CommonCommands[1..])
			await ReadSectionAsync (command).ConfigureAwait (false);
		var lines = sections.Where (section => section.Outcome == DeviceStatusOutcome.Succeeded)
			.SelectMany (section => section.Response!.Split ('\n')).ToArray ();
		string? hostName = ReadUniqueField (lines, @"Host\s*Name");
		string? serialNumber = ReadUniqueField (lines, @"Serial\s*(?:Number|No\.?)");
		string? hardwareRevision = ReadUniqueField (lines, @"Hardware\s+Version");
		string? homeProgramVersion = ReadUniqueField (lines, "PYNG-HUB-SetupProgram");
		string? panelStatus = ReadUniqueField (sections.Where (section => section.Command == "panelStatus" && section.Outcome == DeviceStatusOutcome.Succeeded)
			.SelectMany (section => section.Response!.Split ('\n')), @"Panel\s*Status");
		var macAddresses = lines.Select (line => MacLine.Match (line)).Where (match => match.Success)
			.Select (match => NormalizeMac (match.Groups["mac"].Value)).Distinct (StringComparer.OrdinalIgnoreCase).ToArray ();
		return new (host, port, transport, prompt, model, version, hardwareRevision, homeProgramVersion, hostName, serialNumber, tsid, macAddresses, panelStatus, DateTimeOffset.UtcNow, sections.AsReadOnly ());

		async Task ReadSectionAsync (string command)
			{
			token.ThrowIfCancellationRequested ();
			if (!available || !session.IsConnected)
				{
				sections.Add (new (command, DeviceStatusOutcome.NotAttempted, null));
				return;
				}
			// Clear unsolicited output left after the previous prompt. Never issue another
			// command on a session whose previous response failed to reach its prompt.
			using var deadline = CancellationTokenSource.CreateLinkedTokenSource (token);
			deadline.CancelAfter (timeout);
			var buffer = new StringBuilder ();
			try
				{
				_ = session.ReadAvailable ();
				deadline.Token.ThrowIfCancellationRequested ();
				session.WriteLine (command);
				while (true)
					{
					deadline.Token.ThrowIfCancellationRequested ();
					buffer.Append (session.ReadAvailable ());
					if (buffer.Length > MaxResponseLength) throw new InvalidDataException ("Device status response exceeded its limit.");
					string text = buffer.ToString ();
					if (transport == DeviceStatusTransport.Ctp && AuthenticationPrompt.IsMatch (text))
						throw new UnauthorizedAccessException ("The device requires console authentication. Select the authenticated SSH transport.");
					var end = responseEnd.Match (text);
					if (end.Success)
						{
						string response = StripEcho (text[..end.Index], command, prompt);
						sections.Add (new (command, Classify (response), response.Length == 0 ? null : response));
						return;
						}
					if (!session.IsConnected) throw new IOException ("Device disconnected before the console response completed.");
					await Task.Delay (30, deadline.Token).ConfigureAwait (false);
					}
				}
			catch (OperationCanceledException) when (!token.IsCancellationRequested)
				{
				sections.Add (new (command, DeviceStatusOutcome.TimedOut, null));
				available = false;
				}
			catch (Exception exception) when (exception is IOException or Renci.SshNet.Common.SshException)
				{
				sections.Add (new (command, DeviceStatusOutcome.Failed, null));
				available = false;
				}
			}
		}

	private static async Task<string> ReadPromptAsync (IUptimeSession session, TimeSpan timeout, bool requestCtpPrompt, CancellationToken token)
		{
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource (token);
		deadline.CancelAfter (timeout);
		var buffer = new StringBuilder ();
		var start = System.Diagnostics.Stopwatch.StartNew ();
		bool requested = false;
		while (true)
			{
			deadline.Token.ThrowIfCancellationRequested ();
			buffer.Append (session.ReadAvailable ());
			if (buffer.Length > MaxResponseLength) throw new InvalidDataException ("Device console prompt exceeded its limit.");
			string text = buffer.ToString ();
			if (AuthenticationPrompt.IsMatch (text))
				throw new UnauthorizedAccessException ("The device requires console authentication. Select the authenticated SSH transport.");
			var match = InitialPrompt.Match (text);
			if (match.Success) return match.Groups["prompt"].Value;
			if (!session.IsConnected) throw new IOException ("Device disconnected before its Crestron console prompt was received.");
			// Some legacy CTP devices are silent until a carriage return requests the console prompt.
			// Send at most one empty line, only if no banner or login prompt has appeared.
			if (requestCtpPrompt && !requested && buffer.Length == 0 && start.Elapsed >= TimeSpan.FromMilliseconds (300))
				{
				requested = true;
				deadline.Token.ThrowIfCancellationRequested ();
				session.WriteLine (string.Empty);
				}
			await Task.Delay (30, deadline.Token).ConfigureAwait (false);
			}
		}

	private static string StripEcho (string text, string command, string prompt)
		{
		string[] lines = text.ReplaceLineEndings ("\n").Trim ().Split ('\n');
		if (lines.Length > 0 && (lines[0].Trim ().Equals (command, StringComparison.OrdinalIgnoreCase) ||
			lines[0].Trim ().Equals (prompt + command, StringComparison.OrdinalIgnoreCase)))
			lines = lines[1..];
		return string.Join ('\n', lines).Trim ();
		}

	private static DeviceStatusOutcome Classify (string response)
		{
		if (response.Length == 0) return DeviceStatusOutcome.NoData;
		string[] lines = response.Split ('\n');
		if (lines.Any (line => UnsupportedResponse.IsMatch (line))) return DeviceStatusOutcome.Unsupported;
		if (lines.Any (line => RejectedResponse.IsMatch (line))) return DeviceStatusOutcome.Rejected;
		if (lines.Any (line => line.TrimStart ().StartsWith ("ERROR:", StringComparison.OrdinalIgnoreCase))) return DeviceStatusOutcome.Failed;
		return DeviceStatusOutcome.Succeeded;
		}

	private static (string? Model, string? Version, string? Tsid) ParseVersion (DeviceStatusSection section)
		{
		if (section.Outcome != DeviceStatusOutcome.Succeeded) return (null, null, null);
		var matchingLines = section.Response!.Split ('\n').Select (line => line.Trim ()).Where (line => VersionLine.IsMatch (line)).ToArray ();
		if (matchingLines.Length != 1) return (null, null, null);
		var version = VersionLine.Match (matchingLines[0]);
		var tsid = TouchSettableId.Match (matchingLines[0]);
		return (version.Groups["model"].Value, version.Groups["version"].Value, tsid.Success ? tsid.Groups["id"].Value.ToUpperInvariant () : null);
		}

	private static string? ReadUniqueField (IEnumerable<string> lines, string label)
		{
		var pattern = new Regex (@"^\s*" + label + @"\s*[:=]\s*(?<value>\S.*?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		var values = lines.Select (line => pattern.Match (line)).Where (match => match.Success)
			.Select (match => match.Groups["value"].Value).Distinct (StringComparer.OrdinalIgnoreCase).ToArray ();
		return values.Length == 1 ? values[0] : null;
		}

	private static string NormalizeMac (string mac)
		{
		string digits = mac.Replace (":", "").Replace ("-", "").Replace (".", "").ToUpperInvariant ();
		return string.Join (':', Enumerable.Range (0, 6).Select (index => digits.Substring (index * 2, 2)));
		}

	private static void ValidateTimeout (TimeSpan timeout)
		{
		if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes (2)) throw new ArgumentOutOfRangeException (nameof (timeout));
		}

	private static void ValidateEndpoint (string host, int port)
		{
		if (Uri.CheckHostName (host) == UriHostNameType.Unknown || port is < 1 or > 65535)
			throw new ArgumentException ("Provide a valid device address and port.");
		}

	private sealed class SshConsole (SshClient client, ShellStream shell) : IUptimeSession
		{
		public bool IsConnected => client.IsConnected;
		public string ReadAvailable () => shell.DataAvailable ? shell.Read () : string.Empty;
		public void WriteLine (string command) => shell.WriteLine (command);
		}

	private sealed class CtpConsole (TcpClient client, NetworkStream stream) : IUptimeSession
		{
		public bool IsConnected => client.Connected && !(client.Client.Poll (0, SelectMode.SelectRead) && client.Available == 0);
		public string ReadAvailable ()
			{
			if (!stream.DataAvailable) return string.Empty;
			byte[] buffer = new byte[4096];
			int length = stream.Read (buffer, 0, buffer.Length);
			return Encoding.Latin1.GetString (buffer, 0, length);
			}
		public void WriteLine (string command) => stream.Write (Encoding.ASCII.GetBytes (command + "\r"));
		}
	}
