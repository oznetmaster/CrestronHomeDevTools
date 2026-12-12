# Room and native Ethernet provisioning

These commands use the local, authenticated Crestron Home configuration connection. The console holds the shared processor lease. Library callers hold the same lease around the operation.

## Create or find a room

```powershell
CrestronHomeDevTools.Console.exe room-create --processor Lab --name "Master Bedroom"
```

Use the returned `Room.Id` for device commissioning. An existing room with the same name is returned with `Created=false`. A room group with that name or ambiguous matches stop the operation. A lost response calls for inspecting `locations` before trying again.

## Discover and commission a native Crestron Ethernet device

```powershell
CrestronHomeDevTools.Console.exe ethernet-discover --processor Lab --address 192.0.2.179
CrestronHomeDevTools.Console.exe ethernet-commission --processor Lab --address 192.0.2.179 --model CEN-IO-COM-102 --room 13 --name "Serial Expander"
```

The commands look for the exact IPv4 address in the built-in Ethernet gateway's discovered devices. If needed, they add a single temporary search address and remove it on exit. They leave pre-existing addresses and ranges in place. A gateway that cannot expose its search entries or uniquely identify the device stops the operation.

Commissioning requires the expected model and an existing room. The result confirms the Home device ID, name, gateway identity, model, and room. A matching device already in the room is reused. If the gateway asks to transfer ownership or change sharing on a device, the command returns Crestron's status and exits unsuccessfully. It sends no transfer command. A device already connected to a SIMPL controller can only be added automatically if Crestron accepts ordinary commissioning while retaining that connection.

If the device requires its own login, add `--device-user USER` to the interactive console command and enter the password at the prompt. For a non-interactive library caller, pass a `NetworkCredential` from your credential store. The command does not configure the processor's Common Device Password.

## Library API

- `ConfigurationClient.CreateRoomAsync(name, timeout, cancellationToken)`
- `ConfigurationClient.DiscoverNativeEthernetDeviceAsync(address, timeout, cancellationToken)`
- `ConfigurationClient.CommissionNativeEthernetDeviceAsync(address, expectedModel, name, locationId, timeout, deviceCredential, cancellationToken)`

The room and Ethernet requests follow the Configure Pro 4.12 and 4.13 Early Access client contracts. Regression tests exercise those requests and the verification and cleanup paths against a simulated processor API.
