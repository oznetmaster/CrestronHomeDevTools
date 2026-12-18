# Driver update manager

The Windows desktop app and DevTools console can report available updates across installed Crestron Home drivers and apply a reviewed selection. This is general system maintenance, independent of submission testing. Version 1.29.0 includes the console commands and library APIs. The desktop checklist is built from source using the instructions below.

Build the console with the .NET 10 SDK from the repository root, then use the executable in `artifacts/console` for the commands below:

```powershell
dotnet publish CrestronHomeDevTools.Console/CrestronHomeDevTools.Console.csproj -c Release -o artifacts/console
```

## Desktop checklist (Windows)

Build with the .NET 10 SDK on Windows:

```powershell
dotnet publish CrestronHomeDevTools.DriverUpdates/CrestronHomeDevTools.DriverUpdates.csproj -c Release -o artifacts/driver-updates-desktop
```

Open `artifacts/driver-updates-desktop/CrestronHomeDevTools.DriverUpdates.exe`. This is a Windows desktop application with no console window; it calls the DevTools library directly. The .NET 10 Windows Desktop Runtime must be installed. Keep the published folder together when copying it to another computer.

1. Choose an existing DevTools **Saved connection** (called a profile in the console). Profiles belong to the Windows account that saved them. To create one, use the console's `configure` command first, including processor credentials and verified HTTPS/SSH trust, then reopen the app. The desktop app does not accept passwords on a command line or save a separate credential store.
2. The app finds processors on opening. Use **Find processors** to refresh the dropdown, choose a system name/IP address, then select **Scan drivers**. You can also type an address/name manually; leave it blank to use the saved connection’s processor. Any override must match the certificate and SSH identity trusted by the profile; it does not bypass trust verification. Scanning is read-only.
3. Review the checklist: driver, affected devices and rooms, installed/available versions, update status, processor restart requirement and result. Select a row to read its explanation. Unknown, unresolved, unsupported and conflicting entries remain visible but cannot be selected.
4. Tick individual eligible drivers, or **Select all eligible updates**. Select **Update selected** to review the target processor, exact versions and every affected instance. Nothing is submitted until this dialog is confirmed. Restart-required selections additionally require the **Allow the required processor restarts** checkbox. Cancel leaves the processor unchanged.
5. Watch the same rows progress through checking, updating, restarting (when required), verifying and their final results. Each update is verified before the next starts. More than one processor restart may be needed. Keep the app running until monitoring finishes; normal window closing is disabled during a scan or update.

**Updated** means that the new version, loaded state, instance identity and room have been verified. **Failed** means the processor reported failure. **Needs inspection** means the outcome is uncertain; later updates stop. **Not started** identifies remaining entries. The app preserves completed per-driver results even when a later operation or reservation cleanup fails. A new scan is required before another batch.

For updates that require no restart, either `Succeeded` or `Ended` starts verification. The batch advances only after every affected instance passes the checks. An explicit failure stops the batch. A missing or unknown outcome still requires inspection. Updates that require a restart still need the dedicated swap confirmation.

