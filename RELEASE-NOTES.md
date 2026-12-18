# CrestronHomeDevTools 1.32.0

Adds explicit driver rollback using the original package and the existing Home device.

- Use `activate --allow-downgrade` for a single instance, `update --allow-downgrade` for a reviewed plan, or `update-drivers --drivers ID --allow-downgrade` for explicitly selected catalogue entries. Bulk `--all` remains upgrade-only.
- The .NET library adds `allowDowngrade` overloads. Existing signatures remain available. Lower targets now require explicit permission even when submitting a reviewed plan directly.
- The tool checks versions, swap eligibility, affected devices and restart requirements. Declining a downgrade before activation submission releases the processor lease.

**Back up settings and programming before rollback.** In a live downgrade and return upgrade, the original device and ten sequences survived both swaps. Home retained only the two settings shared by both versions. Reapplying the newer settings restored the full configuration. Check saved values and event assignments after each change.

See the [rollback guide](https://github.com/oznetmaster/CrestronHomeDevTools/blob/main/docs/UserGuide.md#return-one-instance-to-a-previous-version). Requires .NET 10. The configuration API remains unofficial and firmware-dependent.
