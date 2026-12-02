# RepoXR, but it's fixed (and there's a terminal)

VR for R.E.P.O. **v0.5.4**. This is a fork of [RepoXR by DaXcess](https://thunderstore.io/c/repo/p/DaXcess/RepoXR/),
which stopped working when the game moved to Unity 6 in v0.5. I ported it over, fixed what broke, made it run a lot
faster and strapped a little computer to your arm.

**All the credit for the actual VR mod goes to DaXcess.** The rig, hands, grabbing, menus, inventory, map tool and
multiplayer support are theirs. Please don't take bugs in this fork to DaXcess or their Discord; open an issue on
[my GitHub](https://github.com/TheCapitalIsntLowercase/RepoXR/issues) instead.

> Uninstall **DaXcess-RepoXR** before installing this. Both use the same plugin ID and only one of them can load.

## Gallery

![me when 90fps](https://raw.githubusercontent.com/TheCapitalIsntLowercase/RepoXR/port/v0.5.4/thunderstore/gallery/1-me-when-90fps.png)

![stonks](https://raw.githubusercontent.com/TheCapitalIsntLowercase/RepoXR/port/v0.5.4/thunderstore/gallery/2-stonks.png)

![its on ur arm](https://raw.githubusercontent.com/TheCapitalIsntLowercase/RepoXR/port/v0.5.4/thunderstore/gallery/3-its-on-ur-arm.png)

![actual footage](https://raw.githubusercontent.com/TheCapitalIsntLowercase/RepoXR/port/v0.5.4/thunderstore/gallery/4-actual-footage.png)

![patch notes](https://raw.githubusercontent.com/TheCapitalIsntLowercase/RepoXR/port/v0.5.4/thunderstore/gallery/5-patch-notes.png)

## What's different from RepoXR 1.2.3

**It works on v0.5.4.** The original crashes on boot on 0.5 (the OpenXR plugin and asset catalog were built for Unity
2022). Everything was rebuilt for Unity 6, and every game patch was checked and retargeted against 0.5.4. That fixed:

- menus not clicking, pointers not working
- head and hand tracking freezing (and turning feeling inverted) after loading into a level
- grabbing from the hand, push/pull and rotating held objects
- climbing while tumbling
- vehicle steering and the snow bike

**It runs better.** Measured with the same test run on each level, RTX 4060, Steam Frame, 2480x2480 per eye, game on
Ultra:

| | before | after |
|---|---|---|
| GPU time per frame (average) | 10.6 ms | 4.8 ms |
| GPU time, worst view | 12.1 ms | 8.0 ms |

In those runs it holds 90 fps with under 0.7% missed frames, enemies on or off. Before, normal play sat around 45-65
fps with reprojection. Where it came from:

- the UI overlay camera was rendering with HDR and MSAA on top of a non-HDR game camera, an extra full-resolution
  target per eye for nothing (2-4 ms)
- held items, arms and the flashlight were drawn by a second camera in a whole extra deferred pass per eye. They're now
  drawn by the main camera (2-3 ms), which also stops them showing through walls
- motion blur and film grain are off in VR by default (blur on head movement is a great way to feel sick, and grain
  shimmers because it's drawn separately per eye). You can turn them back on under Rendering

**There's a terminal.** Your health, energy, goal and haul used to float at your waist. Now they live on a little
wrist computer strapped to your off-hand arm. Turn your wrist to look at it and the screen wakes up and shows the live
map, with the same power on/off sounds as the map tool. Don't like it? *UI > HUD Position* switches between Terminal,
a floating Wrist panel, and the old Belt.

**Smaller stuff**

- Grab and map can be set to hold or toggle (Gameplay settings)
- Map holster at the hip or shoulder
- Grab haptics are one pulse on grab/release instead of buzzing the whole time you hold something
- The Interface settings page actually has settings on it now

## Known issues

- Only tested on R.E.P.O. v0.5.4 with SteamVR (Steam Frame and Quest-style controllers). Other OpenXR runtimes
  should work like they did with RepoXR, but I haven't tried them.
- The 0.5 "update" popup on the main menu is hidden in VR because its text renders as boxes.
- Mod compatibility is the same story as RepoXR: libraries are fine, anything that messes with the camera or FOV
  will fight with the headset.

If something breaks, grab `BepInEx/LogOutput.log` from your profile and attach it to an issue.

## Credits

- **DaXcess** for RepoXR, the asset project and FixPluginTypesSerialization. This fork wouldn't exist without it. The
  icon is their original RepoXR icon (from the GPL repo) with my MS Paint crimes on top.
- **alexjs-dev** for their 0.5.4 port notes; the scene loading fix here is based on that write-up.
- **crimecock** and **largoz**, whose 0.5 forks I used as a reference for what changed in the game.
- **semiwork** for R.E.P.O. Not affiliated with or endorsed by them.
- BepInEx, HarmonyX, Unity's OpenXR plugin and the Khronos OpenXR loader.

## License

GPL-3.0, same as RepoXR. Full source for every release is on
[GitHub](https://github.com/TheCapitalIsntLowercase/RepoXR) (branch `port/v0.5.4`), and the license and credits are
included in the package.
