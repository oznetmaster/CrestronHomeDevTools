// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Net;
using System.Net.Sockets;
using System.Text;
using NUnit.Framework;

namespace CrestronHomeDevTools.Tests;

[TestFixture]
public sealed class CrestronDeviceStatusTests
	{
	private static Dictionary<string, string[]> Replies (string model) => new ()
		{
		["ver"] = [$"ver\r\n{model} [v2.001.0008 (synthetic)]\r\n{model}", ">"],
		["ver -v"] = [$"ver -v\r\nSerial Number: SYNTHETIC\r\n{model}>"],
		["hostname"] = [$"hostname\r\nHostname : Example-Panel\r\n{model}>"],
		["estatus"] = [$"MAC Address: 02-00-00-00-00-01\r\nMAC Address: 020000000002\r\n{model}>"],
		["uptime"] = [$"The system has been running for 0 days 00:01:02.00\r\n{model}>"],
		["iptable"] = [$"IP Table\r\n03 192.0.2.10 ONLINE\r\n{model}>"],
		["panelStatus"] = [$"panelStatus\r\nPanel Status: Standby\r\n{model}>"],
		};

	[Test]
	public async Task PanelReportReadsOnlyFixedCommandsAndWaitsForCompleteResponses ()
		{
		var session = new FakeConsole ("TSW-1070", Replies ("TSW-1070"));
		var report = await CrestronDeviceStatus.ReadCoreAsync (session, "192.0.2.10", TimeSpan.FromSeconds (1), false, default);
		using (Assert.EnterMultipleScope ())
			{
			Assert.That (session.Commands, Is.EqualTo (new[] { "ver", "panelStatus", "ver -v", "hostname", "estatus", "uptime", "iptable" }));
			Assert.That (report.Model, Is.EqualTo ("TSW-1070"));
			Assert.That (report.FirmwareVersion, Is.EqualTo ("2.001.0008"));
			Assert.That (report.SerialNumber, Is.EqualTo ("SYNTHETIC"));
			Assert.That (report.HostName, Is.EqualTo ("Example-Panel"));
			Assert.That (report.PanelStatus, Is.EqualTo ("Standby"));
			Assert.That (report.MacAddresses, Is.EqualTo (new[] { "02:00:00:00:00:01", "02:00:00:00:00:02" }));
			Assert.That (report.Sections.Select (section => section.Outcome), Is.All.EqualTo (DeviceStatusOutcome.Succeeded));
			Assert.That (report.Sections.Single (section => section.Command == "panelStatus").Response, Is.EqualTo ("Panel Status: Standby"));
			}
		}

	[TestCase (false, 6)]
	[TestCase (true, 7)]
	public async Task OtherDevicesReadCommonSectionsAndAllowExplicitPanelStatus (bool panel, int count)
		{
		string model = "CEN-IO-COM-102";
		var replies = Replies (model);
		replies["panelStatus"] = [$"ERROR: Unknown command\r\n{model}>" ];
		replies["uptime"] = [$"ERROR: invalid command\r\n{model}>" ];
		var session = new FakeConsole (model, replies);
		var report = await CrestronDeviceStatus.ReadCoreAsync (session, "192.0.2.10", TimeSpan.FromSeconds (1), panel, default);
		Assert.That (session.Commands, Has.Count.EqualTo (count));
		Assert.That (report.Sections.Single (section => section.Command == "uptime").Outcome, Is.EqualTo (DeviceStatusOutcome.Unsupported));
		Assert.That (report.PanelStatus, Is.Null);
		if (panel) Assert.That (report.Sections.Single (section => section.Command == "panelStatus").Outcome, Is.EqualTo (DeviceStatusOutcome.Unsupported));
		}

	[Test]
	public async Task OlderPanelRejectsPanelStatusButCompletesOtherQueries ()
		{
		var replies = Replies ("TSW-760");
		replies["panelStatus"] = ["ERROR: Bad or Incomplete Command\r\nTSW-760>"];
		var session = new FakeConsole ("TSW-760", replies);
		var report = await CrestronDeviceStatus.ReadCoreAsync (session, "192.0.2.10", TimeSpan.FromSeconds (1), false, default, 41795, DeviceStatusTransport.Ctp);
		Assert.That (report.Sections.Single (section => section.Command == "panelStatus").Outcome, Is.EqualTo (DeviceStatusOutcome.Rejected));
		Assert.That (report.Sections.Where (section => section.Command != "panelStatus").Select (section => section.Outcome), Is.All.EqualTo (DeviceStatusOutcome.Succeeded));
		Assert.That (report.PanelStatus, Is.Null);
		Assert.That (session.Commands, Has.Count.EqualTo (7));
		}

	[Test]
	public async Task TimeoutStopsSubsequentQueriesAndDoesNotParsePartialResponse ()
		{
		var replies = Replies ("TSW-1070");
		replies["ver -v"] = ["Serial Number: INCOMPLETE\r\n"];
		var session = new FakeConsole ("TSW-1070", replies);
		var report = await CrestronDeviceStatus.ReadCoreAsync (session, "192.0.2.10", TimeSpan.FromMilliseconds (150), false, default);
		Assert.That (session.Commands, Is.EqualTo (new[] { "ver", "panelStatus", "ver -v" }));
		Assert.That (report.Sections[2].Outcome, Is.EqualTo (DeviceStatusOutcome.TimedOut));
		Assert.That (report.Sections.Skip (3).Select (section => section.Outcome), Is.All.EqualTo (DeviceStatusOutcome.NotAttempted));
		Assert.That (report.SerialNumber, Is.Null);
		}

	[Test]
	public async Task UnsolicitedAndAmbiguousFieldsDoNotBecomeDeviceIdentity ()
		{
		var replies = Replies ("CP4-R");
		replies["hostname"] = ["Host Name: one\r\nHost Name: two\r\nCP4-R>"];
		replies["ver -v"] = ["CP4-R>"];
		var session = new FakeConsole ("CP4-R", replies, "Serial Number: BEFORE-REQUEST\r\nCP4-R>");
		var report = await CrestronDeviceStatus.ReadCoreAsync (session, "192.0.2.10", TimeSpan.FromSeconds (1), false, default);
		Assert.That (report.SerialNumber, Is.Null);
		Assert.That (report.HostName, Is.Null);
		Assert.That (report.Sections[1].Outcome, Is.EqualTo (DeviceStatusOutcome.NoData));
		}

	[Test]
	public async Task RevisionTwoProcessorVersionAndEthernetFormatAreParsed ()
		{
		var replies = Replies ("MC4-R");
		replies["ver"] = ["MC4-R (HW Ver 2) Cntrl Eng [v2.8000.00057 (Sep 17 2025), #1234ABCD] @E-020000000001\r\nMC4-R>"];
		replies["ver -v"] = ["Hardware Version: 2\r\nPYNG-HUB-SetupProgram: 4.012.0194\r\nMC4-R>"];
		replies["estatus"] = ["Ethernet Adapter [FEC1]:\r\n\tMAC Address ....... : 02.00.00.00.00.01\r\nMC4-R>"];
		var report = await CrestronDeviceStatus.ReadCoreAsync (new FakeConsole ("MC4-R", replies), "192.0.2.10", TimeSpan.FromSeconds (1), false, default);
		Assert.That (report.Model, Is.EqualTo ("MC4-R"));
		Assert.That (report.FirmwareVersion, Is.EqualTo ("2.8000.00057"));
		Assert.That (report.HardwareRevision, Is.EqualTo ("2"));
		Assert.That (report.HomeProgramVersion, Is.EqualTo ("4.012.0194"));
		Assert.That (report.TouchSettableId, Is.EqualTo ("1234ABCD"));
		Assert.That (report.SerialNumber, Is.Null);
		Assert.That (report.MacAddresses, Is.EqualTo (new[] { "02:00:00:00:00:01" }));
		}

	[Test]
	public async Task MissingConsolePromptSendsNoCommands ()
		{
		var session = new FakeConsole ("CP4-R", Replies ("CP4-R"), "Unexpected SSH shell\r\n");
		await Assert.CatchAsync<OperationCanceledException> (() => CrestronDeviceStatus.ReadCoreAsync (session, "192.0.2.10", TimeSpan.FromMilliseconds (120), false, default));
		Assert.That (session.Commands, Is.Empty);
		}

	[Test]
	public async Task LegacyCtpUsesSingleCarriageReturnFramingAndReadsPanelStatus ()
		{
		using var listener = new TcpListener (IPAddress.Loopback, 0);
		listener.Start ();
		int port = ((IPEndPoint)listener.LocalEndpoint).Port;
		using var deadline = new CancellationTokenSource (TimeSpan.FromSeconds (8));
		var commands = new List<string> ();
		var replies = Replies ("TSW-760");
		Task server = Task.Run (async () =>
			{
			using var connection = await listener.AcceptTcpClientAsync (deadline.Token);
			using var stream = connection.GetStream ();
			await stream.WriteAsync (Encoding.ASCII.GetBytes ("TSW-760>\r"), deadline.Token);
			while (commands.Count < 7)
				{
				string command = await ReadCtpLineAsync (stream, deadline.Token);
				commands.Add (command);
				string response = string.Concat (replies[command]).ReplaceLineEndings ("\r");
				await stream.WriteAsync (Encoding.ASCII.GetBytes (response), deadline.Token);
				}
			}, deadline.Token);
		var report = await CrestronDeviceStatus.ReadCtpAsync ("127.0.0.1", port, TimeSpan.FromSeconds (2), token: deadline.Token);
		await server;
		Assert.That (report.Transport, Is.EqualTo (DeviceStatusTransport.Ctp));
		Assert.That (report.Port, Is.EqualTo (port));
		Assert.That (report.PanelStatus, Is.EqualTo ("Standby"));
		Assert.That (commands, Is.EqualTo (new[] { "ver", "panelStatus", "ver -v", "hostname", "estatus", "uptime", "iptable" }));
		}

	[Test]
	public async Task LegacyCtpCliReportsRejectedPanelStatusWithoutConnectionFailure ()
		{
		using var listener = new TcpListener (IPAddress.Loopback, 0);
		listener.Start ();
		int port = ((IPEndPoint)listener.LocalEndpoint).Port;
		using var deadline = new CancellationTokenSource (TimeSpan.FromSeconds (8));
		var replies = Replies ("TSW-760");
		replies["panelStatus"] = ["ERROR: Bad or Incomplete Command\r\nTSW-760>"];
		Task server = Task.Run (async () =>
			{
			using var connection = await listener.AcceptTcpClientAsync (deadline.Token);
			using var stream = connection.GetStream ();
			await stream.WriteAsync (Encoding.ASCII.GetBytes ("TSW-760>\r"), deadline.Token);
			for (int index = 0; index < 7; index++)
				{
				string command = await ReadCtpLineAsync (stream, deadline.Token);
				await stream.WriteAsync (Encoding.ASCII.GetBytes (string.Concat (replies[command])), deadline.Token);
				}
			}, deadline.Token);
		using var output = new StringWriter ();
		using var error = new StringWriter ();
		int code = await DeviceStatusCommand.RunAsync (["--address", "127.0.0.1", "--transport", "ctp", "--ctp-port", port.ToString (System.Globalization.CultureInfo.InvariantCulture), "--timeout", "2"], output, error, deadline.Token);
		await server;
		Assert.That (code, Is.Zero);
		Assert.That (error.ToString (), Is.Empty);
		using var report = System.Text.Json.JsonDocument.Parse (output.ToString ());
		var panel = report.RootElement.GetProperty ("Sections").EnumerateArray ().Single (section => section.GetProperty ("Command").GetString () == "panelStatus");
		Assert.That (panel.GetProperty ("Outcome").GetString (), Is.EqualTo ("Rejected"));
		}

	[Test]
	public async Task SilentLegacyConsoleRequestsPromptOnce ()
		{
		var replies = Replies ("TSW-760");
		replies[string.Empty] = ["TSW-760>"];
		var session = new FakeConsole ("TSW-760", replies, string.Empty);
		var report = await CrestronDeviceStatus.ReadCoreAsync (session, "192.0.2.10", TimeSpan.FromSeconds (2), false, default, 41795, DeviceStatusTransport.Ctp);
		Assert.That (session.Commands[0], Is.Empty);
		Assert.That (session.Commands.Count (command => command.Length == 0), Is.EqualTo (1));
		Assert.That (report.PanelStatus, Is.EqualTo ("Standby"));
		}

	[TestCase ("Username:")]
	[TestCase ("Login:")]
	[TestCase ("Password:")]
	public async Task AuthenticatedLegacyConsoleDoesNotReceiveAnything (string banner)
		{
		var session = new FakeConsole ("TSW-760", Replies ("TSW-760"), banner);
		await Assert.ThrowsAsync<UnauthorizedAccessException> (() => CrestronDeviceStatus.ReadCoreAsync (session, "192.0.2.10", TimeSpan.FromSeconds (1), false, default, 41795, DeviceStatusTransport.Ctp));
		Assert.That (session.Commands, Is.Empty);
		}

	[Test]
	public async Task AuthenticationPromptDuringCtpReadStopsAllFurtherQueries ()
		{
		var replies = Replies ("TSW-760");
		replies["ver"] = ["Password:"];
		var session = new FakeConsole ("TSW-760", replies);
		await Assert.ThrowsAsync<UnauthorizedAccessException> (() => CrestronDeviceStatus.ReadCoreAsync (session, "192.0.2.10", TimeSpan.FromSeconds (1), false, default, 41795, DeviceStatusTransport.Ctp));
		Assert.That (session.Commands, Is.EqualTo (new[] { "ver" }));
		}

	[Test]
	public async Task CtpRejectsAuthenticationOptionsBeforeConnecting ()
		{
		using var output = new StringWriter ();
		using var error = new StringWriter ();
		Assert.That (await DeviceStatusCommand.RunAsync (["--address", "192.0.2.10", "--transport", "ctp", "--credentials", "private.json"], output, error, default), Is.EqualTo (2));
		Assert.That (output.ToString (), Is.Empty);
		}

	private static async Task<string> ReadCtpLineAsync (NetworkStream stream, CancellationToken token)
		{
		var bytes = new List<byte> ();
		var current = new byte[1];
		while (await stream.ReadAsync (current, token) == 1)
			{
			if (current[0] == '\r') return Encoding.ASCII.GetString (bytes.ToArray ());
			bytes.Add (current[0]);
			}
		throw new EndOfStreamException ("CTP client disconnected before writing a complete command.");
		}

	[TestCase ("--command")]
	[TestCase ("--password")]
	public async Task CliRejectsArbitraryCommandAndCredentialArguments (string option)
		{
		using var output = new StringWriter ();
		using var error = new StringWriter ();
		Assert.That (await DeviceStatusCommand.RunAsync (["--address", "192.0.2.10", option, "test"], output, error, default), Is.EqualTo (2));
		Assert.That (output.ToString (), Is.Empty);
		}

	private sealed class FakeConsole : IUptimeSession
		{
		private readonly Dictionary<string, string[]> _replies;
		private readonly Queue<string> _chunks = new ();
		public FakeConsole (string model, Dictionary<string, string[]> replies, string? initial = null)
			{
			_replies = replies;
			_chunks.Enqueue (initial ?? model + ">");
			}
		public List<string> Commands { get; } = [];
		public bool IsConnected => true;
		public string ReadAvailable () => _chunks.TryDequeue (out string? chunk) ? chunk : string.Empty;
		public void WriteLine (string command)
			{
			Commands.Add (command);
			foreach (string chunk in _replies[command]) _chunks.Enqueue (chunk);
			}
		}
	}
