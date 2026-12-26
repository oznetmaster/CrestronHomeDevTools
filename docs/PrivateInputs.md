# Reusable private inputs

The `credentials` commands and `DevToolsPrivateStore` API collect private inputs once and let supported commands refer to them by name. These additions require DevTools 1.17.0 or later.

The store can hold processor, Windows SSH, SMTP and uploader logins, GitHub credentials, Home Web API tokens, direct Crestron device SSH logins, and a signature image. Creating or populating a store never connects to a processor, sends email, uploads a file or signs a document. Existing processor `configure` profiles and protected standard-input integrations continue to work.

Protected JSON sent on standard input uses UTF-8. DevTools 1.17.4 accepts it with or without the leading byte-order marker emitted by Windows PowerShell 5.1 process input. This applies to credential import, runner setup, endurance observation/notification and submission delivery. Older consoles can reject that input as invalid credentials before making a connection; the named-credential option remains available. Keep existing endurance collectors on their pinned release while updating a separate observation console.

## Create your personal store

Run these commands in a Windows terminal. The configure command prompts for the password without echoing it. Supply a hostname, not a URL, for an endpoint. SMTP entries also record the port and approved sender address; Windows SSH entries record the verified SSH fingerprint.

```powershell
.\CrestronHomeDevTools.Console.exe credentials create
.\CrestronHomeDevTools.Console.exe credentials configure --name mail --kind Smtp
.\CrestronHomeDevTools.Console.exe credentials configure --name monitor --kind Windows
.\CrestronHomeDevTools.Console.exe credentials configure --name uploader --kind Uploader
.\CrestronHomeDevTools.Console.exe credentials list
```

The default directory is `%LOCALAPPDATA%\CrestronHomeDevTools\PrivateStore`. Use `--store ABSOLUTE_DIRECTORY` to select another store. Entries are encrypted using Windows DPAPI for the current user, with restricted NTFS access. Passwords must not appear in command arguments, source files or build logs. Replacing an entry requires `--replace true`.

Save the following *references*, using the actual absolute store path, in a private bindings file. Omit entries the consumer does not need.

```json
{
  "storeDirectory": "C:\\Users\\Developer\\AppData\\Local\\CrestronHomeDevTools\\PrivateStore",
  "smtp": "mail",
  "windows": "monitor",
  "uploader": "uploader"
}
```

The bindings contain entry names, not passwords. Keep them private because their paths can identify your account and environment.

### Personal credential stores on macOS

The same named credential commands work from the macOS .NET 10 console. Run them under the logged-in user whose Keychain will own the entries.

```bash
dotnet CrestronHomeDevTools.Console.dll credentials create
dotnet CrestronHomeDevTools.Console.dll credentials configure --name home --kind Processor
dotnet CrestronHomeDevTools.Console.dll credentials configure --name office-panel --kind CrestronDevice
dotnet CrestronHomeDevTools.Console.dll credentials verify --name home
dotnet CrestronHomeDevTools.Console.dll credentials list
```

The default directory is `~/Library/Application Support/CrestronHomeDevTools/PrivateStore`. It contains an owner-only `store.json` with a random store identifier. The full credential records, including endpoint and verified pins, are generic password items in the current user's default Keychain. Each store identifier isolates its named entries. The native Security framework receives credentials in process memory, and no credential is placed in a command argument or stored in the directory. Use `credentials remove --name NAME` to remove an individual Keychain item before removing an unused store directory. Moving the metadata by itself does not transfer credentials to a different account or Mac.

Use the same bindings format and an absolute macOS path, for example:

```json
{
  "storeDirectory": "/Users/developer/Library/Application Support/CrestronHomeDevTools/PrivateStore",
  "processor": "home",
  "crestronDevice": "office-panel"
}
```

`credentials configure` prompts for the verified HTTPS certificate and SSH keys where applicable. `credentials import` accepts protected input on stdin. `credentials list` returns entry names only, `credentials verify` checks readability without a network connection, and replacement requires `--replace true`. The Keychain must be accessible to the current user; macOS may prompt for Keychain access on first use or after changing the application's identity. Service-reader stores, remote provisioning, signature images, and encrypted submission profiles remain Windows operations. This store does not use an iCloud-synchronized or System Keychain item, and no fallback to plaintext or another account is provided. Linux does not currently support named encrypted credentials.

An SSH-only or otherwise noninteractive session can receive `OSStatus -25308` when it attempts to store or read an entry. In that case, use an interactive terminal for the user who owns the Keychain and follow macOS's normal authorization prompts. The application does not unlock the Keychain or change its access settings automatically.

