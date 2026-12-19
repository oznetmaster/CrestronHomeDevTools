# CrestronHomeDevTools 1.33.1

Driver packaging and update verification fixes.

- Every new submission driver package must contain a single root `THIRD-PARTY-NOTICES.txt` with the driver's copyright and license terms. The submission stage and package preflight require the reviewed notices. The inventory binds dependency notices to the actual merge inputs, including driver-only packages with no merged dependencies.
- Driver updates that report the processor operation as `Ended` verify the loaded version of every eligible instance before reporting success. Failed and unknown operations remain unsuccessful, and the original processor event remains available in the console output.
- The update manager and instance lifecycle use the same verification rules, preserving the existing rollback and restoration checks.

See the [dependency notices guide](https://github.com/oznetmaster/CrestronHomeDevTools/blob/main/docs/submission/DependencyNotices.md) and [driver update guide](https://github.com/oznetmaster/CrestronHomeDevTools/blob/main/docs/DriverUpdates.md).
