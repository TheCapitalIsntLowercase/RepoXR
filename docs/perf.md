# Performance (R.E.P.O. v0.5.4, multi-pass)

Target: a steady 90 Hz on the Steam Frame, i.e. 11.1 ms per frame. The Steam Frame streams the image, so SteamVR's
compositor and the video encoder share the GPU: in practice frames start to miss once the game's GPU time passes about
8.5–9 ms.

## How it is measured

`--repoxr-autotest <tests> [--repoxr-autotest-levels Wizard,Arctic,...] [--repoxr-autotest-enemies]` on the game's
command line (Gale or `steam -applaunch 3241660 ... --repoxr-autotest perf,ab`). See `Source/Managers/AutoTest.cs`.

- Starts a singleplayer run on an in-memory debug save (nothing is written to the saves folder), god mode on, enemies
  off unless `--repoxr-autotest-enemies`.
- **perf**: teleports to 12 of the level's path points and looks four ways at each (48 views per level), 1.6 s per
  view: XR GPU time (`XRStats`), frame time, main-thread time split by player-loop step, draw calls, GC collections.
- **ab**: at the three most expensive views, switches one feature at a time and records the GPU time saved.
- **wrist**: poses the off hand like checking a watch, attached and detached arms; photos from the eye, side, top and
  along the arm; measures strap gap and arm radius from the generated meshes.
- Writes `[AutoTest]` lines to `BepInEx/LogOutput.log` and pictures + `summary.txt` to `BepInEx/RepoXR-autotest/<time>`,
  then quits.

"Missed" below counts frames that took longer than 1.5 refresh intervals (16.7 ms), i.e. frames the headset showed
twice. SteamVR's own per-run averages come from `Steam/logs/vrcompositor.txt` ("ApplicationTime CPU / GPU").

Setup: RTX 4060 8 GB, Steam Frame over Steam Link, 2480 x 2480 per eye (100%), game graphics on Ultra, the tester's
own mod settings (custom spectator camera on at 25 fps). The tests run with the headset unworn (SteamVR standby), so
frame pacing is slightly less even than in use; GPU and CPU times are unaffected.

## Results (2026-12-02)

Before (same harness, same levels):

| | GPU avg | Worst view | Views over 10 ms |
|---|---|---|---|
| Wizard | 10.6 ms | 12.1 ms | 37 / 48 |

Playtests before: SteamVR app CPU 12.3 ms, GPU 13.1–14.9 ms, 45–65 fps with reprojection.

After:

| Level | GPU avg | Worst view | Missed frames |
|---|---|---|---|
| Wizard | 4.83 ms | 6.63 ms | 19 / 6903 (0.28%) |
| Arctic | 4.95 ms | 8.00 ms | 33 / 6892 (0.48%) |
| Manor | 4.95 ms | 6.71 ms | 18 / 6923 (0.26%) |
| Museum | 5.08 ms | 5.97 ms | 35 / 6902 (0.51%) |
| Desert | 4.65 ms | 6.75 ms | 21 / 6911 (0.30%) |
| Wizard, enemies on | 4.88 ms | 6.61 ms | 45 / 6882 (0.65%) |
| Arctic, enemies on | 4.54 ms | 6.44 ms | 36 / 6844 (0.53%) |

SteamVR over the 20 minute five-level run: app CPU 4.9 ms, GPU 5.9 ms. No view in any level went over 10 ms GPU.

Main thread per frame (Arctic): scripts ~2.5 ms (Update + LateUpdate), render submission ~1.5 ms, physics ~0.5 ms; the
rest is waiting for the next XR frame. No GC collections during any measurement (incremental GC is on).

## What changed and what it saved

GPU time saved at the three worst Wizard views (A/B, average):

| Change | Saved |
|---|---|
| Overlay (UI-only) camera without HDR + MSAA: stacked on a non-HDR main camera, they cost an extra full-resolution target and resolve per eye | 2.1–3.8 ms |
| "On top" camera folded into the main camera: it re-drew held items, arms, the flashlight and the wrist HUD in a second deferred pass per eye after clearing depth, which in VR also made them show through walls | 1.8–3.2 ms |
| Dynamic resolution removed: OpenXR ignores `renderViewportScale`, and resizing eye textures mid-game ends the session while the headset sleeps | — |

Measured and kept (they are part of the look): shadows (1.3–2.1 ms), post-processing (1.0–1.2 ms), bloom
(0.2–0.8 ms). Bloom fast mode, lower bloom diffusion, pixel light count, LOD bias and far clip saved nothing.

The custom spectator camera (Rendering > Custom Camera) costs about 0.5 ms of main-thread time on average; it stays
inside the budget at 25 fps.

## Not done

- Single-pass instanced stereo stays off (`SinglePassRendering`): multi-pass already has more than 3 ms of headroom,
  and some game shaders may draw in one eye only. The `perf` test saves a both-eyes mirror capture for checking it.