The public `MacKeychainCredentialStore` API provides create, open, save, load, list, verify and remove operations. The existing `DevToolsCredentialBindings.Resolve` API selects the platform's named store and continues to validate purpose, host, port and sender. The same certificate and SSH trust checks apply at the connection boundary. For actual Mac validation, run `dotnet test CrestronHomeDevTools.Tests/CrestronHomeDevTools.Tests.csproj -c Release --filter 'FullyQualifiedName~NamedCredentialStoreTests|FullyQualifiedName~CredentialImportCommandTests'` from the source checkout in the logged-in user's session with an accessible Keychain. These tests use synthetic credentials, including real separate console processes, and remove their isolated entries.

### Dedicated Home Web API token

DevTools 1.34.0 supports the separate `HomeApi` purpose. Use `credentials configure --name home-web --kind HomeApi` and enter the token privately, with the selected HTTPS port and certificate SHA-256 pin. Add the entry's name as `homeApi` in the bindings JSON. The default Home Web API processor mode uses the existing `processor` binding. See [Home Web API](HomeWebApi.md).

### Direct Crestron device SSH login

Use `credentials configure --name office-panel --kind CrestronDevice` for a touchpanel or other native network device. Enter the device address, SSH port, login and verified SSH host key fingerprint. Add the saved name as `crestronDevice` in the bindings JSON. The `device-status` command verifies the exact host, port and key before authentication. Existing processor entries can be used with explicit `--auth processor` for the matching processor. See [Device status](DeviceStatus.md).

## Use saved entries

`endurance-watch`, `endurance-observe` and `endurance-notify` accept `--credentials ABSOLUTE_BINDINGS_JSON`. Observation uses the Windows entry only for a remote monitor. Notifications bind the SMTP entry to the configured server, port and sender. Remote observation also requires the saved SSH fingerprint to match the observer configuration. Missing or mismatched entries stop unattended execution instead of prompting.

Both `submission-deliver` and `submission-review-request-deliver` accept the option at the end of their existing exact argument sequence:

```powershell
.\CrestronHomeDevTools.Console.exe submission-deliver --settings C:\Private\dispatch.json --settings-sha256 REVIEWED_SHA256 --execute-approved --credentials C:\Private\bindings.json
```

Do this only after the existing delivery review and authorization steps. The named SMTP entry must match the reviewed settings and sender; the uploader entry must be for `uploader.crestron.com`. Credential possession does not replace the independently verified approval. The delivery journal, upload-before-email order and refusal to automatically resend uncertain deliveries still apply.

Omit `--credentials` to retain protected standard-input handoff from another secret manager. The CLI never prints credential values. Application code that receives a `DevToolsStoredCredential` must likewise avoid logging or serializing it into public output.

## Provision a selected service account on this computer

Create a separate store for each service purpose. For example, LocalService has SID `S-1-5-19`:

```powershell
.\CrestronHomeDevTools.Console.exe credentials create --store C:\ProgramData\ExampleMonitor\PrivateStore --service-reader S-1-5-19
.\CrestronHomeDevTools.Console.exe credentials provision --name mail --target-store C:\ProgramData\ExampleMonitor\PrivateStore
.\CrestronHomeDevTools.Console.exe credentials provision --name monitor --target-store C:\ProgramData\ExampleMonitor\PrivateStore
```

Run under an account permitted to create the destination. This is an explicit grant to the chosen service account. The destination uses machine-scoped DPAPI with restricted NTFS permissions: confidentiality from other local accounts depends on those permissions. The creating user, Administrators and SYSTEM retain full access; the selected service receives read access. Do not broaden the folder permissions. Verify a synthetic entry can be read under the actual service identity before provisioning real credentials.

Only named entries are copied. The provision command neither registers a task nor changes a running collector. Point that service's bindings at its service store. Replacing your personal entry does not silently replace its provisioned service copy; provision the update deliberately.

Use `credentials verify --name mail --store C:\ProgramData\ExampleMonitor\PrivateStore` under the intended task or service identity to check decryption. This command returns no credential values, changes no entries and contacts no endpoint. Running it in your own terminal verifies your account only. Exit 0 confirms the selected entry can be decrypted; exit 2 means it was not verified. The C# equivalent is `DevToolsPrivateStore.VerifyReadable(name)`. Successful decryption does not establish that an endpoint will accept the saved login.

