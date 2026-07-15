# FarmTogether2.AutoModRangeMod

FarmTogether2.AutoModRangeMod adds eligible neighboring tiles to tractor work. It widens automatic
tractor work and can widen both the preview and actual work list while driving a tractor manually.
Action-specific filtering applies when the action can be identified. The game's per-tile vehicle
compatibility check runs only when a current work item is available; a `false` result rejects the tile,
and an exception also rejects it and writes a rate-limited warning. Farm terrain and fence boundaries still apply. On-foot and
recycle work are not widened.

## Compatibility

- Plugin version: `1.0.0`
- Supported target: Farm Together 2 Steam build `23821227`
- Required loader: BepInEx Unity IL2CPP `6.0.0-be.755`
- Required `GameAssembly.dll` SHA-256: `b2abb55931959cf78bcda22a606359b3344cd952aba05de69df1fd7cbada6e6b`
- Required `global-metadata.dat` SHA-256: `b80a90c0681d404cec6f015eae9914c671297912ebf0aad7d8e27c68b7801d2d`

Use the official
[BepInEx Unity IL2CPP 6.0.0-be.755 Windows x64 build](https://builds.bepinex.dev/projects/bepinex_be/755/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.755%2B3fab71a.zip).
The [official IL2CPP installation guide](https://docs.bepinex.dev/master/articles/user_guide/installation/unity_il2cpp.html)
explains how to install BepInEx and complete its first run.

At load time, the plugin hashes both game files. Harmony cleanup and patch activation begin only after
both fingerprints match. If either file is missing, unreadable, or different, the runtime gate stays
inactive and the plugin does not alter Harmony state. Other game binaries are unsupported.

## Installation

1. Install BepInEx Unity IL2CPP `6.0.0-be.755` in the Farm Together 2 game directory.
2. Start the game once so BepInEx can generate its configuration and interop files, then close the game.
3. Create `<Farm Together 2>/BepInEx/plugins/FarmTogether2.AutoModRangeMod/`.
4. Copy `FarmTogether2.AutoModRangeMod.dll` from the mod package into that directory.
5. Start the game. If the fingerprints do not match, the BepInEx log reports the compatibility failure
   and the plugin remains inactive.

## Controls

| Key | Default action |
| --- | --- |
| `F10` | Enable or disable the wider tractor area. |
| `.` (`Period`) | Increase `AutoModeRange` by one. |
| `,` (`Comma`) | Decrease `AutoModeRange` by one. |

`AutoModeRange` is clamped to `0` through `4`:

| Value | Displayed area |
| ---: | --- |
| `0` | Disabled; retain the game's normal tractor area. |
| `1` | `3x3` |
| `2` | `5x5` |
| `3` | `7x7` |
| `4` | `9x9` |

The displayed area describes the square centered on the tractor. The mod keeps every tile already
selected by the game, including normal tractor tiles that fall outside that square.

## Configuration

| Setting | Default | Meaning |
| --- | --- | --- |
| `Enabled` | `true` | Master switch for range widening. |
| `AutoModeRange` | `1` | Half-width of the added square, clamped to `0` through `4`. |
| `SameTypeOnly` | `false` | When enabled, added tiles normally match the tractor's current tile type. Empty ground may also add tilled ground. |
| `ToggleKey` | `F10` | Runtime enable or disable key. |
| `RangeUpKey` | `Period` | Runtime range increase key. |
| `RangeDownKey` | `Comma` | Runtime range decrease key. |
| `ShowPopup` | `true` | Show a short status message after a hotkey change. |
| `DebugLog` | `false` | Write throttled range diagnostics to the BepInEx log. |

With `SameTypeOnly=false`, the mod may add any compatible workable tile in range. With
`SameTypeOnly=true`, it restricts additions to the current field type, which can prevent adjacent
grass from being included while working a prepared field.

## Behavior boundaries

- Automatic tractor work is widened. While driving manually, both the preview and actual tractor work list can be widened.
- On-foot work and recycle operations retain the game's normal selection.
- The original game-selected tractor footprint is retained; the mod only adds eligible neighboring tiles.
- Fences are strict boundaries: both direct L-shaped routes from the tractor to an added tile must be fence-free.
- Roads, buildings, and water are excluded. At least one direct L-shaped route to an added tile must also avoid those tiles.
- When a current work item is available, added tiles are passed to the game's per-tile vehicle compatibility check. A `false` result or an exception rejects the tile. Compatibility exceptions write a rate-limited warning.

## Local source checks

The locked FarmTogether2 ModKit supports both Hosted and LocalInterop builds:

```powershell
pwsh ./scripts/build.ps1 -GameApiMode Hosted -Configuration Release
pwsh ./scripts/build.ps1 -GameApiMode LocalInterop -Configuration Release `
  -InteropDir '<absolute-path-to-BepInEx/interop>'
dotnet test tests/FarmTogether2.AutoModRangeMod.Tests/FarmTogether2.AutoModRangeMod.Tests.csproj `
  -c Release
pwsh -NoProfile -File tests/RegressionGuards.ps1
```

Hosted mode does not read or deploy to local game files. LocalInterop validates the build against the selected real interop assemblies.

Do not add game binaries or generated interop assemblies to the repository.

## License and disclaimer

The source is available under the [MIT License](LICENSE).

This is an unofficial community mod. It is not affiliated with or endorsed by the developers or
publishers of Farm Together 2.
