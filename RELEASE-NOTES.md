# CrestronHomeDevTools 1.35.0

Add read-only status reporting for Crestron network devices and installed Home entities.

- Discover native Crestron devices and interrogate firmware, hardware, Ethernet, uptime and the current IP table using pinned SSH or explicitly selected legacy CTP.
- Report successful, unsupported, rejected, failed, empty, timed-out and unattempted queries. Read the direct `panelStatus` command when applicable, without treating an older firmware's command rejection as a device connection failure.
- Use the existing authenticated Home configuration connection to read installed entity online, ready, configuration, driver and power feedback, including Touchpanel Direct's `panelStatus` when advertised.
- Add the `device-status` console command, the `CrestronDeviceStatus` and `HomeDeviceStatus` library clients, and the separate encrypted `CrestronDevice` credential purpose for direct SSH devices.

Validated live with an MC4-R Rev 2 on Home 4.012.0194, a TSW-760 running firmware 3.002.1061 via CTP, and an installed Touchpanel Direct platform whose Home `panelStatus` confirmed the panel was ready and the room was off. The TSW-760 rejected the direct `panelStatus` command and answered the six common diagnostic queries. All were read-only checks.

See the [device status guide](https://github.com/oznetmaster/CrestronHomeDevTools/blob/main/docs/DeviceStatus.md).
