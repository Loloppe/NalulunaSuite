# NalulunaSuite

A compatibility shim that lets your own copies of [nalulululuna](https://nalulululuna.fanbox.cc)'s Beat Saber mods run on **Beat Saber 1.46.0**, which they do not officially support yet.

> **This repository contains no Naluluna code or binaries.** The Naluluna mods are paid, closed-source mods distributed through the author's Fanbox. You need your own legitimately obtained copies. Please support the author, and do not redistribute their DLLs, patched or not.
> This project is not affiliated with or endorsed by nalulululuna.

## Status

Tested against the 1.44.1 builds of the Naluluna mods on Beat Saber 1.46.0:

| Mod | Status |
|---|---|
| NalulunaUtils | Loads; shared library the others depend on |
| NalulunaCounters | Working |
| NalulunaRewinder | Working |
| NalulunaLevelDetail | Working |
| NalulunaSongPreview | Working |
| NalulunaEnergy | Loads without errors (not thoroughly tested) |
| NalulunaShaders | Loads without errors (not thoroughly tested) |

Known limitations:

- **Custom song color overrides** (SongCore per-difficulty colors) are treated as absent; SongCore changed its data layout.
- The **mirror layer patch** (first/third-person layers in mirror reflections) is disabled; 1.46.0 replaced the mirror renderer with a URP render feature.
- In **multiplayer**, `OnGameSceneActive: Failed: Gameplay Component` is still logged once per song. The shim fills in the references left empty, but cannot rerun any other setup NalulunaUtils skips after that point.

## How it works

The Naluluna DLLs are obfuscated, so they are **not** decompiled or recompiled. Their code and protection stay exactly as shipped. Compatibility comes from two layers:

1. **Reference retargeting (offline, `Tools/Retarget`).** A Mono.Cecil tool rewrites only the metadata references that 1.46.0 broke, writing patched *copies* of your DLLs:
   - `LevelCompletionResults` enums and fields moved to `LevelCompletionResultsBase` (scores now in `score.multiplied` / `score.modified`, `missedCount` became `missedCutsCount`)
   - `HapticPresetSO` moved to `BeatSaber.Haptics`; `VRInputModule` moved from `VRUI` to `Main` (including inside `[HarmonyPatch]` attributes)
   - `Scene.handle` became a `SceneHandle`; `AudioTimeSyncController.State` became `IAudioTimeSource.State`
   - `[HarmonyPatch]` classes whose target no longer exists are disabled so Harmony's `PatchAll` doesn't abort
2. **Runtime shim (`NalulunaSuite` BSIPA plugin).** NalulunaUtils looks up many game members by name through its `NalulunaUtils.Reflection` helpers and `NalulunaUtils.Compatibility` wrappers. The plugin loads before NalulunaUtils and uses Harmony to:
   - redirect renamed or removed fields and methods (e.g. `PauseController.HandlePauseMenuManagerDidPressContinueButton` → `Resume()`)
   - reimplement wrapper members whose underlying API was redesigned in 1.46.0: environment name lists, `BeatmapLevel.GetEnvironmentName`, SongCore requirement checks (`IsNoodleMap` / `IsChromaMap`), and `Beatmap.GetBeatmapDataAsync` (used by LevelDetail and SongPreview), which now loads through `BeatmapLevelsModel` + `BeatmapDataLoader`
   - keep NalulunaUtils' Zenject container registrations when 1.46.0's temporary loading scenes unload
   - fill `BeatSaber.levelCompletionResults` before the results screen postfixes run
   - skip LevelDetail's analysis when beatmap data or environment info is unavailable
   - restore the beatmap editor `didFinishEvent` subscription, and the gameplay references that are missed because the multiplayer `SaberManager` is still inactive

## Repository layout

| Path | Contents |
|---|---|
| `NalulunaSuite/` | The BSIPA companion plugin (`NalulunaSuite.sln`) |
| `Tools/Retarget` | Rewrites broken references in copies of the Naluluna DLLs |
| `Tools/RefCheck` | Lists references, attribute types and `[HarmonyPatch]` targets that don't resolve against a game install |
| `Tools/WrapCheck` | Lists `NalulunaUtils.Compatibility` wrapper members with no same-named member on the 1.46.0 game type |
| `Tools/Dump` | Prints a type's members from any game install (`--fields-of-type` finds holders of a service) |
| `Tools/Shared` | Shared Cecil helpers |

## Building and installing

Requirements: .NET SDK 8+ (for the tools), Beat Saber 1.46.0 with BSIPA, SongCore, BSML and SiraUtil, and your own copies of the Naluluna mods (1.44.1 builds recommended).

```sh
GAME="C:/Program Files (x86)/Steam/steamapps/common/Beat Saber"

# 1. Retarget your Naluluna DLLs (put your copies in Tools/NalulunaOriginal144 first).
dotnet run -c Release --project Tools/Retarget -- "$GAME" Tools/NalulunaPatched Tools/NalulunaOriginal144/*.dll

# 2. Check that everything resolves against 1.46.0 (expect no output under each file).
EXTRA_DIR="$PWD/Tools/NalulunaPatched" dotnet run -c Release --project Tools/RefCheck -- "$GAME" Tools/NalulunaPatched/*.dll

# 3. Build the companion plugin (compiles against Tools/NalulunaPatched/NalulunaUtils.dll).
dotnet build NalulunaSuite/NalulunaSuite/NalulunaSuite.csproj -c Release
```

The plugin project reads the game path from `BeatSaberDir`, which defaults to the Steam path above. Override it in `NalulunaSuite/NalulunaSuite/NalulunaSuite.csproj.user` if your install is elsewhere.

Then copy into `Beat Saber/Plugins/`:

- `Tools/NalulunaPatched/Naluluna*.dll`
- `NalulunaSuite/NalulunaSuite/bin/Release/net48/NalulunaSuite.dll`

To uninstall, delete those files from `Plugins`.

A **Debug** build of the plugin also logs every by-name lookup NalulunaUtils makes that returns null (`[missing] ...`). Most are harmless version probes, but it's the fastest way to find what a future game update broke.

## License

[MIT](LICENSE), covering the code in this repository only. The Naluluna mods remain the property of their author.
