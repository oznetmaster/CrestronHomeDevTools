# CrestronHomeDevTools 1.36.0

Add guarded Crestron Home room removal and improve cloud backup list handling.

- Add `room-remove-preview` and `room-remove`, with exact numeric room identity, dependency discovery and revalidation before deletion.
- Allow an explicit native cascade only with `--allow-cascade` and the confirmation from a fresh matching preview. Protected rooms and incomplete discovery remain blocked. Verify unrelated room and device identities after deletion and reconcile uncertain responses without resending the delete.
- Accept repeated, identical cloud configuration backup records while rejecting conflicting metadata for the same configuration ID and filename. Save verification still requires a uniquely identified new or updated backup.

See the [room removal guide](https://github.com/oznetmaster/CrestronHomeDevTools/blob/main/docs/RoomRemoval.md).
