# Phase 0: upstream RepoXR 1.2.3 against R.E.P.O. v0.5.4

Base: `DaXcess/RepoXR` `main` @ `15b4aec` (RepoXR 1.2.3, built for R.E.P.O. v0.4.4 / Unity 2022.3).
Target: R.E.P.O. v0.5.4, Unity 6000.3.28f1.

## Toolchain findings

- Upstream needs the **.NET 10 SDK** (C# 14 `extension` blocks in `HarmonyPatcher.cs`, `Config.cs`). SDK 8 fails with `CS0106`.
- `tools/PatchCheck` must run on **.NET 8**: HarmonyX 2.7 / MonoMod 21 create `LocalBuilder`, which is abstract from .NET 9 on.
- Building against the installed game uses `RepoXR.csproj.user` (`USE_TESTER=true`, `TesterGamePath`), already supported by upstream.

## Compile breaks against v0.5.4 (14 errors, 5 members)

| Error | Member |
|---|---|
| CS0117 | `PostProcessing.Start` (merged into `Awake`) |
| CS0246/CS0103 | `MenuPageSavesRename` (type removed) |
| CS0246/CS0103 | `MenuPageServerListCreateNew` (type removed) |
| CS0246/CS0103 | `MenuPageServerListSearch` (type removed) |
| CS0117 | `MenuPagePassword.PasswordTextSet` (method removed) |

The rest compiles, but Harmony targets are bound by name at runtime, so compiling proves little. See the patch check.

## Patch check

`tools/PatchCheck` loads the built `RepoXR.dll` next to the game's assemblies, resolves every Harmony target, checks injected
parameters, runs every transpiler on the game's real IL, and simulates the evaluation stack of the result (a transpiler whose
match fails can still emit IL that only fails at JIT time in the game). Full output: [patch-check-v0.5.4.md](patch-check-v0.5.4.md).

254 patch methods: **215 OK, 11 GONE, 14 BROKEN, 9 NO-EFFECT, 5 UNVERIFIED**.

### What to do with the 39 non-OK patches

| Class | Patches | Cause in v0.5.4 | Fix |
|---|---|---|---|
| MOVED (overload) | `CameraEffectsPatches.DisableShakeMenu`, `MapToolPatches.NoShakePatch` | `CameraShake.Shake` gained `(float, float, float _rumbleMultiplier)` | Pin argument types |
| MOVED (overload) | `InputPatches.InputToggleGet` | `InputToggleGet(InputKey, string scheme)` added | Pin argument types |
| MOVED (overload) | `EnemyCeilingEyePatches.SetCameraSoftRotationPatch`, `EnemyHeartHuggerPatches.LookAtPatch`, `ItemGumballPatches.LookAtPatch` | `CameraAim.AimTargetSoftSet` gained a `SoftFollowOptions?` overload | Pin argument types in the transpiler matches |
| MOVED (Unity 6) | `PhysGrabberUniversalPatches.HandBasedTumbleClimbPatch` | `Quaternion.Angle` moved to `ClimbTargetUpdate`; climb now steers toward the hand-placed puller | Done: patch only the swing-start transform |
| MOVED (rename) | `InputPatches.InputDisplayGetString` | Parameters renamed to `_action`, `_index` | Rename injected parameters |
| MOVED | `InputPatches.NoUnderlinePatch` | `InputDisplayReplaceTags` no longer returns from `InputManager` (tags moved, see `SemiFunc`/`InputGlyphs`) | Retarget |
| MOVED | `PhysGrabberPatches.ForceHoldPatch` | Toggle-grab release moved from `Update` to `GrabInputActiveGet`; at runtime the failed match made invalid IL that disabled every `PhysGrabberPatches` patch | Done: retargeted |
| MOVED | `PostProcessingPatches.PostProcessingPatch` | `Start` merged into `Awake` | Retarget to `Awake` |
| MOVED | `MenuPageSavesPatches` (2), `MenuTextInputPatches` (4) | Rename/create/search pages replaced by `MenuPagePopUpTextInput` | Rewrite against the popup |
| GONE | `PasswordMenuPatches.TextCursorPatch` | `MenuPagePassword.PasswordTextSet` removed | Rewrite |
| REWRITE (IL changed) | `PhysGrabberPatches.DisableTurningPatch`, `ObjectTurningPatches` | `ObjectTurning` split into `ObjectTurnAccelerationGet` / `ObjectTurningInputUpdate` / `ObjectTurningGridUpdate` | Done: retargeted to the new methods |
| REWRITE (IL changed) | `ItemVehiclePatches` drift/steering/updateSteering, `ValuableArcticSnowBikePatches.BikeHandSteeringPatch` | Vehicle code reworked | Done: one patch on the new `ItemVehicle.ControlCameraForward` getter; snow bike on `DriveHeadingUpdate` |
| REWRITE (IL changed) | `DebugPatches.InjectVRTextPatch` | Debug UI changed | Done: append to `version.title` |
| NO-EFFECT | 8 `InputPatches.*MouseInputs` / `PatchMenuElementSaveFile` | Menus click through `InputKey.UIClick` instead of the mouse button | Drive `UIClick` from VR, drop these transpilers |
| NO-EFFECT | `ItemVehiclePatches.ApplyVehicleMovementPatch` | Vehicle code reworked | Re-implement |
| UNVERIFIED | `CosmeticPatches`, `InventoryPatches` (2), `TutorialPatches.SwitchPagePatch`, `UniversalMapToolPatches.MapToolTransformPatch` | Transpiler touches a Unity native call at patch time; can only run in game. `InventoryPatches` also hard-codes compiler names like `<AnimateEquip>d__55` | Verify in game; remove compiler-generated names |

## Not covered by the patch check

- **Unity 6 runtime**: RepoXR compiles against `UnityEngine.Modules` 2022.3 and Unity 2022 XR packages. Phase 1 swaps to Unity 6 references.
- **Behaviour changes with valid signatures** (patches apply, nothing works). Known from `alexjs-dev/RepoXR` `docs/repo-0.5.4-port.md`:
  menu intro gating raycasts, `UIMouseHover` scaling by `lossyScale` and requiring window focus, gamepad keyboard-navigation,
  scene handoff with two `MainCamera`s loaded at once, Unity 6 TextMeshPro. These need in-game testing in Phase 2.
- **Startup errors** seen on this PC (Addressables JSON catalog, OpenXR `AnalyticsResult`): Phase 1.

## Phase 0 gate

- [x] Full list of compile breaks
- [x] Patch map with every target classified

## Found in headset testing (Phase 1)

InputKeys added in 0.5 with no VR action yet (they fall back to the vanilla keyboard/mouse binding):
`ChatConfirm`, `UINavigate`, `UITabLeft`, `UITabRight`, `PushPull`, `VehicleAccelerate`, `VehicleBrake`,
`VehicleDriftLeft`, `VehicleDriftRight`, `VehicleExit`, `VehicleGrab`, `ExpressionWheel`.
`UIClick` is mapped to the pointing hand's trigger. The rest belong with the Phase 2 vehicle and UI work.
