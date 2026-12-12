# CrestronHomeDevTools 1.31.0

Adds room creation and native Crestron Ethernet commissioning to the .NET library and Windows console.

- `room-create` creates a named room or returns the existing room. It verifies the returned location ID against Home's room inventory.
- `ethernet-discover` looks up a device at a specific IPv4 address through Home's built-in Ethernet gateway. If it needs a temporary search address, it removes that address on exit.
- `ethernet-commission` checks the discovered model and assigns the device to an existing room. It reads back the installed device and stops if Crestron requires a transfer or a change to sharing with another controller.

The request formats were checked against Configure Pro 4.12 and 4.13 Early Access. Automated tests cover request payloads, identity readback, duplicate room names, lost responses, search-address cleanup and refusal to take over a device. The CEN-IO-COM-102 on a live processor was outside this validation scope.

See the [provisioning guide](https://github.com/oznetmaster/CrestronHomeDevTools/blob/main/docs/NativeProvisioning.md) for command examples and library APIs. Requires .NET 10. The configuration API remains unofficial and firmware-dependent.
