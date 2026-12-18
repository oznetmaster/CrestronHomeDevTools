# CrestronHomeDevTools 1.33.0

The Windows console now saves an encrypted per-device backup before a driver downgrade. Use `--restore-backup` on the direct return upgrade to restore readable settings and missing event sequences.

- Use `--allow-downgrade` when moving to an older version. Use the same Windows account, computer and pinned processor for both swaps.
- Restoration is optional for `activate`, `update --plan` and `update-drivers --drivers`. A normal upgrade archives the pending backup without applying it. Bulk `--all` cannot request restoration.
- The console checks device identity, room, versions and intervening edits. It preserves matching sequences and pastes missing ones only into empty events. It verifies the result by reading it back.

**Keep masked credentials separately.** Home hides these values. Recovery supports a single configuration step with writable string values and the device's own single-trigger flat command sequences. On the test processor, recovery restored ten missing settings and verified all ten existing sequences without duplicating steps.

See the [rollback guide](https://github.com/oznetmaster/CrestronHomeDevTools/blob/main/docs/UserGuide.md#return-one-instance-to-a-previous-version). Requires .NET 10. The configuration API remains unofficial and firmware-dependent.
