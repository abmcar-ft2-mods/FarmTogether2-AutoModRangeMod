# Changelog

## 1.0.3

- Support Farm Together 2 Steam build `26706497` with verified runtime fingerprints.
- Pass `FarmTile.MoveOrRecycleMode` into `IsVehicleCompatible`. Ordinary work uses `None`; `UpdateFarmTiles` forwards the game's `None`, `Enqueue`, or `Move` value. Recycle remains the separate `isRecycle` flag and is not widened.

## 1.0.2

- Support Farm Together 2 Steam build `24184988` with verified runtime fingerprints.
- Make the whole-binary fingerprint gate a warning-only diagnostic; API-level Harmony features continue loading on future fingerprints.

## 1.0.1

- Support Farm Together 2 Steam build `24069957` with updated runtime binary fingerprints.

## 1.0.0

- Initial standalone version.
- Widen automatic tractor work and both the preview and actual work list while driving a tractor manually.
- Keep on-foot and recycle work unchanged.
- Respect fence, road, building, and water boundaries when adding tiles.
- Apply action-specific filters when the action can be identified. When a current work item is available, reject a tile if the game's per-tile compatibility check returns `false` or throws an exception.
- Roll back appended tiles when widening fails. Resolve every required Harmony target before patching, verify this plugin's owner ID before enabling runtime callbacks, and leave residual callbacks inactive if cleanup cannot be confirmed.
- Before any Harmony cleanup or patching, require the `GameAssembly.dll` and `global-metadata.dat` SHA-256 fingerprints recorded for Steam build `23821227`. Missing, unreadable, or different files leave runtime callbacks inactive.
- Scope recent-field history to the active farm, clear it when the farm closes, and publish new history only after a swath update succeeds.
- On unload or hotkey-component startup failure, disable callbacks, remove and verify every resolved Harmony owner, clear cached farm state, and destroy the plugin-owned component.
- Reject a second plugin instance before it can change shared runtime or configuration state; release ownership only after cleanup succeeds.
