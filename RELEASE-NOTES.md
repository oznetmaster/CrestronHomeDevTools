# CrestronHomeDevTools 1.36.0

Add guarded Crestron Home room removal, improve cloud backup list handling, and extend processor capability reporting.

- Add `room-remove-preview` and `room-remove`, with exact numeric room identity, dependency discovery and revalidation before deletion.
- Allow an explicit native cascade only with `--allow-cascade` and the confirmation from a fresh matching preview. Protected rooms and incomplete discovery remain blocked. Verify unrelated room and device identities after deletion and reconcile uncertain responses without resending the delete.
- Accept repeated, identical cloud configuration backup records while rejecting conflicting metadata for the same configuration ID and filename. Save verification still requires a uniquely identified new or updated backup.
- Report the known Configure Pro Early Access 4.13.188 secure remote access firmware floor using the reported Home program version. Cloud entitlement, claim status and relay availability require separate authenticated verification.
- Retain advertised device capabilities when the optional processor identity resource returns HTTP 404, 405 or 501. Authentication, permission and other unexpected failures continue to surface.

Live validation on Home 4.012.0194 confirmed occupied-room dependency discovery and guarded removal of a temporary empty room, with all original locations and devices preserved. Offline tests cover explicit cascade confirmation and native deletion response handling. Cloud backup regressions exercise duplicate rows before and after a save, including conflicting and ambiguous records.

See the [room removal guide](https://github.com/oznetmaster/CrestronHomeDevTools/blob/main/docs/RoomRemoval.md).
