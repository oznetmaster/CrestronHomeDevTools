# CrestronHomeDevTools 1.37.0

Add current-user macOS Keychain support for named credentials in DevTools, including processor and Crestron device access.

- Use native macOS Security framework generic password items to store complete credential records, including their endpoint bindings and trusted certificate and SSH fingerprints. An owner-only store descriptor isolates each named store. Secret values remain in the current user's Keychain.
- Support `credentials configure`, `import`, `verify`, `list` and `remove` on macOS. The existing named-binding resolver validates the stored credential purpose and endpoint and remains compatible with Windows DPAPI stores.
- Provide the public `MacKeychainCredentialStore` API for creating and opening stores and managing named credentials. A session without Keychain access reports the macOS authorization failure, with instructions for completing authorization in the owning user's interactive session.
- Existing encrypted submission snapshots, Windows service-reader stores, remote provisioning and signature storage continue to use the Windows implementation.

Validation on two Apple Silicon Macs running macOS 27.3.1 passed all seven selected native Keychain regressions, including separate CLI-process imports and endpoint/purpose binding. Interactive synthetic Processor and CrestronDevice credentials were configured, verified, listed and removed, with the isolated stores confirmed empty. The Windows CI suite passed on the same feature source. The validation used synthetic credentials and did not connect to processors or panels.

See the [private credential setup guide](https://github.com/oznetmaster/CrestronHomeDevTools/blob/main/docs/PrivateInputs.md) for macOS store initialization, binding files and interactive authorization requirements.
