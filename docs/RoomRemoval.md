# Room removal

Preview the room using its exact configured name and numeric ID. The preview queries locations, device inventory, scene definitions and targets, groups, quick actions, the media graph, and programming across all locations including the system-wide programming scope. It reports the dependencies found even when the room contains devices. A possible reference in opaque programming data is treated conservatively as a dependency.

```text
locations --processor LAB
room-remove-preview --processor LAB --room 101 --name "Bench"
```

If `CanRemove` is true, request the ordinary empty-room operation.

```text
room-remove --processor LAB --room 101 --name "Bench"
```

For a populated or referenced room, inspect the dependency list. The native Home deletion can remove or change related devices, scene targets, programming, routing and memberships. If the preview returns `CanCascade` and a `CascadeConfirmation` value, explicitly authorize that exact discovered scope using both options below. Take a processor configuration backup before proceeding with a deliberate cascade.

```text
room-remove --processor LAB --room 101 --name "Bench" --allow-cascade --confirm-cascade EXAMPLE_PREVIEW_HASH
```

The confirmation binds the selected processor endpoint, room identity, inventory and discovered references. It becomes invalid if those inputs change. An ordinary removal rejects dependencies. Either operation rejects protected locations, stale identities and incomplete discovery. A room containing child locations cannot be cascaded because this operation is scoped to one room.

The CLI acquires the shared processor lease before repeating the preview and submitting one `DELETE v2/locations/{id}`. It verifies the target is absent, unrelated room/device identities and assignments are preserved, and remaining devices do not point at the deleted room. A cascade can change the explicitly identified dependent device assignments and location memberships. An uncertain response is reconciled using readback and is never automatically retried. The shared lease coordinates DevTools workflows. Independent Configure Pro changes can still race the operation. An uncertain outcome retains the CLI lease for inspection.

Library callers use `ConfigurationClient.PreviewRoomRemovalAsync` and `RemoveRoomAsync` with the shared processor operation lease held for removal. The cascade overload takes the exact preview confirmation. The production Configure Pro implementation uses the location DELETE endpoint and warns about cascading device, scene and programming removal. Offline fixtures cover both removal modes and reject conflicting or incomplete discovery. On Crestron Home 4.012.0194, an occupied-room preview reported its device, scene and media-routing dependencies. A newly created empty test room was removed through the guarded operation, with the original locations and devices verified afterwards. Native deletion of an occupied room has been exercised through offline fixtures.
