# Crestron network device status

Discover and interrogate native Crestron network devices, including touchscreens and controllers, without changing their configuration. The direct device console is independent of the Crestron Home processor REST API.

## Discovery

```powershell
.\CrestronHomeDevTools.Console.exe device-status discover
```

This lists the names and addresses of devices answering native Crestron discovery. Discovery is anonymous and does not authenticate the reported identity. Devices on other subnets, sleeping units or devices that have discovery disabled may be absent. Select a known device address explicitly when discovery is unavailable.

## Read status over SSH

Crestron devices need their own authorized SSH account and independently verified host key. The device endpoint is not a Crestron Home device ID. For a touchpanel or other native device, create an encrypted entry from an interactive console:

```powershell
.\CrestronHomeDevTools.Console.exe credentials configure --name office-panel --kind CrestronDevice
```

Enter the device host, username, password, SSH port and verified SSH SHA-256 fingerprint. The `CrestronDevice` purpose binds the login and key to this host and port. The credential bindings contain only the saved entry's name:

```json
{
  "storeDirectory": "C:\\Users\\Developer\\AppData\\Local\\CrestronHomeDevTools\\PrivateStore",
  "crestronDevice": "office-panel"
}
```

```powershell
.\CrestronHomeDevTools.Console.exe device-status --address 192.0.2.10 --credentials C:/Private/panel-bindings.json
```

For a Home processor with an existing `processor` binding, select `--auth processor`. Its SSH port is 22. An explicitly supplied `--ssh-port` must match the saved device port. `--timeout` sets the maximum time for each authentication or response (1–120 seconds, default 10).

## Read an installed Home device's feedback

Home device health and the direct device console provide different observations. To query an installed Home entity by its numeric device ID, use the existing processor binding:

```powershell
.\CrestronHomeDevTools.Console.exe device-status home --processor 192.0.2.20 --device 52014 --credentials C:/Private/lab-bindings.json
```

The Home query returns identity, online and ready feedback, configuration and driver loading state, the reported power state, and the `panelStatus` value if the entity advertises it. Touchpanel Direct uses `panelStatus` as a platform-driver property carrying its CIP and room state diagnostics. This is retrieved from the corresponding installed Home entity; a direct physical panel may reject the console command of the same name. `panelStatusAdvertised` distinguishes an absent property from one with no current value. Other configuration properties and credentials are omitted. Select the Home device ID using the existing `devices` command. The optional `--https-port`, `--websocket-port` and `--timeout` select the authenticated Home connection settings.

## Older devices with CTP

Some older Crestron devices already accept the unencrypted Crestron Terminal Protocol (CTP) on TCP 41795. For such a selected device, explicitly choose this transport:

```powershell
.\CrestronHomeDevTools.Console.exe device-status --address 192.0.2.11 --transport ctp
```

CTP sends no login or password. A device requesting authentication stops the query. It is never selected automatically after an SSH failure. Use it only on a trusted local network for a known device already offering anonymous CTP access. `--ctp-port` can select a known alternate port. The report includes the selected transport and port.

The status reader uses these fixed read-only console queries:

| Query | Information |
| --- | --- |
| `ver` | Model and installed firmware |
| `ver -v` | Additional firmware/hardware details where available |
| `hostname` | Host name |
| `estatus` | Ethernet status and reported MAC addresses |
| `uptime` | Device system uptime where supported |
| `iptable` | Current control-system connection table, where supported |
| `panelStatus` | Touchpanel state |

Recognized touchpanel model names automatically include `panelStatus` immediately after `ver`. Use `--panel true` when a device supports that query but its model is unfamiliar. Firmware and device families vary in supported commands and their response text. The JSON report records each query, whether it completed or was unsupported, rejected, empty, failed, timed out or was not attempted, and its returned response when complete. It extracts recognizable identity fields, MAC addresses and a labeled panel status without guessing absent values. The console's touch-settable ID (TSID) is reported separately from an explicitly labeled serial number. Processor firmware and the Home program version have separate fields. Unsupported or rejected queries can coexist with successful sections. For example, a TSW-760 running 3.002.1061 returned `ERROR: Bad or Incomplete Command` for `panelStatus` and successfully answered all six other queries through CTP. A timeout or disconnected session stops further queries. The IP table query uses no arguments, so it reads the current table without editing it.

The library entry points are `CrestronDeviceStatus.DiscoverAsync`, `CrestronDeviceStatus.ReadAsync`, `CrestronDeviceStatus.ReadCtpAsync` and `HomeDeviceStatus.ReadAsync`. No arbitrary console command, setting change, firmware update or reboot is exposed through these commands. Direct network reachability and the selected device's existing console transport are required for direct queries.

See Crestron's [Toolbox Device Information](https://help.crestron.com/toolbox/Content/System_Info/Functions/Device_Information.htm), [General Diagnostics](https://help.crestron.com/toolbox/Content/System_Info/Functions/General_Diagnostics.htm) and [IP table reference](https://docs.crestron.com/en-us/8559/Content/Topics/Reference/Program-Management.htm) for the corresponding diagnostic categories.
