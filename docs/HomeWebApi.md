# Crestron Home Web API

DevTools 1.34.0 includes a typed client for the documented Home Web API and a separate `home-api` command family for ordinary room/media control. The existing Configure Pro V2 configuration client continues to validate its own session and relative API paths.

## Authentication

A Home Web API session uses `GET /cws/api/login` with a Web Authorization Token and the resulting authentication key. Build the connection with the selected processor hostname, HTTPS port and independently verified certificate SHA-256 fingerprint. Do not send tokens as command-line options or log authentication headers.

There are two supported ways to obtain the authorization token.

- **Processor session (default CLI mode).** Authenticate the existing V2 connection with the saved Processor credential. Open a new Home Web API session using its WebApiToken and the same trusted HTTPS endpoint. The existing V2 connection remains open until the Home Web API client is disposed.
- **Dedicated Web API token.** Generate a token for this processor using Crestron Home's Web Authorization Token feature. Save it separately with the `HomeApi` credential purpose.

See [Crestron authentication](https://sdkcon78221.crestron.com/sdk/Crestron-Home-API/Content/Topics/Quick-Start/Authentication.htm) and [Login API](https://sdkcon78221.crestron.com/sdk/Crestron-Home-API/Content/Topics/API-Reference/Login-API.htm) for the documented token and session flow.

### Windows console

The credential bindings file names existing encrypted entries. For example:

```json
{
  "storeDirectory": "C:\\Users\\Developer\\AppData\\Local\\CrestronHomeDevTools\\PrivateStore",
  "processor": "lab",
  "homeApi": "lab-web-token"
}
```

Use the processor entry for the default authentication mode. To create the optional dedicated token entry, use `credentials configure --name lab-web-token --kind HomeApi`. The prompt conceals the token and asks for the HTTPS port and independently verified pin. For a protected JSON import, use purpose `HomeApi`, username `token`, and put the authorization token in the encrypted password field. See [private inputs](PrivateInputs.md).

Use only one authentication mode for each command.

```powershell
.\CrestronHomeDevTools.Console.exe home-api rooms --processor 192.0.2.10 --credentials C:/Private/lab-bindings.json
.\CrestronHomeDevTools.Console.exe home-api media-rooms --processor 192.0.2.10 --credentials C:/Private/lab-bindings.json
.\CrestronHomeDevTools.Console.exe home-api media-room --id 101 --processor 192.0.2.10 --credentials C:/Private/lab-bindings.json --auth web-token
```

Choose the public media-room ID and source ID from the returned inventory. The public media-room ID can differ from the ordinary room ID and the internal V2 media-zone device ID.

```powershell
.\CrestronHomeDevTools.Console.exe home-api select-source --id 101 --source 201 --processor 192.0.2.10 --credentials C:/Private/lab-bindings.json
.\CrestronHomeDevTools.Console.exe home-api power --id 101 --state off --processor 192.0.2.10 --credentials C:/Private/lab-bindings.json
.\CrestronHomeDevTools.Console.exe home-api volume --id 101 --level 25 --processor 192.0.2.10 --credentials C:/Private/lab-bindings.json
.\CrestronHomeDevTools.Console.exe home-api mute --id 101 --processor 192.0.2.10 --credentials C:/Private/lab-bindings.json
.\CrestronHomeDevTools.Console.exe home-api unmute --id 101 --processor 192.0.2.10 --credentials C:/Private/lab-bindings.json
```

Optional `--https-port`, `--websocket-port` (processor mode only), and `--timeout` select connection settings.

The command result reports acceptance. Read media state afterward to verify the observed result. Use the advertised capability fields before invoking optional media controls. `CurrentVolumeLevel` retains the firmware's reported integer scale. The absolute volume command accepts 0–100 percent. Legacy provider fields and newer source fields remain distinct.

As part of a coordinated driver test, hold the existing [processor reservation](ProcessorCoordination.md) for the test's entire control and restoration sequence. Individual Home Web API commands perform ordinary media control and can be used by a caller that already holds the reservation.

See [Media Rooms API](https://sdkcon78221.crestron.com/sdk/Crestron-Home-API/Content/Topics/API-Reference/MediaRooms-API.htm).

## Library

```csharp
var options = new ProcessorConnectionOptions {
    Host = labHost, CertificateSha256 = verifiedPin
};
await using var processor = await ProcessorConnection.ConnectAsync(options, processorCredential, cancellationToken);
await using var home = await processor.OpenHomeApiAsync(cancellationToken);
var media = await home.GetMediaRoomsAsync(cancellationToken);
```

For a separately held token, use `HomeApiClient.ConnectAsync(new HomeApiConnectionOptions { Host = labHost, CertificateSha256 = verifiedPin }, authorizationToken, cancellationToken)`. It does not need a V2 session.

A session refreshes after a locally observed idle interval or a 401/511 on a read. A read is retried once after authentication. Control requests are submitted once and are never automatically replayed after an authorization failure, timeout or transport failure. Read the actual room state before deciding whether to repeat a control. Disposing the Home client attempts a bounded logout without renewing an expired session.

The Web API and V2 connection use their own request paths and response envelopes. Their login credentials and session keys remain private and are never included in command results.

## Verification

Processor-session authentication was verified on Home 4.013.0179 Early Access and 4.012.0194 Official. The V2 session remained usable after Home Web API logout. On the Official lab processor, source selection and Room Off reached their expected Home media state, and the original off state and room configuration were restored. Dedicated-token authentication, session expiry, optional volume and mute commands, and legacy capability payloads are exercised by offline tests.