A synthetic Windows scheduled-task rehearsal under LocalService verified decryption of its assigned store, refusal of writes, and refusal of access to a separate user-only store. Its temporary task and files were removed automatically. Other accounts and destination computers still require their own access check.

This command is **local** provisioning. Copying a personal DPAPI store to another computer or Windows account does not transfer access. For another computer, use the selected-entry SSH transfer below.

## Transfer one entry to another Windows computer

Install the trusted complete DevTools console on the destination and run `credentials create` there under the Windows account that will own the entry. For a service, create a restricted service store as described above, using an account permitted to create it. Do not send a credential to an untrusted console executable or share the complete store. Remote provisioning neither installs tooling nor creates the destination store automatically.

On the source computer, save a Windows SSH login for that destination with `credentials configure --name worker-login --kind Windows`. Independently verify its SSH fingerprint. Prepare a private destination file containing references and the verified destination details, not passwords:

```json
{
  "Host": "worker.example.test",
  "Port": 22,
  "SshFingerprint": "VERIFIED_SSH_SHA256_FINGERPRINT",
  "ConsolePath": "C:\\Tools\\DevTools\\CrestronHomeDevTools.Console.exe",
  "StoreDirectory": "C:\\Users\\Developer\\AppData\\Local\\CrestronHomeDevTools\\PrivateStore",
  "EntryName": "mail",
  "Replace": false
}
```

```powershell
.\CrestronHomeDevTools.Console.exe credentials provision-remote --name mail --windows-entry worker-login --destination C:\Private\worker-destination.json
```

The source selects exactly `mail`. It verifies the saved Windows login's host, port and SSH fingerprint against this destination, then pins the actual SSH connection to that fingerprint. Entry bytes travel only in the encrypted SSH channel to the receiver's standard input. The receiver applies its own store encryption; no plaintext transfer file, shared DPAPI key, password argument or password log is produced. A private signature can be transferred the same way by explicitly selecting its name, without authorizing signing.

The public C# API is `DevToolsPrivateStore.ProvisionRemoteAsync(name, destination, windowsCredential, cancellationToken)`. Its receiver is `ReceiveAsync`, exposed for protected-stream integrations. `credentials receive` is the destination command used by the transfer; developers do not need to invoke it by hand. The transfer is bounded and never automatically retried. If the response is lost, import may already have succeeded: inspect the destination before deciding whether to set `Replace` to true. A saved credential still grants no approval to send mail, sign a form or operate a processor.

Validation includes a real two-computer Windows SSH rehearsal with a synthetic credential, destination decryption and automatic removal of the temporary rehearsal folder. This validates user-store transfer, not every service identity or network configuration; verify the intended service account separately before provisioning production credentials.

## Signature and processor entries

```powershell
.\CrestronHomeDevTools.Console.exe credentials signature --name signature --file C:\Private\Signature.jpg
.\CrestronHomeDevTools.Console.exe credentials configure --name processor --kind Processor
```

Processor commands accept `--credentials C:\Private\bindings.json` with a `Processor` entry name in the bindings. Select the target with `--processor IP-or-system-name`; after discovery, its address must match the saved entry. For example:

```powershell
.\CrestronHomeDevTools.Console.exe devices --processor 192.0.2.10 --credentials C:\Private\bindings.json
```

Named-credential execution skips the default profile and ignores connection environment variables. Do not combine it with `--profile` or interactive `configure`. Optional `--settings` can supply only the target and connection ports, without login or trust fields. The saved HTTPS port (443 when omitted) must match, and a saved verified certificate is required. Mutations still require the verified SSH fingerprint and processor lease. Missing entries fail without prompting. Existing profiles remain supported when `--credentials` is omitted; no automatic migration occurs.

### A saved certificate suddenly fails

Check from the computer that will actually execute the workflow. Configuration
login uses secure WebSocket port 49000 by default, followed by HTTPS requests
(443 by default, or the port reported by the authenticated processor). Both
connections must satisfy the saved certificate pin. A successful login does not
establish that the subsequent HTTPS connection has the same certificate.

Local HTTPS-inspection software can substitute a certificate on one connection
while leaving the other unchanged. In worker setup testing, the operator's PC
received a replacement HTTPS certificate while the dedicated worker received the
original, previously pinned processor certificate on both ports. No processor
trust change was necessary. This is one observed cause, not a diagnosis of every
TLS failure.