**Open run folder** shows the durable journal under `%LOCALAPPDATA%/CrestronHomeDevTools/DriverUpdates`. Its reservation receipt identifies whether the shared processor reservation was released or retained for inspection. A crash or forced application termination can leave an operation and reservation outstanding; do not simply repeat the update. Follow [Results and recovery](#results-and-recovery). The application monitors the selected batch while it is open; it does not install a background service or automatically resume/replay a batch after reopening.

The shared reservation prevents a batch from starting on a processor reserved by a participating submission or test workflow. It does not prevent unrelated manual changes through Configure Pro. The desktop tests use simulated processor responses and check selection, restart consent, progress and retained results. Actual update/restart behavior across driver families still needs live validation.

## List available updates

Display the report in the console using an existing processor profile:

```powershell
CrestronHomeDevTools.Console.exe driver-updates --profile development
```

To also save the report for a subsequent update operation, add `--output`:

```powershell
CrestronHomeDevTools.Console.exe driver-updates --profile development --output updates.json
```

The command reads installed devices, searches the processor's driver catalogue separately for each installed model (broad searches can be truncated) and asks Home which installed instances are eligible for each relevant catalogue entry. It does not download packages, refresh the catalogue, update a device or restart the processor. The JSON report is always printed to standard output. With `--output`, the same report is also saved; choose a new output filename for each scan. Without `--output`, no report file is created.

Each entry includes the driver and developer, installed and available versions, affected device names and room IDs, and one of these statuses:

| Status | Meaning |
| --- | --- |
| `UpdateAvailable` | Home confirms a newer version and its affected instances; no processor restart is required. |
| `RebootRequired` | A newer version is eligible but needs explicit restart authorization. |
| `Current` | Home reports equal installed and available versions, or a catalogue entry matching the installed model, developer and control type has the same version and Home returns no update eligibility. |
| `InstalledNewer` | Automatic selection skips this row. An explicit selection requires `--allow-downgrade` and full eligibility checks. |
| `Unsupported` | A newer version exists, but Home does not support an in-place update. |
| `Unknown` | Versions, eligibility, instance mapping or restart support could not be confirmed. |
| `Superseded` | A newer eligible catalogue version is reported for the same driver and affected instances. |
| `Conflict` | Catalogue entries overlap or their identity is ambiguous; neither is automatically selected. |

`UnresolvedDevices` lists installed driver instances for which the scan could not establish a catalogue mapping through Home’s eligible instance IDs or matching model, developer and control type. A current driver can return null update eligibility; identity matching is used only for reporting, never as permission to apply an update. An empty update selection is not proof that every driver is current if unknown or unresolved entries remain. Child drivers that Home updates through their platform may not have an independent catalogue entry.

This is the catalogue exposed by the selected processor at the recorded time, not a direct query of every historical cloud release. The tool does not infer cloud versus side-loaded origin from a version number or an undocumented availability label. It preserves the processor's `AvailabilityState` verbatim. Review development or side-loaded drivers before including them; do not replace a deliberately installed development version merely because the catalogue offers another version.

## Apply the reviewed selection

Apply all confirmed updates that do not require a restart:

```powershell
CrestronHomeDevTools.Console.exe update-drivers --profile development --plan updates.json --all true --journal update-run-01
```

Alternatively, select exact catalogue IDs from the report:

```powershell
CrestronHomeDevTools.Console.exe update-drivers --profile development --plan updates.json --drivers "CATALOGUE_ID_1,CATALOGUE_ID_2" --journal update-run-02
```

The selection is at driver level: Home's update operation applies to **all eligible instances of that driver**, which are enumerated in the report. It cannot update an arbitrary subset of those instances. The tool takes the existing shared processor reservation before applying any change, so an active test or submission reservation prevents an update batch. It never removes someone else's reservation.

To include restart-required updates, explicitly name the selected processor in both arguments:

```powershell
CrestronHomeDevTools.Console.exe update-drivers --profile development --processor DEVELOPMENT --plan updates.json --all true --confirm-reboot DEVELOPMENT --journal update-run-03 --timeout 600
```

The name or address in `--confirm-reboot` must exactly match the selected processor. This authorizes the processor restarts needed by the selected updates, not a restart of the Windows computer. Without it, `--all true` excludes `RebootRequired`; explicitly selecting such an entry is rejected. Each restart-required update is completed and verified before the next, so more than one restart may occur. Updates that require reconfiguration rather than a confirmed reboot-only completion stop for inspection.

To roll back a driver, select its older catalogue ID explicitly with `--drivers` and add `--allow-downgrade`. The flag cannot be combined with `--all true`. The single-plan `update` command also requires the flag for an older target and affects the entire reviewed scope. Review [configuration recovery](UserGuide.md#return-one-instance-to-a-previous-version) first. Reboot permission remains separate.

The Windows console saves a per-device encrypted backup before each downgrade. To restore, review a fresh plan for the exact return upgrade and add `--restore-backup` to `update` or `update-drivers --drivers`. Omit it for an ordinary upgrade. Each selected driver needs a matching backup for every affected instance. A batch stops at the first mismatch and does not undo earlier updates.

The tool binds the report to the processor address, ports and verified HTTPS certificate. It rechecks the entire selection before the first update and rechecks each driver immediately before its operation. It verifies the resulting version, loaded state, instance identity and room before moving on. A changed version, scope, catalogue identity or device identity stops the batch. It does not silently add newly eligible devices, select a newer release or downgrade a driver without explicit permission.

Saved profiles and `--settings` plus `--credentials` work as with other DevTools commands. Passwords are never command-line arguments. With named encrypted credentials, settings contain only the target and ports; login and trust stay in the existing protected store. Reports contain only selected metadata, not raw configuration properties.

## Results and recovery

Every batch requires a new journal directory. The journal records the review and selection, an intent before each operation, its returned operation ID and verified completion. `result.json` distinguishes completed, failed and unconfirmed work; untouched later entries are still visible in the original intent. Standard output contains the batch result. Exit 0 means completion (or no eligible selection); 1 means a known stop/failure; 2 is invalid usage; 3 indicates an unconfirmed operation or reservation cleanup.

On a failure or uncertain result, no later update is submitted. A lost reply, timeout or interrupted restart is never automatically retried. The shared reservation remains held if a submitted operation cannot be confirmed finished; inspect the private lease receipt and processor first. A completed update is not rolled back automatically. Retain the journal, reconcile any uncertain operation, then generate a fresh report before applying remaining updates. Reusing a journal is refused.

## Library use

`DriverUpdateManager.InspectAsync` produces the same report. `SelectUpdates` validates an explicit selection and restart policy. `ApplyAsync` rechecks and applies that selection with a durable journal. The calling application must hold a `ProcessorOperationLease` for the entire apply/reconnect sequence and release it only when `SafeToReleaseReservation` is true. For restart-required updates, supply an explicitly authorized `DriverRebootHandler` that reconnects and verifies the same reservation. The console and desktop app implement this orchestration. An optional `IProgress<DriverUpdateProgress>` argument reports the active driver and stage without exposing raw configuration values. To select an older version pass `allowDowngrade: true` to both `SelectUpdates` and `ApplyAsync` with explicit driver IDs.

Offline regression tests cover eligibility, missing coverage, version alternatives, explicit and refused downgrades, changed plans, overlapping scopes, terminal failure, uncertain responses, restart callbacks, preserved identity and journal reuse. A read-only scan on a development processor verified model-specific discovery beyond the broad catalogue result limit, current-driver reporting with null eligibility, and restart-required update reporting. Cloud catalogue freshness and actual update behavior across different driver families still require live validation.
