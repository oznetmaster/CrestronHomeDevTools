// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Net;
using System.Text;
using System.Text.Json;

using CrestronHomeDevTools;

// Automation sends UTF-8 JSON. Do not decode redirected input using the Windows
// console's legacy code page; that corrupts a UTF-8 BOM and non-ASCII credentials.
if (Console.IsInputRedirected)
	Console.InputEncoding = new UTF8Encoding (false);

if (args.Length == 0 && !Console.IsInputRedirected)
	{
	// Interactive startup discovers processors and saves a reusable encrypted profile.
	var configured = await RunSafelyAsync (["configure"]);
	if (configured != 0)
		return configured;
	Console.Error.WriteLine ("Ready. Enter a CLI command (help lists commands), or exit.");
	while (true)
		{
		Console.Error.Write ("ch> ");
		var line = Console.ReadLine ();
		if (line == null || line.Trim ().Equals ("exit", StringComparison.OrdinalIgnoreCase))
			return 0;
		if (string.IsNullOrWhiteSpace (line))
			continue;
		try
			{
			await RunSafelyAsync (ConsoleCommandLine.Split (line), interactive: true);
			}
		catch (ArgumentException exception) { Console.Error.WriteLine (exception.Message); }
		}
	}
return await RunSafelyAsync (args);

static async Task<int> RunSafelyAsync (string[] args, bool interactive = false)
	{
	try
		{
		return await RunAsync (args, interactive);
		}
	catch (InvalidDataException)
		{
		Console.Error.WriteLine ("Command data could not be validated. Inspect the retained inputs and results; do not retry a submitted operation automatically.");
		return 3;
		}
	catch (IOException exception)
		{
		// Final lease cleanup can fail after the command itself has completed.
		Console.Error.WriteLine (exception.Message);
		return 3;
		}
	}