Do not replace the saved pin with a newly observed certificate or disable
validation just to continue. Compare public certificate fingerprints without
sending credentials, corroborate the processor's identity through an already
trusted path, and inspect the selected worker's network/security configuration.
Keep diagnostics free of passwords and authentication tokens. Verify both
credential decryption and processor connectivity under the actual worker account;
success under the interactive owner account proves only that account works.

For signing, put the saved entry name in the bindings' `Signature` property. In `submission sign-self-test-form`, replace `--signature-image PRIVATE_FILE` with a final `--credentials C:\Private\bindings.json` pair. Keep all the other arguments, including the exact authorization file and its independently approved SHA-256. The verified bundled tool receives the image through an anonymous pipe; no decrypted temporary image is created. It still checks the image hash, exact form, declared qualifications, signer, date and expiry against that authorization. An unreadable store or missing entry stops signing without prompting. Do not combine the two image sources.

Signature entries also remain available through `LoadSignature` for C# callers; clear returned bytes after use. A signature must only be applied after approval of the exact declaration being signed; saving or provisioning it is not standing signing authorization.

The complete `submission prepare-signed-review` stage accepts the same final `--credentials PRIVATE_BINDINGS` pair. Omit `signatureImage` from its settings when using the store. All review and authorization pins remain required, and the stage still revalidates evidence before signing. It rejects simultaneous stored-image and file-image sources.

## Optional GitHub API access

Version 1.21.0 adds a `GitHub` credential purpose and optional `GitHub` name in a bindings file. Public-repository inspection still works without a token within GitHub's unauthenticated limits.

Use `credentials configure --name release-api --kind GitHub --store C:\Private\Store` to collect the token privately. Enter `api.github.com` as the host, the account name as username, and the token at the password prompt; port 443 is assigned. The account label is not sent as HTTP authentication. Existing protected-stdin import and explicit service provisioning also support this purpose. Saving an entry grants no release, signature or delivery authority.

```json
{
  "storeDirectory": "C:/Private/Store",
  "gitHub": "release-api"
}
```

Use that file with `submission-release-intake --settings PRIVATE_JSON --credentials C:/Private/github-bindings.json`. For unattended discovery, add `credentialBindings` with the same absolute path to the top-level release-profiles document, alongside `schemaVersion` and `profiles`. These files contain references only, never the token. The configured entry must match purpose `GitHub` and endpoint `api.github.com:443`; failures stop intake without prompting or falling back. Provision and verify it under the actual evidence-worker account. No environment variable is required. The setup form exposes this optional bindings-file path on the run profile and the GitHub purpose on the Credentials tab (set host `api.github.com` and port `443`). Profile preparation carries the selected worker reference forward; it does not substitute the developer store, decrypt the token, or grant the worker access.

This authenticates GitHub API release inspection and asset download only. It does not configure Git credentials for source checkout, extend repository permissions, or establish private-repository support for the whole workflow. C# callers may use `DevToolsGitHubAuthentication.ApplyStoredCredential` with a dedicated API client they own; do not reuse that client for other services or log its headers.

## Inventory and workstation setup

The public `DevToolsResourceInventory` API represents any number of processors and Windows computers with permitted roles, named credential references and capability evidence. A planned resource cannot be selected. Selecting among several matching resources requires a name. Inventory selection does not acquire an execution lease or authorize an operation.

Use [Windows resource assessment](WindowsResources.md) for the new read-only inspection and selection commands. Separate reviewed [OpenSSH setup](WindowsSetup.md) and [GitHub runner setup](WindowsRunnerSetup.md) require 1.17.0; other prerequisite installers remain pending. A logged-in Windows desktop must not be confused with an unlocked, usable desktop. Desktop automation needs verification after remote-control disconnects and Windows restarts; background monitoring and builds do not establish that capability. A physical monitor and the full Visual Studio IDE are not prerequisites in the inventory model. Emulator acceleration and actual workload suitability still require checks on the chosen computer.

## Editable submission setup

The [Windows setup app](submission/SetupApp.md) collects reusable developer and driver profiles, version-specific submission inputs, and references to this encrypted store. Profiles can be edited; frozen snapshots preserve earlier input revisions. This source feature is not yet in a published release.

The same `--credentials` argument can take the absolute encrypted `snapshot-NAME.setup` file created by the app. The existing processor, signing, delivery and endurance commands resolve its named entries on demand with their normal endpoint checks. No plaintext credential export or environment variable is required. The app's prepared operation defaults are private factual inputs; they contain no passwords or signature bytes.