static async Task<int> RunAsync (string[] args, bool interactive = false)
	{
	if (args.FirstOrDefault () == "device-status")
		{
			using var deadline = new CancellationTokenSource (TimeSpan.FromMinutes (15));
			return await DeviceStatusCommand.RunAsync (args[1..], Console.Out, Console.Error, deadline.Token);
		}
	if (args.FirstOrDefault () == "home-api")
		{
		using var deadline = new CancellationTokenSource (TimeSpan.FromMinutes (5));
		return await HomeApiCommand.RunAsync (args[1..], Console.Out, Console.Error, deadline.Token);
		}
	if (args.FirstOrDefault () == "published-drivers")
		{
		using var deadline = new CancellationTokenSource (TimeSpan.FromSeconds (90));
		return await PublishedDriversCommand.RunAsync (args[1..], Console.Out, Console.Error, deadline.Token);
		}
	if (args.FirstOrDefault () == "submission-operator")
		return SubmissionOperatorCommand.Run (args[1..], Console.Out, Console.Error);
	if (args.FirstOrDefault () == "submission-release-intake")
		{
		using var deadline = new CancellationTokenSource (TimeSpan.FromMinutes (5));
		return await SubmissionReleaseIntakeCommand.RunAsync (args[1..], Console.In, Console.Out, Console.Error, deadline.Token);
		}
	if (args.FirstOrDefault () == "submission-setup")
		return SubmissionSetupCommand.Run (args[1..], Console.Out, Console.Error);
	if (args.FirstOrDefault () == "resources")
		return await ResourceSetupCommand.RunAsync (args[1..], Console.Out, Console.Error, CancellationToken.None);
	if (args.FirstOrDefault () == "credentials")
		return await CredentialSetupCommand.RunAsync (args[1..], Console.Out, Console.Error);
	if (args.FirstOrDefault () == "endurance-watch")
		{
		if (args.Length == 2 && args[1] == "--help")
			return await EnduranceWatchCommand.RunAsync (args[1..], Console.In, Console.Out, Console.Error, CancellationToken.None);
		bool rehearsal = args is ["submission-deliver", "--rehearsal", ..];
		if (interactive || (!rehearsal && !Console.IsInputRedirected && !args.Contains ("--credentials", StringComparer.Ordinal)))
			{
			Console.Error.WriteLine ("Endurance watch requires noninteractive execution and credentials on standard input.");
			return 2;
			}
		using var deadline = new CancellationTokenSource (TimeSpan.FromSeconds (90));
		return await EnduranceWatchCommand.RunAsync (args[1..], Console.In, Console.Out, Console.Error, deadline.Token);
		}
	if (args.FirstOrDefault () == "endurance-observe")
		{
		using var deadline = new CancellationTokenSource (TimeSpan.FromSeconds (45));
		return await EnduranceObservationCommand.RunAsync (args[1..], Console.In, Console.Out, Console.Error, deadline.Token);
		}
	if (args.FirstOrDefault () == "endurance-notify")
		{
		if (args.Length == 2 && args[1] == "--help")
			return await EnduranceNotificationCommand.RunAsync (args[1..], Console.In, Console.Out, Console.Error, CancellationToken.None);
		if (interactive || (!Console.IsInputRedirected && !args.Contains ("--credentials", StringComparer.Ordinal)))
			{
			Console.Error.WriteLine ("Endurance notification requires noninteractive execution and SMTP credentials on standard input or named encrypted bindings.");
			return 2;
			}
		using var deadline = new CancellationTokenSource (TimeSpan.FromSeconds (45));
		return await EnduranceNotificationCommand.RunAsync (args[1..], Console.In, Console.Out, Console.Error, deadline.Token);
		}
	if (args.FirstOrDefault () == "submission-map-evidence")
		return SubmissionEvidenceMappingCommand.Run (args[1..], Console.Out, Console.Error);
	if (args.FirstOrDefault () == "submission-import-prior-evidence")
		return SubmissionPriorEvidenceCommand.Run (args[1..], Console.Out, Console.Error);
	if (args.FirstOrDefault () == "submission-import-outage-evidence")
		return SubmissionOutageEvidenceCommand.Run (args[1..], Console.Out, Console.Error);
	if (args.FirstOrDefault () == "submission-combine-evidence")
		return SubmissionEvidenceCompositionCommand.Run (args[1..], Console.Out, Console.Error);
	if (args.FirstOrDefault () == "submission-assess-review")
		return SubmissionReviewAssessmentCommand.Run (args[1..], Console.Out, Console.Error);
	if (args.FirstOrDefault () is "submission-review-bundle-create" or "submission-review-bundle-check")
		return SubmissionReviewBundleCommand.Run (args[0] == "submission-review-bundle-create", args[1..], Console.Out, Console.Error);
	if (args.FirstOrDefault () is "submission-review-approval-preview" or "submission-review-approval-check")
		return SubmissionReviewApprovalCommand.Run (args[0] == "submission-review-approval-check", args[1..], Console.Out, Console.Error);
	if (args.FirstOrDefault () == "submission")
		{
		using var deadline = new CancellationTokenSource (TimeSpan.FromMinutes (45));
		ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; deadline.Cancel (); };
		Console.CancelKeyPress += cancel;
		try
			{
			return await SubmissionToolsCommand.RunAsync (args[1..], deadline.Token);
			}
		finally { Console.CancelKeyPress -= cancel; }
		}
	if (args.FirstOrDefault () == "submission-delivery-settings")
		{
		using var deadline = new CancellationTokenSource (TimeSpan.FromMinutes (10));
		ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; deadline.Cancel (); };
		Console.CancelKeyPress += cancel;
		try
			{
			return await SubmissionDispatchPreparationCommand.RunAsync (args[1..], Console.Out, Console.Error, deadline.Token);
			}
		finally { Console.CancelKeyPress -= cancel; }
		}
	if (args.FirstOrDefault () is "submission-deliver" or "submission-review-request-deliver")
		{
		if (interactive || (!Console.IsInputRedirected && !args.Contains ("--credentials", StringComparer.Ordinal)))
			{
			Console.Error.WriteLine ("Submission delivery requires protected noninteractive orchestration and credentials on standard input or named encrypted bindings.");
			return 2;
			}
		using var deadline = new CancellationTokenSource (TimeSpan.FromMinutes (45));
		ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; deadline.Cancel (); };
		Console.CancelKeyPress += cancel;
		try
			{
			return args[0] == "submission-review-request-deliver"
				? await SubmissionReviewRequestDispatchCommand.RunAsync (args[1..], Console.In, Console.Out, Console.Error, deadline.Token)
				: await SubmissionDispatchCommand.RunAsync (args[1..], Console.In, Console.Out, Console.Error, deadline.Token);
			}
		finally { Console.CancelKeyPress -= cancel; }
		}
	if (args is ["capabilities"])
		{
		Console.WriteLine (JsonSerializer.Serialize (new
			{
			SharedProcessorLease = 1,
			VerifiedPackageImport = true,
			ManagedChildCommissioning = 1,
			ManagedChildCleanup = 1
			}));
		return 0;
		}
	if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
		{
		Console.WriteLine ("""
            CrestronHomeDevTools - unofficial Crestron Home configuration CLI

            Inspect configuration (read-only):
              discover                 Find Crestron Home processors on the local network.
              capabilities             Show automation features without connecting.
              processor-capabilities   Read processor versions, schema and advertised command/property/port IDs.
              port-value --device ID --model MODEL --version VERSION --item ITEM
                         --provider ID --port-type TYPE --port NUMBER
                                       Prepare a version-aware I/O value; does not apply configuration.
              drivers [--search text]  List available driver packages and their catalogue IDs.
              published-drivers [--search text]
                                       Search the published Crestron portal independently of local copies.
                                       No processor required; Home compatibility is not established.
              stored-packages          Inspect retained packages and matching device references.
              compare-payload --package FILE --package-sha256 SHA256 --driver ID
                                       Reserve the processor and compare extracted package files.
                                       Does not install, update, reload or attest loaded memory.
              devices                  List installed devices, their IDs, names and room IDs.
              locations                List configured rooms and their IDs.
              room-create --name NAME
                                       Create or verify a Home room.
              room-remove-preview --room ID --name NAME
                                       Inspect room identity and dependencies (read-only).
              room-remove --room ID --name NAME
                                       Delete only an empty, unreferenced room after revalidation.
                   --allow-cascade --confirm-cascade HASH --processor PROCESSOR
                                       Explicitly allow the native cascade using the exact preview confirmation.
              ethernet-discover --address IPV4
                                       Find a native Ethernet device through the Home gateway.
              ethernet-commission --address IPV4 --model MODEL --name NAME --room ID
                    [--device-user USER] Add a native Ethernet device. If specified, prompt for its password.
              driver-configuration --device ID
                                       Show current settings; honour driver-defined masking.
              managed-children --device ID [--include-values true]
                                       Inspect advertised child descriptors; values are opt-in.
              monitor-managed-children --parents ID,ID [--duration 30] [--buffer 32]
                                       Read-only JSON-lines snapshots and observed child deltas.
                                       Add --include-values true only for private diagnostics.
              device-settings --device ID [--include-values true]
                                       Inspect advertised dynamic settings; never change them.
              driver-readiness --device ID --model MODEL --version VERSION
                                       Inspect current driver loading and configuration readiness.
              eligibility --driver ID  Show installed devices eligible for that driver update.
              reload-scope --device ID Show devices associated with a proposed driver reload.

            Protected optional submission delivery (uploads and emails):
              submission --help        Prepare help, review forms and evidence using bundled tools.
              submission-delivery-settings --settings PRIVATE_JSON --output NEW_PRIVATE_JSON
                                       Prepare bundled delivery settings for review; sends nothing.
              submission-deliver --settings FILE --settings-sha256 SHA256 --execute-approved
              submission-deliver --rehearsal --settings FILE --settings-sha256 SHA256 --execute-approved
                                       Use the local mock destination; no upload or email credentials.
                                       Revalidate approved artifacts before each external step.
                                       Requires private JSON credentials on redirected standard input.

            Save settings or prepare an update (no processor changes):
              submission-check --package FILE --driver GUID --version A.B.C.D
                --kind new|update [--support-email ADDRESS] [--support-website URL] [--developer-name-token TOKEN]
                Provide at least one approved public support contact: email or website.
                                       Check portal package structure offline; no submission occurs.
              submission-evidence-check --candidate FILE --candidate-sha256 SHA256
                --package FILE --policy FILE --template FILE --observations FILE --evidence DIR
                                       Check candidate, policy, form and retained evidence offline.
              submission-map-evidence --help
              submission-import-prior-evidence --help
              submission-import-outage-evidence --help
              submission-combine-evidence --help
                                       Import reviewed evidence mappings, preserving original records.
              submission-assess-review --help
                                       Assess complete-policy evidence and explicitly declared gaps.
              submission-review-bundle-create --help
              submission-review-bundle-check --help
                                       Retain and check private review evidence with pinned declarations.
              submission-review-approval-preview --help
              submission-review-approval-check --help
                                       Preview exact correspondence or check independent packet approval.
              submission-review-request-deliver --settings FILE --settings-sha256 SHA256 --execute-approved
                Deliver an independently approved unsigned request; private credentials arrive on standard input.
              submission-bundle-create --output FILE --candidate FILE --candidate-sha256 SHA256
                --package FILE --policy FILE --template FILE --observations FILE --evidence DIR
                                       Archive and validate referenced evidence in private storage.
              submission-bundle-check --bundle FILE --bundle-sha256 SHA256
                --candidate-sha256 SHA256 --scratch DIR
                                       Verify the retained archive against independent trusted pins.
              credentials --help       Set up reusable encrypted private inputs without connecting or sending.
              home-api --help           Use the documented Home Web API for room state and controls.
              device-status --help      Discover and read network device status, including touchpanels.
              resources --help         Inspect Windows prerequisites or select a named resource without changing it.
              configure                Choose a processor and save encrypted credentials locally.
              driver-updates [--output updates.json]
                                       Report available updates, versions, rooms and restart requirements.
              update-drivers --plan updates.json --all true --journal NEW_DIRECTORY
                [--drivers ID,ID instead of --all] [--confirm-reboot PROCESSOR]
                                       Use --allow-downgrade only with explicit --drivers IDs.
                                       Apply reviewed changes sequentially using existing credentials.
              plan-update --driver ID --output plan.json
                                       Save update versions and affected device IDs for review.

            Optional submission endurance monitoring:
              endurance-start --worker FILE --run DIR
                                       Verify a trusted producer and reserve the processor once.
              endurance-tick --worker FILE --run DIR
                                       Resume a due read-only probe; release on known pass/failure.
              endurance-status --worker FILE --run DIR
                                       Inspect retained progress offline, without running a probe.
              endurance-finish --worker FILE --run DIR
              endurance-stop --worker FILE --run DIR
                                       Release after a known terminal result; never guess ownership.
              endurance-export --worker FILE --run DIR
                                       Revalidate and export a passed endurance observation offline.
              endurance-health --worker FILE --snapshot FILE
                [--max-status-age-seconds 300] [--clock-tolerance-seconds 2]
                                       Assess a passive observer snapshot without collector locks.
                                       Exit 3 means attention required; sends no notification.
              endurance-notify --help
                                       Send authorized operational alerts with duplicate suppression.
              endurance-observe --help
                                       Read and assess local or remote Windows monitoring state.
              endurance-watch --help
                                       Observe once and notify, preserving failures and send history.
              Schedule tick only after explicit start. Interrupted runs require inspection.

            Change processor configuration:
              deploy --package FILE    Upload a .pkg by SFTP, import it and verify its version.
                                       Does not replace any installed driver instance.
              refresh [--receipt true] Import uploaded packages; optionally include correlated receipt.
                                       This does not update installed driver instances.
              update --plan plan.json [--allow-downgrade]
                                       Apply the reviewed version to every eligible instance.
                                       Refuses if versions or affected devices have changed.
              reload --device ID       Reload only the selected device's driver instance.
                                       Requires reload support and refuses a required reboot.
                                       For a platform, add --tree-devices ID,CHILD,... with
                                       the complete reviewed parent/descendant IDs. Rechecks
                                       scope and reloads the children too; verify readiness.

              activate --driver ID --name NAME --room ID [--device ID] [--allow-downgrade]
                                       Install if absent, upgrade if older, or verify loaded.
                                       Older target versions require --allow-downgrade.
                                       Downgrades automatically save a private Windows backup.
                                       Use --restore-backup on the return upgrade only.
                                       Supported on activate, update and explicit update-drivers.
                                       Masked credentials cannot be backed up.
                                       Waits for update readiness; refuses ambiguous targets.
              commission-child --input FILE --journal DIRECTORY
                                       Commission one managed child and enter its configuration.
                                       Record private receipts; exit 3 if configuration is required.
              remove-created-child --journal DIRECTORY
                                       Remove only the child recorded in the commissioning journal.
                                       Verify other devices are preserved; restore test state first.
              configure-driver --device ID --model NAME --version VERSION --input FILE
                                       Apply private initial settings or ordered wizard steps.
                                       Verify configured state; preserve existing configuration.
              move --device ID --model NAME --version VERSION --from-room ID --room ID
                                       Move a childless driver; verify identity, room and loaded state.
              remove --device ID --model NAME --version VERSION
                                       Remove a matching instance and verify it disappeared.
                                       Refuses reboot requirements or other affected devices.

            Reboot and interactive console:
              reboot                   Reboot the whole processor after typed confirmation.
                                       CLI requires --processor TARGET --confirm-reboot TARGET.
              help                     Show this command guide.
              exit                     Close the interactive console.

            Use an Id from 'drivers' for --driver, or from 'devices' for --device.
            Example: drivers --search Tests
            Run configure again to select a processor or change saved credentials.

            Options:
              --processor IP-or-system-name        Select processor for this command
              --profile name                      Saved encrypted profile (default: default)
              --settings private-settings.json    Optional private connection settings
              --credentials private-bindings.json Named encrypted processor credential; no environment overrides
              --timeout seconds                   Wait timeout (default 120; reboot 600)
              --help                              Show this help

            Connection settings may instead be supplied through environment variables:
              CRESTRON_HOME_HOST, CRESTRON_HOME_USER, CRESTRON_HOME_PASSWORD,
              CRESTRON_HOME_CERT_SHA256 (optional, verified SHA-256 certificate pin),
              CRESTRON_HOME_SSH_FINGERPRINT (required for mutations unless saved).

            Settings file fields: host, userName, password, certificateSha256,
              httpsPort (443), webSocketPort (49000), sshFingerprint (for mutations).
            Environment variables override file values. Passwords are never CLI arguments.

            Standard output: JSON results. Standard error: concise diagnostics.
            Exit codes: 0 success, 1 processor/operation error, 2 usage/settings error,
              3 timeout or unconfirmed outcome, 130 cancelled.
            Update/reload/refresh wait for an operation result on the same connection.
            Cancellation does not undo a submitted processor operation.
            """);
		return 0;
		}

	using var cancellation = new CancellationTokenSource ();
	ConsoleCancelEventHandler cancelHandler = (_, e) => { e.Cancel = true; cancellation.Cancel (); };
	Console.CancelKeyPress += cancelHandler;
	ProcessorOperationLease? lease = null;
	bool mutationSubmitted = false;
	bool mutationStopped = false;
	string? leaseReceiptPath = null;
	try
		{
		var command = args[0];
		var allowed = command switch
			{
				"configure" or "discover" => Array.Empty<string> (),
				"drivers" => ["search"],
				"driver-configuration" => ["device"],
				"driver-readiness" => ["device", "model", "version"],
				"devices" or "locations" or "processor-capabilities" or "stored-packages" => [],
				"room-create" => ["name"],
			"room-remove-preview" => ["room", "name"],
			"room-remove" => ["room", "name", "confirm-cascade"],
				"ethernet-discover" => ["address"],
				"ethernet-commission" => ["address", "model", "name", "room", "device-user"],
				"refresh" => ["receipt"],
				"managed-children" or "device-settings" => ["device", "include-values"],
				"monitor-managed-children" => ["parents", "duration", "buffer", "include-values"],
				"port-value" => ["device", "model", "version", "item", "provider", "port-type", "port"],
				"move" => ["device", "model", "version", "from-room", "room"],
				"reboot" => ["confirm-reboot"],
				"deploy" => ["package"],
				"compare-payload" => ["package", "package-sha256", "driver"],
				"submission-check" => ["package", "driver", "version", "kind", "developer-name-token", "support-email", "support-website"],
				"submission-evidence-check" => ["candidate", "candidate-sha256", "package", "policy", "template", "observations", "evidence"],
				"submission-bundle-create" => ["output", "candidate", "candidate-sha256", "package", "policy", "template", "observations", "evidence"],
				"submission-bundle-check" => ["bundle", "bundle-sha256", "candidate-sha256", "scratch"],
				"endurance-start" or "endurance-tick" or "endurance-status" or "endurance-finish" or "endurance-stop" or "endurance-export" => ["worker", "run"],
				"endurance-health" => ["worker", "snapshot", "max-status-age-seconds", "clock-tolerance-seconds"],
				"activate" => ["driver", "name", "room", "device"],
				"remove" => ["device", "model", "version"],
				"configure-driver" => ["device", "model", "version", "input"],
				"commission-child" => ["input", "journal"],
				"remove-created-child" => ["journal"],
				"eligibility" => ["driver"],
				"plan-update" => ["driver", "output"],
				"driver-updates" => ["output"],
				"update-drivers" => ["plan", "all", "drivers", "journal", "confirm-reboot"],
				"update" => ["plan"],
				"reload" => ["device", "tree-devices"],
				"reload-scope" => ["device"],
				_ => throw new ArgumentException ("Unknown command. Run with --help.")
				};
		var options = new Dictionary<string, string> (StringComparer.Ordinal);
		bool allowDowngrade = false;
		bool allowCascade = false;
		for (var index = 1; index < args.Length; index++)
			{
			if (args[index] == "--allow-cascade")
				{
				if (command != "room-remove" || allowCascade) throw new ArgumentException ("Unexpected or duplicate --allow-cascade.");
				allowCascade = true;
				continue;
				}
			if (args[index] is "--allow-downgrade" or "--restore-backup")
				{
				var flag = args[index][2..];
				if (command is not ("activate" or "update" or "update-drivers") || options.ContainsKey (flag))
					throw new ArgumentException ($"Unexpected or duplicate --{flag}.");
				bool enabled = true;
				if (index + 1 < args.Length && !args[index + 1].StartsWith ("--", StringComparison.Ordinal)
					&& !bool.TryParse (args[++index], out enabled))
					throw new ArgumentException ($"Use --{flag} alone or with true or false.");
				if (flag == "allow-downgrade") allowDowngrade = enabled;
				options.Add (flag, enabled.ToString ());
				continue;
				}
			if (!args[index].StartsWith ("--", StringComparison.Ordinal) || index + 1 == args.Length)
				throw new ArgumentException ("Options must use --name value pairs.");
			var key = args[index][2..];
			if (!allowed.Concat (["settings", "timeout", "profile", "processor", "credentials"]).Contains (key) || !options.TryAdd (key, args[index + 1]))
				throw new ArgumentException ("Unknown or duplicate option. Run with --help.");
			index++;
			}
		bool restoreBackup = options.GetValueOrDefault ("restore-backup") == bool.TrueString;
		if (restoreBackup && (allowDowngrade || options.ContainsKey ("all")))
			throw new ArgumentException ("Use --restore-backup only with an explicit upgrade, without --allow-downgrade or --all.");
		var preauthorizedReboot = command == "reboot" && RebootConfirmation.ValidateCliAuthorization (
			 options.GetValueOrDefault ("processor"), options.GetValueOrDefault ("confirm-reboot"), interactive && !Console.IsInputRedirected);
		string Required (string key) => options.TryGetValue (key, out var value) && !string.IsNullOrWhiteSpace (value) ? value : throw new ArgumentException ($"Missing --{key}.");
		IPAddress? ethernetAddress = null;
		int ethernetRoom = 0;
		NetworkCredential? ethernetCredential = null;
		if (command is "ethernet-discover" or "ethernet-commission")
			{
			var addressText = Required ("address");
			if (!IPAddress.TryParse (addressText, out ethernetAddress) || ethernetAddress.ToString () != addressText
				|| ethernetAddress.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || ethernetAddress.GetAddressBytes ()[0] is 0 or >= 224)
				throw new ArgumentException ("Provide a unicast IPv4 address in dotted decimal notation.");
			}
		if (command == "ethernet-commission")
			{
			if (!int.TryParse (Required ("room"), out ethernetRoom) || ethernetRoom <= 0)
				throw new ArgumentException ("Room ID must be a positive integer.");
			_ = Required ("model");
			_ = Required ("name");
			if (options.ContainsKey ("device-user"))
				{
				if (Console.IsInputRedirected) throw new ArgumentException ("Device credentials require an interactive console.");
				Console.Error.Write ("Ethernet device password: ");
				ethernetCredential = new NetworkCredential (Required ("device-user"), ProfileSetup.ReadPassword ());
				}
			}
		if (command == "room-create") _ = Required ("name");
		int removalRoom = 0;
		string? cascadeConfirmation = null;
		if (command is "room-remove-preview" or "room-remove")
			{
			if (!int.TryParse (Required ("room"), out removalRoom) || removalRoom <= 0)
				throw new ArgumentException ("Room ID must be a positive integer.");
			_ = Required ("name");
			if (allowCascade)
				{
				_ = Required ("processor");
				cascadeConfirmation = Required ("confirm-cascade");
				if (!System.Text.RegularExpressions.Regex.IsMatch (cascadeConfirmation, @"\A[0-9A-F]{64}\z"))
					throw new ArgumentException ("Use the exact CascadeConfirmation from a fresh preview on this processor.");
				}
			else if (options.ContainsKey ("confirm-cascade")) throw new ArgumentException ("--confirm-cascade requires --allow-cascade.");
			}
		var inspection = InspectionCommandOptions.Read (command, options);
		var timeout = TimeSpan.FromSeconds (command == "reboot" ? 600 : 120);
		if (options.TryGetValue ("timeout", out var timeoutText))
			{
			if (!int.TryParse (timeoutText, out var seconds) || seconds is < 1 or > 3600)
				throw new ArgumentException ("Timeout must be 1 to 3600 seconds.");
			timeout = TimeSpan.FromSeconds (seconds);
			}
		string? driverId = command is "eligibility" or "plan-update" or "activate" or "compare-payload" ? Required ("driver") : null;
		string? payloadPath = null, payloadHash = null;
		if (command == "compare-payload")
			{
			payloadPath = Required ("package");
			payloadHash = Required ("package-sha256");
			if (payloadHash.Length != 64 || !payloadHash.All (char.IsAsciiHexDigit))
				throw new ArgumentException ("Provide the trusted package SHA-256 as 64 hexadecimal characters.");
			if (timeout > TimeSpan.FromMinutes (10))
				throw new ArgumentException ("Payload comparison timeout must be at most 600 seconds.");
			if (!File.Exists (payloadPath))
				throw new ArgumentException ("The candidate package file does not exist.");
			}
		var deviceId = 0;
		if (command is "managed-children" or "device-settings")
			{
			if (!int.TryParse (Required ("device"), out deviceId))
				throw new ArgumentException ("Device ID must be an integer (system IDs including zero are allowed for inspection).");
			}
		if (command is "move" or "reload" or "reload-scope" or "remove" or "configure-driver" or "driver-configuration" or "driver-readiness" or "port-value")
			{
			if (!int.TryParse (Required ("device"), out deviceId) || deviceId <= 0)
				throw new ArgumentException ("Device ID must be a positive integer.");
			}
		ManagedDeviceRequest? managedRequest = command == "commission-child" ? ManagedDeviceCommissioning.ReadRequest (Required ("input")) : null;
		int[]? reloadTree = null;
		if (command == "reload" && options.TryGetValue ("tree-devices", out var treeText))
			{
			reloadTree = treeText.Split (',').Select (part => int.TryParse (part.Trim (), out var id) && id > 0
				? id : throw new ArgumentException ("--tree-devices requires comma-separated positive IDs.")).ToArray ();
			if (!reloadTree.Contains (deviceId) || reloadTree.Distinct ().Count () != reloadTree.Length)
				throw new ArgumentException ("--tree-devices must include the parent exactly once and contain no duplicates.");
			}
		string? managedJournal = command is "commission-child" or "remove-created-child" ? Required ("journal") : null;
		DriverConfiguration.Inputs? configurationInputs = null;
		DriverInstanceReady? configurationTarget = null;
		if (command == "configure-driver")
			{
			configurationInputs = DriverConfiguration.ReadInputs (Required ("input"));
			configurationTarget = new (deviceId, Required ("model"), Required ("version"), "Configure");
			if (!Version.TryParse (configurationTarget.Version, out _))
				throw new ArgumentException ("Expected driver version is invalid.");
			}
		var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, WriteIndented = true };
		var endurance = command.StartsWith ("endurance-", StringComparison.Ordinal) ? EnduranceCommands.Read (Required ("worker")) : null;
		if (command == "endurance-health")
			{
			if (!int.TryParse (options.GetValueOrDefault ("max-status-age-seconds", "300"), out int maximumAge) ||
				!int.TryParse (options.GetValueOrDefault ("clock-tolerance-seconds", "2"), out int tolerance))
				throw new ArgumentException ("Health time options must be whole seconds.");
			return EnduranceCommands.Health (Required ("snapshot"), endurance!, maximumAge, tolerance);
			}
		if (command is "endurance-status" or "endurance-export")
			return EnduranceCommands.Offline (command, Required ("run"), endurance!);
		if (command == "submission-bundle-create")
			{
			var report = SubmissionBundle.Create (Required ("output"), Required ("candidate"), Required ("candidate-sha256"),
				Required ("package"), Required ("policy"), Required ("template"), Required ("observations"),
				Required ("evidence"), DateTimeOffset.UtcNow, cancellation.Token);
			Console.WriteLine (JsonSerializer.Serialize (report, jsonOptions));
			return report.ValidationChecksPassed ? 0 : 1;
			}
		if (command == "submission-bundle-check")
			{
			var report = SubmissionBundle.Check (Required ("bundle"), Required ("bundle-sha256"), Required ("candidate-sha256"),
				Required ("scratch"), DateTimeOffset.UtcNow, cancellation.Token);
			Console.WriteLine (JsonSerializer.Serialize (report, jsonOptions));
			return report.ValidationChecksPassed ? 0 : 1;
			}
		if (command == "submission-evidence-check")
			{
			var report = SubmissionValidation.CheckFiles (Required ("candidate"), Required ("candidate-sha256"),
				Required ("package"), Required ("policy"), Required ("template"), Required ("observations"),
				Required ("evidence"), DateTimeOffset.UtcNow, cancellation.Token);
			Console.WriteLine (JsonSerializer.Serialize (report, jsonOptions));
			return report.ValidationChecksPassed ? 0 : 1;
			}
		if (command == "submission-check")
			{
			var kind = Required ("kind") switch
				{
					"new" => PortalSubmissionKind.NewDriver,
					"update" => PortalSubmissionKind.ExistingDriverUpdate,
					_ => throw new ArgumentException ("Submission kind must be new or update (an existing portal driver).")
					};
			var report = SubmissionPackage.Inspect (Required ("package"), new (
				Required ("driver"), Required ("version"), kind, options.GetValueOrDefault ("developer-name-token", ""), options.GetValueOrDefault ("support-email", ""))
				{
				PublicSupportWebsite = options.GetValueOrDefault ("support-website")
				});
			Console.WriteLine (JsonSerializer.Serialize (report, jsonOptions));
			return report.PackageChecksPassed ? 0 : 1;
			}
		if (command == "discover")
			{
			Console.WriteLine (JsonSerializer.Serialize (await ProcessorDiscovery.FindAsync (cancellation.Token), jsonOptions));
			return 0;
			}
		DriverUpdateReport? updateReport = null;
		AvailableDriverUpdate[] selectedUpdates = [];
		string? updateJournal = null;
		if (command == "update-drivers")
			{
			updateReport = DriverUpdateManager.ReadReport (Required ("plan"));
			if (options.TryGetValue ("all", out var allText) && allText != "true") throw new ArgumentException ("--all must be true.");
			selectedUpdates = DriverUpdateManager.SelectUpdates (updateReport, options.ContainsKey ("all"),
				options.TryGetValue ("drivers", out var chosen) ? chosen.Split (',', StringSplitOptions.TrimEntries) : [], options.ContainsKey ("confirm-reboot"), allowDowngrade);
			updateJournal = Required ("journal");
			if (Directory.Exists (updateJournal) || File.Exists (updateJournal)) throw new ArgumentException ("Choose a new update journal directory; never replay an earlier batch.");
			}
		DriverUpdatePlan? plan = null;
		if (command == "update")
			{
			plan = JsonSerializer.Deserialize<DriverUpdatePlan> (await File.ReadAllTextAsync (Required ("plan"), cancellation.Token), jsonOptions)
				 ?? throw new ArgumentException ("The plan file was empty.");
			if (plan.Eligibility == null) throw new ArgumentException ("The plan has no eligibility data.");
			DriverVersions.CheckDirection (plan.Eligibility.InstalledDriverVersion, plan.Eligibility.AvailableDriverVersion, allowDowngrade);
			}
		var output = command == "plan-update" ? Required ("output")
			: command == "driver-updates" && options.ContainsKey ("output") ? Required ("output") : null;
		if (output != null && File.Exists (output))
			throw new ArgumentException ("The plan output file already exists. Choose a new path.");
		if (options.ContainsKey ("settings") && options.ContainsKey ("profile"))
			throw new ArgumentException ("Use either --settings or --profile.");
		string? credentialBindings = options.GetValueOrDefault ("credentials");
		if (credentialBindings != null && (options.ContainsKey ("profile") || command == "configure"))
			throw new ArgumentException ("Named credentials cannot be combined with a profile or interactive configure. Use credentials configure to save an entry.");
		var store = new ProfileStore ();
		var profileName = options.GetValueOrDefault ("profile", "default");
		var settings = options.TryGetValue ("settings", out var file)
			 ? JsonSerializer.Deserialize<ConsoleSettings> (await File.ReadAllTextAsync (file, cancellation.Token), jsonOptions) ?? new () : new ConsoleSettings ();
		if (credentialBindings == null && file == null && store.Exists (profileName))
			{
			if (!OperatingSystem.IsWindows ())
				throw new PlatformNotSupportedException ("Saved profiles require Windows.");
			settings = store.Load (profileName);
			}
		else if (file == null && options.ContainsKey ("profile") && command != "configure")
			throw new ArgumentException ("The named profile does not exist. Run configure first.");
		if (command == "configure")
			{
			await ProfileSetup.ConfigureAsync (store, profileName, options.GetValueOrDefault ("processor"), settings, cancellation.Token);
			return 0;
			}
		string? Setting (string environmentName, string? fallback) => credentialBindings == null ? Environment.GetEnvironmentVariable (environmentName) ?? fallback : fallback;
		var selector = options.GetValueOrDefault ("processor") ?? Setting ("CRESTRON_HOME_HOST", settings.SystemName ?? settings.Host)
			 ?? throw new ArgumentException ("Run configure, choose --processor, or provide CRESTRON_HOME_HOST.");
		var host = IPAddress.TryParse (selector, out _) ? selector : (await ProcessorDiscovery.ResolveAsync (selector, cancellation.Token)).Address;
		if (credentialBindings != null)
			settings = ProcessorCredentialSettings.Resolve (credentialBindings, host, settings);
		var user = Setting ("CRESTRON_HOME_USER", settings.UserName) ?? throw new ArgumentException ("Provide a processor user in settings or CRESTRON_HOME_USER.");
		var password = Setting ("CRESTRON_HOME_PASSWORD", settings.Password) ?? throw new ArgumentException ("Provide a processor password in settings or CRESTRON_HOME_PASSWORD.");
		if (endurance != null)
			return await EnduranceCommands.RunAsync (command, Required ("run"), endurance,
				new (host, Setting ("CRESTRON_HOME_SSH_FINGERPRINT", settings.SshFingerprint)
					?? throw new ArgumentException ("Endurance monitoring requires a pinned SSH fingerprint.")),
				new NetworkCredential (user, password), cancellation.Token);
		var connectionOptions = new ProcessorConnectionOptions
			{
			Host = host,
			HttpsPort = settings.HttpsPort,
			WebSocketPort = settings.WebSocketPort,
			CertificateSha256 = Setting ("CRESTRON_HOME_CERT_SHA256", settings.CertificateSha256)
			};
		var updateTarget = command is "driver-updates" or "update-drivers" ? new DriverUpdateTarget (host, connectionOptions.HttpsPort,
			connectionOptions.WebSocketPort, connectionOptions.CertificateSha256?.ToUpperInvariant () ?? "") : null;
		if (command == "update-drivers")
			{
			if (updateReport!.Target != updateTarget) throw new ArgumentException ("Update report belongs to a different processor connection or certificate.");
			if (options.TryGetValue ("confirm-reboot", out var rebootTarget) && rebootTarget != selector)
				throw new ArgumentException ("--confirm-reboot must exactly match the selected processor name or address.");
			if (selectedUpdates.Length == 0)
				{
				Console.WriteLine (JsonSerializer.Serialize (new { State = "NoUpdatesSelected", Detail = "No confirmed upgrades match this selection and restart policy." }, jsonOptions));
				return 0;
				}
			}
		if (command is "update-drivers" or "move" or "reboot" or "activate" or "remove" or "deploy" or "refresh" or "reload" or "update" or "configure-driver" or "commission-child" or "remove-created-child" or "compare-payload"
			or "room-create" or "room-remove" or "ethernet-discover" or "ethernet-commission")
			{
			var leaseFingerprint = Setting ("CRESTRON_HOME_SSH_FINGERPRINT", settings.SshFingerprint)
				?? throw new ArgumentException ("This operation requires a verified SSH fingerprint for the shared lease. Run configure first.");
			lease = await ProcessorOperationLease.AcquireAsync (host, new NetworkCredential (user, password), leaseFingerprint, Guid.NewGuid ().ToString ("N"), cancellation.Token);
			var leaseDirectory = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.LocalApplicationData), "CrestronHomeDevTools", "Leases");
			Directory.CreateDirectory (leaseDirectory);
			leaseReceiptPath = Path.Combine (leaseDirectory, lease.Owner + ".json");
			await File.WriteAllTextAsync (leaseReceiptPath, JsonSerializer.Serialize (new
				{
				Host = host,
				SshFingerprint = leaseFingerprint,
				Owner = lease.Owner,
				State = "Held",
				Command = command
				}, jsonOptions), cancellation.Token);
			Console.Error.WriteLine ("Processor lease acquired; private receipt: " + leaseReceiptPath);
			}
		if (command == "compare-payload")
			{
			// The read-only file comparison needs no configuration-management connection.
			var match = await DriverPayloadInspection.CompareAsync (host, new NetworkCredential (user, password),
				Setting ("CRESTRON_HOME_SSH_FINGERPRINT", settings.SshFingerprint)!, payloadPath!, payloadHash!, driverId!, timeout, cancellation.Token);
			await lease!.VerifyAfterReconnectAsync (host, cancellation.Token);
			Console.WriteLine (JsonSerializer.Serialize (match, jsonOptions));
			return 0;
			}
		if (command == "reboot")
			{
			var fingerprint = Setting ("CRESTRON_HOME_SSH_FINGERPRINT", settings.SshFingerprint)
				 ?? throw new ArgumentException ("Reboot requires a verified SSH fingerprint. Run configure first.");
			// A profile label only applies to its saved target; never label an override with another processor's name.
			var name = selector == settings.SystemName || host == settings.Host ? settings.SystemName : selector;
			await using var previous = await ConfigurationClient.ConnectAsync (connectionOptions, new NetworkCredential (user, password), cancellation.Token);
			mutationSubmitted = true;
			var reboot = await ProcessorReboot.RequestAsync (new (host, name), new NetworkCredential (user, password), fingerprint,
				 (target, token) => preauthorizedReboot ? Task.FromResult (true) : RebootConfirmation.ConfirmAsync (target, Console.In, Console.Error, token), timeout, cancellation.Token);
			mutationStopped = reboot.Status == ProcessorRebootStatus.Cancelled;
			if (reboot.Status == ProcessorRebootStatus.Accepted)
				{
				Console.Error.WriteLine ("Reboot acknowledged; waiting for shutdown and authenticated Home startup while retaining the processor lease.");
				await using var recovered = await ProcessorRestartRecovery.WaitAsync (previous,
					ct => ConfigurationClient.ConnectAsync (connectionOptions, new NetworkCredential (user, password), ct), timeout, cancellation.Token);
				await lease!.VerifyAfterReconnectAsync (host, cancellation.Token);
				mutationStopped = true;
				}
			Console.WriteLine (JsonSerializer.Serialize (new
				{
				reboot.Status,
				StartupVerified = reboot.Status == ProcessorRebootStatus.Accepted && mutationStopped
				}, jsonOptions));
			Console.Error.WriteLine (reboot.Status switch
				{
					ProcessorRebootStatus.Cancelled => "Reboot cancelled; no command was sent.",
					ProcessorRebootStatus.Accepted => "Processor shutdown and authenticated Home startup verified.",
					_ => "Reboot outcome is unconfirmed. Inspect processor availability; the command was not retried."
					});
			return reboot.Status == ProcessorRebootStatus.Unconfirmed ? 3 : 0;
			}
		await using var client = await ConfigurationClient.ConnectAsync (connectionOptions, new NetworkCredential (user, password), cancellation.Token);
		if (command is "activate" or "update" or "update-drivers")
			client.Rollback = DriverRollback.ForConsole (connectionOptions, Console.Error.WriteLine, restoreBackup);
		List<DriverRollback.Pending>? pendingRollback = null;
		object? result;
		string? operationId = null;
		switch (command)
			{
			case "processor-capabilities":
				result = await client.GetCapabilitiesAsync (cancellation.Token);
				break;
			case "managed-children":
				result = await client.GetManagedChildrenAsync (deviceId, inspection.IncludeValues, cancellation.Token);
				break;
			case "device-settings":
				result = await client.InspectDeviceSettingsAsync (deviceId, inspection.IncludeValues, cancellation.Token);
				break;
			case "monitor-managed-children":
				result = await InspectionCommands.MonitorAsync (client, inspection, Console.Out, cancellation.Token);
				break;
			case "port-value":
				if (!int.TryParse (Required ("provider"), out var provider) || !uint.TryParse (Required ("port"), out var port))
					throw new ArgumentException ("Provide a device ID and unsigned port number.");
				result = await IoPortConnections.PrepareValueAsync (client, new (deviceId, Required ("model"), Required ("version"), "Inspect"),
					Required ("item"), new (provider, Required ("port-type"), port), cancellation.Token);
				break;
			case "driver-configuration":
				result = await DriverConfigurationInspection.GetAsync (client, deviceId, cancellation.Token);
				break;
			case "driver-readiness":
				result = await DriverReadiness.InspectAsync(client, deviceId, Required("model"), Required("version"), cancellationToken: cancellation.Token);
				break;
			case "remove-created-child":
				Console.Error.WriteLine ("Removing only the managed child recorded by this journal; checking preservation of other devices.");
				mutationSubmitted = true;
				result = await ManagedDeviceCommissioning.RemoveCreatedAsync (client, managedJournal!, timeout, cancellation.Token);
				break;
			case "commission-child":
				Console.Error.WriteLine ("Commissioning the selected managed child; recording its identity and configuration result in the private journal.");
				mutationSubmitted = true;
				result = await ManagedDeviceCommissioning.CommissionAsync (client, managedRequest!, managedJournal!, timeout, cancellation.Token);
				break;
			case "configure-driver":
				Console.Error.WriteLine ("Applying private initial configuration to the matching driver; waiting for configured state.");
				mutationSubmitted = true;
				result = await DriverConfiguration.ConfigureAsync (client, configurationTarget!, configurationInputs!, timeout, cancellation.Token);
				break;
			case "activate":
				if (!int.TryParse (Required ("room"), out var roomId) || roomId <= 0)
					throw new ArgumentException ("Room ID must be a positive integer.");
				int? existingId = null;
				if (options.TryGetValue ("device", out var existingText))
					{
					if (!int.TryParse (existingText, out var existingValue) || existingValue <= 0)
						throw new ArgumentException ("Device ID must be a positive integer.");
					existingId = existingValue;
					}
				Console.Error.WriteLine (allowDowngrade ? "Activating the requested driver version with explicit downgrade permission." : "Installing, updating or verifying the configured driver instance.");
				result = await DriverInstanceLifecycle.EnsureCoreAsync (client, driverId!, Required ("name"), roomId, existingId, timeout,
					allowDowngrade, cancellation.Token, null, () => mutationSubmitted = true);
				break;
			case "locations":
				result = await client.GetLocationsAsync (cancellation.Token);
				break;
			case "room-create":
				mutationSubmitted = true;
				result = await client.CreateRoomAsync (Required ("name"), timeout, cancellation.Token);
				break;
			case "room-remove-preview":
				result = await client.PreviewRoomRemovalAsync (removalRoom, Required ("name"), timeout, cancellation.Token);
				break;
			case "room-remove":
				result = await client.RemoveRoomCoreAsync (removalRoom, Required ("name"), timeout, cancellation.Token, cascadeConfirmation, () => mutationSubmitted = true);
				break;
			case "ethernet-discover":
				mutationSubmitted = true;
				result = await client.DiscoverNativeEthernetDeviceAsync (ethernetAddress!, timeout, cancellation.Token);
				break;
			case "ethernet-commission":
				mutationSubmitted = true;
				result = await client.CommissionNativeEthernetDeviceAsync (ethernetAddress!, Required ("model"), Required ("name"),
					ethernetRoom, timeout, ethernetCredential, cancellation.Token);
				break;
			case "move":
				if (!int.TryParse (Required ("from-room"), out var fromRoom) || fromRoom <= 0
					|| !int.TryParse (Required ("room"), out var toRoom) || toRoom <= 0)
					throw new ArgumentException ("Room IDs must be positive integers.");
				var moveModel = Required ("model");
				var moveVersion = Required ("version");
				mutationSubmitted = true;
				result = await client.MoveDriverInstanceAsync (deviceId, moveModel, moveVersion, fromRoom, toRoom, timeout, cancellation.Token);
				break;
			case "remove":
				mutationSubmitted = true;
				await client.RemoveDriverInstanceAsync (deviceId, Required ("model"), Required ("version"), timeout, cancellation.Token);
				result = new
					{
					DeviceId = deviceId,
					Removed = true
					};
				break;
			case "deploy":
				var sshFingerprint = Setting ("CRESTRON_HOME_SSH_FINGERPRINT", settings.SshFingerprint)
					?? throw new ArgumentException ("Deploy requires a verified SSH fingerprint. Run configure or provide CRESTRON_HOME_SSH_FINGERPRINT.");
				Console.Error.WriteLine ("Uploading package and refreshing the catalogue; installed instances will not be updated.");
				mutationSubmitted = true;
				result = await DriverDeployment.DeployAsync (client, host, new NetworkCredential (user, password), sshFingerprint, Required ("package"), timeout, cancellation.Token);
				break;
			case "driver-updates":
				var updateScan = await DriverUpdateManager.InspectAsync (client, updateTarget!, cancellation.Token);
				result = updateScan;
				Console.Error.WriteLine ($"Updates: {updateScan.Drivers.Count (r => r.Status == "UpdateAvailable")} without restart, {updateScan.Drivers.Count (r => r.Status == "RebootRequired")} requiring restart; {updateScan.UnresolvedDevices.Length} installed instances have unresolved catalogue mapping. Review {output ?? "the console report"}.");
				if (output != null)
					{
					await using var reportStream = new FileStream (output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
					await JsonSerializer.SerializeAsync (reportStream, result, jsonOptions, cancellation.Token);
					}
				break;
			case "update-drivers":
				DriverRebootHandler? updateReboot = options.ContainsKey ("confirm-reboot") ? new (
					(_, _) => Task.CompletedTask,
					async (_, previous, token) =>
						{
						await previous.RequestProcessorRebootAsync ((_, _) => Task.FromResult (true), "Reviewed driver update", token);
						var recovered = await ProcessorRestartRecovery.WaitAsync (previous,
							ct => ConfigurationClient.ConnectAsync (connectionOptions, new NetworkCredential (user, password), ct), timeout, token);
						try { await lease!.VerifyAfterReconnectAsync (host, token); return recovered; }
						catch { await recovered.DisposeAsync (); throw; }
						}) : null;
				Console.Error.WriteLine ($"Applying {selectedUpdates.Length} reviewed driver updates sequentially. Journal: {updateJournal}");
				mutationSubmitted = true;
				var batch = await DriverUpdateManager.ApplyAsync (client, updateTarget!, updateReport!, selectedUpdates.Select (r => r.DriverId).ToArray (),
					updateJournal!, timeout, allowDowngrade, updateReboot, cancellation.Token);
				mutationStopped = batch.SafeToReleaseReservation;
				Console.WriteLine (JsonSerializer.Serialize (batch, jsonOptions));
				if (batch.State != "Completed") Console.Error.WriteLine ("Update batch stopped. Inspect its journal; no operation was automatically retried.");
				return batch.State == "Completed" ? 0 : batch.SafeToReleaseReservation ? 1 : 3;
			case "drivers":
				result = await client.GetDriversAsync (options.GetValueOrDefault ("search"), cancellation.Token);
				break;
			case "stored-packages":
				result = await DriverPackageStorage.InspectAsync (client, host, new NetworkCredential (user, password),
					Setting ("CRESTRON_HOME_SSH_FINGERPRINT", settings.SshFingerprint) ?? throw new ArgumentException ("Storage inspection requires a verified SSH fingerprint."), cancellation.Token);
				break;
			case "devices":
				result = (await client.GetDevicesAsync (cancellation.Token)).Select (d => new { d.Id, d.Name, d.Model, d.LocationId });
				break;
			case "eligibility":
				result = await client.GetDriverUpdateEligibilityAsync (driverId!, cancellation.Token);
				break;
			case "plan-update":
				result = await client.PlanDriverUpdateAsync (driverId!, cancellation.Token);
				await using (var stream = new FileStream (output!, FileMode.CreateNew, FileAccess.Write, FileShare.None))
					await JsonSerializer.SerializeAsync (stream, result, jsonOptions, cancellation.Token);
				break;
			case "reload-scope":
				result = await client.GetReloadAffectedDevicesAsync (deviceId, cancellation.Token);
				break;
			case "refresh":
				mutationSubmitted = true;
				operationId = await client.BeginLocalDriverRefreshAsync (cancellation.Token);
				result = null;
				break;
			case "reload":
				mutationSubmitted = true;
				operationId = reloadTree == null
					? await client.BeginReloadDriverAsync (deviceId, cancellation.Token)
					: await client.BeginReloadDriverTreeAsync (deviceId, reloadTree, cancellation.Token);
				result = null;
				break;
			case "update":
				pendingRollback = await client.Rollback!.PrepareAsync (client, plan!.Eligibility, cancellation.Token);
				mutationSubmitted = true;
				operationId = await client.BeginDriverUpdateAsync (plan!, allowDowngrade, cancellation.Token);
				result = null;
				break;
			default:
				throw new ArgumentException ("Unknown command.");
			}
		if (operationId != null)
			{
			Console.Error.WriteLine ($"Submitted operation {operationId}; waiting for outcome.");
			var receipt = command == "refresh" && inspection.Receipt
				? await client.WaitForDriverRefreshReceiptAsync (operationId, timeout, cancellationToken: cancellation.Token) : null;
			var completedOperation = receipt?.Operation ?? await client.WaitForOperationAsync (operationId, timeout, cancellation.Token);
			result = receipt is null ? completedOperation : receipt;
			if (command == "update")
				result = await DriverUpdateOutput.CompleteAsync (client, completedOperation, plan!.Eligibility, pendingRollback, timeout, cancellation.Token);
			}
		mutationStopped = true;
		Console.WriteLine (JsonSerializer.Serialize (result, command == "monitor-managed-children" ? null : jsonOptions));
		if (command == "ethernet-discover" && result == null) return 1;
		if (result is NativeEthernetCommissioningResult commissioning && commissioning.Status != "Success") return 1;
		if (result is DriverReadinessReport readiness) return readiness.Ready ? 0 : 1;
		if (result is RoomRemovalPreview removal) return removal.Complete ? 0 : 1;
		if (result is ManagedDeviceResult { State: "ConfigurationRequired" })
			return 3;
		if (result is DriverRefreshReceipt importReceipt)
			return importReceipt.Operation.Succeeded ? 0 : importReceipt.Operation.Status == "Failed" ? 1 : 3;
		return result is OperationResult operation && !operation.Succeeded ? operation.Status == "Failed" ? 1 : 3 : 0;
		}
	catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
		Console.Error.WriteLine ("Cancelled locally. A submitted processor operation may still be running.");
		return 130;
		}
	catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
		{
		Console.Error.WriteLine ("Timed out. A submitted processor operation has an unknown outcome; inspect before retrying.");
		return 3;
		}
	catch (ArgumentException exception) { Console.Error.WriteLine (exception.Message); return 2; }
	catch (ProcessorBusyException exception) { Console.Error.WriteLine (exception.Message); return 3; }
	catch (Exception exception) when ((exception is IOException or InvalidDataException) && args[0] is "managed-children" or "monitor-managed-children" or "device-settings")
		{
		Console.Error.WriteLine ("Read-only inspection/monitoring failed: " + exception.Message);
		return 1;
		}
	catch (InvalidDataException exception) when (args[0] == "compare-payload")
		{
		Console.Error.WriteLine (exception.Message);
		return 1;
		}
	catch (Exception exception) when (exception is IOException or InvalidDataException && args[0].StartsWith ("endurance-", StringComparison.Ordinal))
		{
		if (args[0] == "endurance-health")
			{
			Console.Error.WriteLine ("Independent health observation could not be read. Check observer access and snapshot collection; no collector operation was attempted.");
			return 3;
			}
		Console.Error.WriteLine ("Endurance file or reservation state could not be confirmed. Inspect endurance-status and the private journal; do not restart the run.");
		return 3;
		}
	catch (JsonException) { Console.Error.WriteLine ("Invalid JSON settings, plan or processor response."); return 2; }
	catch (ProcessorApiException exception)
		{
		Console.Error.WriteLine (exception.Message);
		if (leaseReceiptPath != null && exception.DiagnosticResponse.HasValue)
			{
			try
				{
				var responsePath = await ProcessorFailureReceipt.WriteAsync (leaseReceiptPath, exception);
				Console.Error.WriteLine ("Private processor response retained: " + responsePath);
				}
			catch (Exception)
				{
				// A diagnostic write failure must not replace the processor failure or release its lease.
				Console.Error.WriteLine ("The private processor response could not be saved. The original failure and lease state still apply.");
				}
			}
		return 1;
		}
	catch (InvalidOperationException exception) { Console.Error.WriteLine (exception.Message); return 1; }
	catch (Exception) { Console.Error.WriteLine ("Connection or file operation failed. Check connectivity, trusted certificate, credentials and file access."); return 1; }
	finally
		{
		try
			{
			if (lease != null && (!mutationSubmitted || mutationStopped))
				{
				using var cleanup = new CancellationTokenSource (TimeSpan.FromSeconds (20));
				await lease.ReleaseAsync (cleanup.Token);
				if (leaseReceiptPath != null)
					await File.WriteAllTextAsync (leaseReceiptPath, JsonSerializer.Serialize (new
						{
						Owner = lease.Owner,
						State = "Released"
						}));
				}
			else if (lease != null)
				Console.Error.WriteLine ("Processor lease retained: submitted operation or reboot startup has not been confirmed stopped. Inspect the private receipt and processor before releasing it.");
			}
		catch { throw new IOException ("Processor lease release could not be confirmed; inspect the private receipt before another operation."); }
		finally { lease?.Dispose (); Console.CancelKeyPress -= cancelHandler; }
		}
	}

internal sealed record ConsoleSettings
	{
	public string? Host
		{
		get; init;
		}
	public string? SystemName
		{
		get; init;
		}
	public string? UserName
		{
		get; init;
		}
	public string? SshFingerprint
		{
		get; init;
		}
	public string? Password
		{
		get; init;
		}
	public string? CertificateSha256
		{
		get; init;
		}
	public int HttpsPort { get; init; } = 443;
	public int WebSocketPort { get; init; } = 49000;
	}
