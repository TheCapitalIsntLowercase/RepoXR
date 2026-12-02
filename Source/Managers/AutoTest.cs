using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.InputSystem.XR;
using UnityEngine.LowLevel;
using UnityEngine.Rendering;
using UnityEngine.Rendering.PostProcessing;
using UnityEngine.XR;

namespace RepoXR.Managers;

/// <summary>
/// Development self-test, started from the command line: <c>--repoxr-autotest wrist,perf,ab [--repoxr-autotest-levels Wizard,Arctic]</c>.
/// Starts a singleplayer run on an in-memory debug save (nothing is written to the saves folder), loads each level
/// with enemies off and god mode on, runs the tests, logs "[AutoTest]" lines, saves pictures and a summary to
/// BepInEx/RepoXR-autotest/&lt;time&gt;, then quits the game.
/// - wrist: poses the off hand like checking a watch, for attached and detached arms; mirror capture, close-up photos,
///   and the measured fit of the wrist terminal on the arm
/// - perf: walks the level's path points, looks four ways at each, records XR GPU time, main thread time and frame time
/// - ab: at the three most expensive views, switches render features off one at a time and records the GPU time saved
/// </summary>
public class AutoTest : MonoBehaviour
{
    private const string Arg = "--repoxr-autotest";
    private const string LevelsArg = "--repoxr-autotest-levels";

    private static string? argTests;
    private static string? argLevels;

    private HashSet<string> tests = [];
    private string outDir = "";
    private readonly StringBuilder summary = new();

    // Frame data, filled every frame while measuring
    private readonly Stopwatch frameWatch = new();
    private float lastMainThreadMs;
    private bool measuring;
    private readonly List<Frame> frames = [];

    private ProfilerRecorder drawCalls, setPass, triangles, shadowCasters;

    private struct Frame
    {
        public float Gpu, Main, Delta;
    }

    // A timestamp before every second-level player loop system, so the main thread's frame splits into named steps
    // (the frame wait shows up as one long step)
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static long[] stampTicks = [];
    private static int[] stampFrame = [];
    private static string[] stampNames = [];
    private static int frameIndex;
    private long lastEndOfFrame;
    private double[] stepSums = []; // summed step times of the frames being measured (no per-frame allocations)
    private int gcAtStart;

    private static void InstallPhaseTimers()
    {
        var loop = PlayerLoop.GetCurrentPlayerLoop();
        var systems = loop.subSystemList;
        var names = new List<string>();
        for (var i = 0; i < systems.Length; i++)
        {
            var phase = systems[i].type?.Name ?? i.ToString();
            var list = new List<PlayerLoopSystem>();
            foreach (var sub in systems[i].subSystemList ?? [])
            {
                var index = names.Count;
                names.Add($"{phase}.{sub.type?.Name}");
                list.Add(new PlayerLoopSystem
                {
                    type = typeof(AutoTest),
                    updateDelegate = () =>
                    {
                        stampTicks[index] = Clock.ElapsedTicks;
                        stampFrame[index] = frameIndex;
                    }
                });
                list.Add(sub);
            }

            systems[i].subSystemList = list.ToArray();
        }

        stampNames = names.ToArray();
        stampTicks = new long[names.Count];
        stampFrame = new int[names.Count];
        PlayerLoop.SetPlayerLoop(loop);
    }

    private struct Stats
    {
        public float GpuAvg, GpuP95, MainAvg, MainP95, DeltaAvg;
        public int Count, Missed, Collections;
        public float[] PhaseAvg;

        public string PhaseSplit => PhaseAvg == null ? "" : string.Join(", ", PhaseAvg
            .Select((ms, i) => (ms, name: i < stampNames.Length ? stampNames[i] : "Gap before frame"))
            .OrderByDescending(p => p.ms).Take(8).Select(p => $"{p.name} {p.ms:F2}"));

        // Missed: frames that took longer than 1.5 refresh intervals at 90 Hz (shown twice by the headset)
        public override string ToString() =>
            $"gpu avg {GpuAvg:F2} p95 {GpuP95:F2} ms, main avg {MainAvg:F2} p95 {MainP95:F2} ms, fps {1000 / Mathf.Max(DeltaAvg, 0.01f):F1}, " +
            $"missed {Missed}/{Count}, gc {Collections}";
    }

    private struct View
    {
        public Vector3 Position;
        public float Yaw;
        public string Name;
        public Stats Stats;
    }

    public static bool Requested => Environment.GetCommandLineArgs().Any(a => a.Equals(Arg, StringComparison.OrdinalIgnoreCase));

    public static void CreateIfRequested()
    {
        var args = Environment.GetCommandLineArgs();
        var index = Array.FindIndex(args, a => a.Equals(Arg, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || index + 1 >= args.Length)
            return;

        argTests = args[index + 1];
        var levelIndex = Array.FindIndex(args, a => a.Equals(LevelsArg, StringComparison.OrdinalIgnoreCase));
        argLevels = levelIndex >= 0 && levelIndex + 1 < args.Length ? args[levelIndex + 1] : "Wizard";

        var go = new GameObject("RepoXR AutoTest");
        DontDestroyOnLoad(go);
        go.AddComponent<AutoTest>();
    }

    private void Awake()
    {
        tests = new HashSet<string>(argTests!.Split(',').Select(t => t.Trim().ToLowerInvariant()));
        outDir = Path.Combine(Paths.BepInExRootPath, "RepoXR-autotest", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(outDir);

        drawCalls = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
        setPass = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
        triangles = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
        shadowCasters = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Shadow Casters Count");

        Log($"tests={string.Join(",", tests)} levels={argLevels} out={outDir}");

        // Silent, and say who ends the run if it is not the test itself
        AudioListener.volume = 0;
        Application.wantsToQuit += () =>
        {
            Log($"quit requested (finished: {finished}), stack: {Environment.StackTrace.Replace('\n', '|')}");
            return true;
        };
        Application.focusChanged += focus => Log($"window focus {focus}");

        InstallPhaseTimers();
        StartCoroutine(EndOfFrames());
        StartCoroutine(Run());
    }

    private bool finished;

    private void LateUpdate()
    {
        // The game may raise the volume again on scene changes
        if (AudioListener.volume > 0)
            AudioListener.volume = 0;

        // Keep steering the view: the rig (and the headset pose under it) can move between frames
        if (heldView is { } view && VRSession.Instance && Player.Camera.VRCameraAim.instance)
            ApplyView(view);
    }

    private static Quaternion? heldView;

    private void OnDestroy()
    {
        drawCalls.Dispose();
        setPass.Dispose();
        triangles.Dispose();
        shadowCasters.Dispose();
    }

    // ------------------------------------------------------------------------------------------------ frame timing

    private void Update()
    {
        // Script execution order is not controllable here; Update of a DontDestroyOnLoad object runs early enough
        // that the gap to end of frame covers game scripts, culling and render submission on the main thread
        frameWatch.Restart();
    }

    private IEnumerator EndOfFrames()
    {
        var wait = new WaitForEndOfFrame();
        while (true)
        {
            yield return wait;
            lastMainThreadMs = (float)frameWatch.Elapsed.TotalMilliseconds;
            var now = Clock.ElapsedTicks;
            var previousEnd = lastEndOfFrame;
            lastEndOfFrame = now;
            var frame = frameIndex++;

            if (!measuring || previousEnd == 0)
                continue;

            // Step k lasts until the next step stamped in this frame; the last one until end of frame (rendering
            // included); the extra last entry is the gap from the previous end of frame to this frame's first step
            var toMs = 1000.0 / Stopwatch.Frequency;
            if (stepSums.Length != stampTicks.Length + 1)
                stepSums = new double[stampTicks.Length + 1];
            var first = -1;
            var prev = -1;
            for (var k = 0; k < stampTicks.Length; k++)
            {
                if (stampFrame[k] != frame)
                    continue;
                if (first < 0)
                    first = k;
                if (prev >= 0)
                    stepSums[prev] += (stampTicks[k] - stampTicks[prev]) * toMs;
                prev = k;
            }

            if (prev >= 0)
                stepSums[prev] += (now - stampTicks[prev]) * toMs;
            if (first >= 0)
                stepSums[^1] += (stampTicks[first] - previousEnd) * toMs;

            frames.Add(new Frame
            {
                Gpu = GpuMs(),
                Main = lastMainThreadMs,
                Delta = Time.unscaledDeltaTime * 1000
            });
        }
    }

    private static float GpuMs()
    {
        if (!XRStats.TryGetGPUTimeLastFrame(out var gpu))
            return -1;
        // OpenXR reports milliseconds; other providers report seconds
        return gpu > 1 ? gpu : gpu * 1000;
    }

    private IEnumerator Measure(float settle, float seconds, Action<Stats> result)
    {
        yield return new WaitForSecondsRealtime(settle);
        frames.Clear();
        if (frames.Capacity < 1024)
            frames.Capacity = 1024;
        Array.Clear(stepSums, 0, stepSums.Length);
        gcAtStart = GC.CollectionCount(0);
        measuring = true;
        yield return new WaitForSecondsRealtime(seconds);
        measuring = false;
        var stats = Summarize(frames);
        stats.PhaseAvg = stepSums.Select(sum => (float)(sum / Math.Max(1, frames.Count))).ToArray();
        stats.Collections = GC.CollectionCount(0) - gcAtStart;
        result(stats);
    }

    private static Stats Summarize(List<Frame> list)
    {
        if (list.Count == 0)
            return default;

        var gpu = list.Select(f => f.Gpu).Where(g => g > 0).OrderBy(g => g).ToArray();
        var main = list.Select(f => f.Main).OrderBy(m => m).ToArray();
        return new Stats
        {
            GpuAvg = gpu.Length > 0 ? gpu.Average() : -1,
            GpuP95 = gpu.Length > 0 ? gpu[(int)(gpu.Length * 0.95f)] : -1,
            MainAvg = main.Average(),
            MainP95 = main[(int)(main.Length * 0.95f)],
            DeltaAvg = list.Average(f => f.Delta),
            Count = list.Count,
            Missed = list.Count(f => f.Delta > 1000f / 90 * 1.5f),
            PhaseAvg = null!
        };
    }

    // ------------------------------------------------------------------------------------------------ main flow

    private IEnumerator Run()
    {
        Log("waiting for the main menu");
        yield return new WaitUntil(() => RunManager.instance && RunManager.instance.levelCurrent &&
                                         RunManager.instance.levelCurrent == RunManager.instance.levelMainMenu &&
                                         GameDirector.instance &&
                                         GameDirector.instance.currentState == GameDirector.gameState.Main);
        yield return new WaitForSecondsRealtime(3);

        var allLevels = RunManager.instance.levels.Where(l => l).ToList();
        Log("levels in game: " + string.Join(", ", allLevels.Select(l => l.name)));

        var first = true;
        foreach (var wanted in argLevels!.Split(','))
        {
            var level = allLevels.FirstOrDefault(l => l.name.IndexOf(wanted.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
            if (!level)
            {
                Log($"level '{wanted}' not found, skipping");
                continue;
            }

            LoadLevel(level!, first);
            first = false;

            var deadline = Time.realtimeSinceStartup + 120;
            while (!LevelReady(level!))
            {
                if (LevelGenerator.Instance && !Environment.GetCommandLineArgs().Contains("--repoxr-autotest-enemies"))
                    LevelGenerator.Instance.DebugNoEnemy = true;

                if (Time.realtimeSinceStartup > deadline)
                {
                    Log($"level {level!.name} did not finish loading in 120 s");
                    Finish();
                    yield break;
                }

                yield return null;
            }

            Log($"level {level!.name} ready");
            PlayerController.instance.playerAvatarScript.playerHealth.godMode = true;
            yield return new WaitForSecondsRealtime(4);
            ResetHeight();
            yield return new WaitForSecondsRealtime(1);
            Log($"eye height above the player: {Head.position.y - PlayerController.instance.transform.position.y:F2} m");

            Audit(level.name);

            if (tests.Contains("wrist"))
                yield return WristTest(level.name);

            if (tests.Contains("perf") || tests.Contains("ab"))
                yield return PerfTest(level.name);
        }

        Finish();
    }

    private static void LoadLevel(Level level, bool fromMenu)
    {
        Log($"loading {level.name}");
        if (fromMenu)
        {
            // MenuActionSingleplayerGame without writing a save: a debug save with no name is never written to disk
            SemiFunc.MainMenuSetSingleplayer();
            RunManager.instance.ResetProgress();
            GameManager.instance.SetConnectRandom(false);
            GameManager.instance.SetLobbyType(GameManager.LobbyTypes.Private);
            StatsManager.instance.SaveFileCreate("", true);
        }

        RunManager.instance.debugLevel = level;
        RunManager.instance.ChangeLevel(true, false, RunManager.ChangeLevelType.RunLevel);
    }

    private static bool LevelReady(Level level) =>
        RunManager.instance && RunManager.instance.levelCurrent == level && GameDirector.instance &&
        GameDirector.instance.currentState == GameDirector.gameState.Main && LevelGenerator.Instance &&
        LevelGenerator.Instance.Generated && PlayerController.instance && VRSession.Instance &&
        VRSession.Instance.Player && VRSession.Instance.Player.Rig;

    private void Finish()
    {
        var file = Path.Combine(outDir, "summary.txt");
        File.WriteAllText(file, summary.ToString());
        Log($"done, summary at {file}; quitting");
        finished = true;
        Application.Quit();
    }

    private void Log(string line, bool toSummary)
    {
        Logger.LogInfo("[AutoTest] " + line);
        if (toSummary)
            summary.AppendLine(line);
    }

    private static void Log(string line) => Logger.LogInfo("[AutoTest] " + line);

    // ------------------------------------------------------------------------------------------------ pose control

    private static TrackedPoseDriver? Driver(Transform t) => t ? t.GetComponent<TrackedPoseDriver>() : null;

    /// <summary>
    /// Hand tracking on or off; the hand targets are then posed by the test. The head keeps tracking: the XR view
    /// always follows the headset, so the test steers the view by turning the camera rig instead (SetView).
    /// </summary>
    private static void SetTracking(bool enabled)
    {
        var rig = VRSession.Instance.Player.Rig;
        foreach (var t in new[] { rig.leftArmTarget, rig.rightArmTarget })
            if (Driver(t) is { } driver)
                driver.enabled = enabled;
    }

    /// <summary>
    /// Turn the camera rig so the (idle, unworn) headset's view points along <paramref name="world"/>
    /// </summary>
    private static void SetView(Quaternion world)
    {
        heldView = world;
        ApplyView(world);
    }

    private static void ApplyView(Quaternion world)
    {
        // Yaw only, like the snap/smooth turn does: pitching the rig would swing the headset's height offset around
        // the rig's pivot and move the eyes. The (unworn) headset's own small tilt stays.
        var aim = Player.Camera.VRCameraAim.instance;
        var aimTransform = aim.transform;
        var below = Quaternion.Inverse(aimTransform.rotation) * Head.rotation;
        var belowYaw = Quaternion.LookRotation(Vector3.ProjectOnPlane(below * Vector3.forward, Vector3.up).normalized + Vector3.forward * 1e-4f).eulerAngles.y;
        var wantedYaw = (world * Vector3.forward) is var f && new Vector3(f.x, 0, f.z).sqrMagnitude > 1e-6f
            ? Quaternion.LookRotation(new Vector3(f.x, 0, f.z)).eulerAngles.y
            : 0;
        var parentYaw = aimTransform.parent ? aimTransform.parent.eulerAngles.y : 0;
        var local = Quaternion.Euler(0, wantedYaw - belowYaw - parentYaw, 0);
        aim.rotationY = local;
        aimTransform.localRotation = local;
    }

    /// <summary>
    /// The sleeping headset reports an arbitrary height; recalibrate like the player's Reset Height button
    /// </summary>
    private static void ResetHeight()
    {
        HarmonyLib.AccessTools.Method(typeof(Player.VRPlayer), "ResetHeight").Invoke(VRSession.Instance.Player, null);
    }

    private static void ResetView()
    {
        heldView = null;
        var aim = Player.Camera.VRCameraAim.instance;
        aim.rotationY = Quaternion.identity;
    }

    private static void Teleport(Vector3 position)
    {
        var controller = PlayerController.instance;
        controller.playerAvatarScript.Spawn(position, controller.transform.rotation);
        controller.rb.position = position;
        controller.rb.linearVelocity = Vector3.zero;
        controller.transform.position = position;
        Physics.SyncTransforms();
    }

    private static Transform Head => VRSession.Instance.MainCamera.transform;

    /// <summary>
    /// Off hand raised in front of the chest, forearm across the body, back of the wrist turned towards the eyes
    /// </summary>
    private static void PoseWatch()
    {
        var rig = VRSession.Instance.Player.Rig;
        var left = !VRSession.IsLeftHanded;
        var target = left ? rig.leftArmTarget : rig.rightArmTarget;
        var other = left ? rig.rightArmTarget : rig.leftArmTarget;

        // Built in the headset's own frame (the unworn headset may be tilted), so the terminal lands in the middle
        // of the view without turning the rig: hand 32 cm ahead, a little to the other side and below the eyes,
        // forearm across the body
        var head = Head;
        var side = left ? 1 : -1;
        var hand = head.TransformPoint(new Vector3(side * 0.10f, -0.02f, 0.37f));
        // Forearm from the shoulder (rig: 24 cm to the side, 20 cm below the eyes) to the hand, so the terminal
        // behind the hand lands near the middle of the view
        var flatRight = Vector3.Cross(Vector3.up, Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized);
        var shoulder = head.position + Vector3.down * 0.2f - flatRight * side * 0.24f;
        var forward = (hand - shoulder).normalized;

        // Wrist turned so the terminal screen faces the eyes: solve the controller roll for the screen normal
        // n (controller space, perpendicular to forward) to point at the eye u: X = nx*u - ny*v, Y = nx*v + ny*u
        var u = Vector3.ProjectOnPlane(head.position - hand, forward).normalized;
        var v = Vector3.Cross(forward, u);
        var n = UI.WristHud.ScreenNormalLocal(left);
        target.rotation = Quaternion.LookRotation(forward, n.x * v + n.y * u);
        target.position = hand;

        // Main hand resting low and out of view
        other.position = head.position + Vector3.down * 0.7f - head.right * side * 0.25f;
        other.rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(head.forward, Vector3.up), Vector3.up);
    }

    // ------------------------------------------------------------------------------------------------ wrist test

    private IEnumerator WristTest(string level)
    {
        var rig = VRSession.Instance.Player.Rig;

        // The rig is hidden and the arms are frozen during camera overrides and while dead; wait those out
        var avatar = PlayerController.instance.playerAvatarScript;
        var start = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - start < 60 &&
               (avatar.localCamera.GetOverrideActive() || avatar.deadSet || !rig.leftArmMesh.transform.parent.gameObject.activeInHierarchy))
            yield return null;
        Log($"wrist test waited {Time.realtimeSinceStartup - start:F1} s for the rig (override {avatar.localCamera.GetOverrideActive()}, " +
            $"camera override {Player.Camera.VRCameraPosition.instance.overridePositionActive}, dead {avatar.deadSet}, " +
            $"arm visible {rig.leftArmMesh.transform.parent.gameObject.activeInHierarchy}, chain {ActiveChain(rig.leftArmMesh.transform)})", true);
        var detachedBefore = Plugin.Config.DetachedArms.Value;
        var hudBefore = Plugin.Config.HUDMode.Value;
        Plugin.Config.HUDMode.Value = Config.HUDModeOption.Terminal;

        SetTracking(false);
        foreach (var detached in new[] { false, true })
        {
            Plugin.Config.DetachedArms.Value = detached;
            var mode = detached ? "detached" : "attached";

            // Pose the hand in front of the eyes (no view steering: turning the rig swings the unworn headset's
            // offset around and moves the shoulders)
            for (var i = 0; i < 90; i++)
            {
                PoseWatch();
                yield return null;
            }

            var terminal = GameObject.Find("Wrist Terminal");
            DumpHud(rig.infoHud);
            var hudComponent = rig.infoHud.GetComponent<UI.WristHud>();
            var toHud = rig.infoHud.position - Head.position;
            Log($"wrist {mode}: looking {hudComponent && hudComponent.Looking} (angle {Vector3.Angle(Head.forward, toHud):F0} deg, {toHud.magnitude:F2} m), " +
                $"can show map {UI.WristHud.CanShowMap()} (map {(bool)Map.Instance}, map tool {(bool)MapToolController.instance}), " +
                $"map on screen {UI.WristHud.ShowingMap}, map active {Map.Instance && Map.Instance.Active}", true);

            if (terminal)
            {
                var arm = !VRSession.IsLeftHanded ? rig.leftArm : rig.rightArm;
                var axis = arm.forward;
                var center = terminal!.transform.position;
                var side = Vector3.Cross(axis, Vector3.up).normalized;
                if (side.sqrMagnitude < 0.01f)
                    side = Vector3.right;
                var up = Vector3.Cross(side, axis).normalized;

                Photo($"{level}-wrist-{mode}-side", center + side * 0.28f + axis * 0.02f, center);
                Photo($"{level}-wrist-{mode}-top", center + up * 0.30f, center, upHint: axis);
                Photo($"{level}-wrist-{mode}-eye", Head.position, center, fov: 30);
                Photo($"{level}-wrist-{mode}-along", center - axis * 0.32f + up * 0.06f, center);

                ReportFit(mode, terminal, arm);
            }
            else
            {
                Log($"wrist {mode}: no Wrist Terminal object (HUD mode {Plugin.Config.HUDMode.Value})", true);
            }
        }

        Plugin.Config.DetachedArms.Value = detachedBefore;
        Plugin.Config.HUDMode.Value = hudBefore;
        SetTracking(true);
        ResetView();
    }

    /// <summary>
    /// Fit of the terminal on the arm: strap inner radius against the arm cone's radius at the strap, from the meshes
    /// </summary>
    private void ReportFit(string mode, GameObject terminal, Transform arm)
    {
        // Device size in its own axes (across, height, along the arm), from the model mesh
        var deviceMesh = terminal.GetComponentsInChildren<MeshFilter>().OrderByDescending(f => f.sharedMesh ? f.sharedMesh.vertexCount : 0).First();
        var size = Vector3.Scale(deviceMesh.sharedMesh.bounds.size, deviceMesh.transform.lossyScale);
        var line = $"wrist {mode}: device {size.x * 100:F1} x {size.z * 100:F1} cm, {size.y * 100:F1} cm tall";

        // Arm cone in world units: radius 70.5 mm at the root shrinking by 0.10918 per unit length, times the arm scale
        var scale = arm.lossyScale.x;
        float ArmRadius(float along) => (0.0705f - 0.10918f * (along / scale)) * scale;

        var axisOrigin = arm.position;
        var axis = arm.forward;
        var controller = !VRSession.IsLeftHanded ? VRSession.Instance.Player.Rig.leftArmTarget : VRSession.Instance.Player.Rig.rightArmTarget;
        var deviceAlong = Vector3.Dot(terminal.transform.position - axisOrigin, axis);
        var controllerAlong = Vector3.Dot(controller.position - axisOrigin, axis);
        var deviceLift = Vector3.ProjectOnPlane(terminal.transform.position - axisOrigin, axis).magnitude - ArmRadius(deviceAlong);
        line += $", centre {(controllerAlong - deviceAlong) * 100:F1} cm behind the controller (controller {controllerAlong * 100:F1} cm along the arm, " +
                $"{Vector3.Distance(controller.position, axisOrigin) * 100:F1} cm from the arm root, arm scale {scale:F2}), saddle {deviceLift * 1000:F1} mm above the arm surface";

        foreach (var strap in arm.GetComponentsInChildren<MeshFilter>().Where(f => f.name.StartsWith("Wrist Terminal Strap")))
        {
            var verts = strap.sharedMesh.vertices.Select(v => strap.transform.TransformPoint(v)).ToArray();
            var along = verts.Select(v => Vector3.Dot(v - axisOrigin, axis)).ToArray();
            var radial = verts.Select(v => Vector3.ProjectOnPlane(v - axisOrigin, axis).magnitude).ToArray();
            float InnerAt(float a) => Enumerable.Range(0, verts.Length).Where(i => Mathf.Abs(along[i] - a) < 0.0002f).Min(i => radial[i]);
            float OuterAt(float a) => Enumerable.Range(0, verts.Length).Where(i => Mathf.Abs(along[i] - a) < 0.0002f).Max(i => radial[i]);
            var back = along.Min();
            var front = along.Max();
            line += $"; {strap.name.Replace("Wrist Terminal ", "")}: {(front - back) * 1000:F1} mm wide, " +
                    $"gap to arm {(InnerAt(back) - ArmRadius(back)) * 1000:F2}/{(InnerAt(front) - ArmRadius(front)) * 1000:F2} mm (back/front), " +
                    $"thickness {(OuterAt(back) - InnerAt(back)) * 1000:F1} mm, arm radius {ArmRadius(back) * 1000:F1}->{ArmRadius(front) * 1000:F1} mm";
        }

        Log(line, true);

        var rig = VRSession.Instance.Player.Rig;
        Log($"wrist {mode} pose: head {Head.position} rig {rig.transform.position} (head offset {rig.headOffset}) arm root {arm.position} " +
            $"controller {controller.position} terminal {terminal.transform.position}, camera override {Player.Camera.VRCameraPosition.instance.overridePositionActive}, " +
            $"local camera override {PlayerController.instance.playerAvatarScript.localCamera.GetOverrideActive()}, tracking driver on {Driver(controller)?.enabled}");
    }

    // ------------------------------------------------------------------------------------------------ perf test

    private IEnumerator PerfTest(string level)
    {
        SetTracking(false);
        var rig = VRSession.Instance.Player.Rig;

        // Hands low at the sides, like walking
        void HandsDown()
        {
            var head = Head;
            var flatForward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            var flatRight = Vector3.Cross(Vector3.up, flatForward);
            rig.leftArmTarget.SetPositionAndRotation(head.position + Vector3.down * 0.65f - flatRight * 0.25f + flatForward * 0.1f,
                Quaternion.LookRotation(flatForward, Vector3.up));
            rig.rightArmTarget.SetPositionAndRotation(head.position + Vector3.down * 0.65f + flatRight * 0.25f + flatForward * 0.1f,
                Quaternion.LookRotation(flatForward, Vector3.up));
        }

        var points = LevelGenerator.Instance.LevelPathPoints.Where(p => p).ToList();
        var stops = Mathf.Min(12, points.Count);
        var views = new List<View>();
        Log($"perf {level}: {points.Count} path points, visiting {stops}", true);

        for (var s = 0; s < stops; s++)
        {
            var point = points[s * points.Count / stops];
            Teleport(point.transform.position + Vector3.up * 0.1f);
            yield return new WaitForSecondsRealtime(0.5f);

            for (var yaw = 0; yaw < 360; yaw += 90)
            {
                SetView(Quaternion.Euler(0, yaw, 0));
                HandsDown();
                Stats stats = default;
                yield return Measure(0.6f, 1.6f, r => stats = r);

                var view = new View { Position = point.transform.position, Yaw = yaw, Name = $"{point.name}#{s}/{yaw}", Stats = stats };
                views.Add(view);
                Log($"perf {level} {view.Name} loop: {stats.PhaseSplit}");
                Log($"perf {level} {view.Name}: {stats} drawcalls {Sample(drawCalls)} setpass {Sample(setPass)} tris {Sample(triangles)} shadowcasters {Sample(shadowCasters)}");
            }
        }

        var all = views.Where(v => v.Stats.Count > 0).ToList();
        if (all.Count > 0)
        {
            var worst = all.OrderByDescending(v => v.Stats.GpuAvg).Take(3).ToList();
            Log($"perf {level} overall: gpu avg {all.Average(v => v.Stats.GpuAvg):F2} ms, worst view {worst[0].Name} {worst[0].Stats.GpuAvg:F2} ms, " +
                $"main avg {all.Average(v => v.Stats.MainAvg):F2} ms, main worst {all.Max(v => v.Stats.MainP95):F2} ms p95, " +
                $"views over 10 ms gpu: {all.Count(v => v.Stats.GpuAvg > 10)}/{all.Count}, " +
                $"missed frames {all.Sum(v => v.Stats.Missed)}/{all.Sum(v => v.Stats.Count)}", true);
            var mirror = worst[0];
            Teleport(mirror.Position + Vector3.up * 0.1f);
            SetView(Quaternion.Euler(0, mirror.Yaw, 0));
            yield return new WaitForSecondsRealtime(1);
            Capture($"{level}-worst-view");

            // Both eyes side by side: a shader that does not support the current stereo mode shows up as content
            // missing or misplaced in one eye
            var displays = new List<XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            var display = displays.FirstOrDefault(d => d.running);
            display?.SetPreferredMirrorBlitMode(XRMirrorViewBlitMode.SideBySide);
            yield return new WaitForSecondsRealtime(0.5f);
            Capture($"{level}-worst-view-both-eyes-{XRSettings.stereoRenderingMode}");
            yield return new WaitForSecondsRealtime(0.5f);
            display?.SetPreferredMirrorBlitMode(XRMirrorViewBlitMode.Default);

            if (tests.Contains("ab"))
                yield return ABTest(level, worst, HandsDown);
        }

        SetTracking(true);
        ResetView();
    }

    private static long Sample(ProfilerRecorder recorder) => recorder.Valid ? recorder.LastValue : -1;

    private IEnumerator ABTest(string level, List<View> worst, Action handsDown)
    {
        var camera = VRSession.Instance.MainCamera;
        var layer = camera.GetComponent<PostProcessLayer>();
        var overlay = CameraOverlay.instance ? CameraOverlay.instance.overlayCamera : null;
        var pp = PostProcessing.Instance;

        var toggles = new List<(string name, Action on, Action off)>();
        void Add(string name, Action on, Action off) => toggles.Add((name, on, off));

        // Only cheap, reversible switches: changing the eye texture size recreates the swapchains, which ends the
        // session while the headset sleeps. "old:" entries put back what RepoXR did before these optimisations.
        if (overlay)
        {
            Add("old: overlay camera HDR+MSAA", () => { overlay!.allowHDR = true; overlay.allowMSAA = true; },
                () => { overlay!.allowHDR = false; overlay.allowMSAA = false; });
        }

        var top = camera.transform.Find("Camera Top")?.GetComponent<Camera>();
        if (top && !top!.enabled)
        {
            var merged = camera.cullingMask;
            var onlyTop = LayerMask.GetMask("TopLayerOnly", "CameraWrap");
            Add("old: separate top camera", () => { top.enabled = true; camera.cullingMask = merged & ~onlyTop; },
                () => { top.enabled = false; camera.cullingMask = merged; });
        }

        if (layer)
            Add("post-processing off", () => layer!.enabled = false, () => layer!.enabled = true);
        if (pp && pp.bloom)
        {
            var was = pp.bloom.enabled.value;
            Add("bloom off", () => pp.bloom.enabled.value = false, () => pp.bloom.enabled.value = was);
        }

        var shadows = QualitySettings.shadows;
        Add("shadows off", () => QualitySettings.shadows = ShadowQuality.Disable, () => QualitySettings.shadows = shadows);
        var shadowDistance = QualitySettings.shadowDistance;
        Add("shadow distance 8", () => QualitySettings.shadowDistance = 8, () => QualitySettings.shadowDistance = shadowDistance);

        if (FindAnyObjectByType<Player.Camera.VRCustomCamera>() is { } custom)
            Add("custom camera off", () => custom.enabled = false, () => custom.enabled = true);

        var results = new Dictionary<string, List<float>>();
        foreach (var view in worst)
        {
            Teleport(view.Position + Vector3.up * 0.1f);
            SetView(Quaternion.Euler(0, view.Yaw, 0));
            handsDown();

            Stats baseline = default;
            yield return Measure(1.0f, 2.0f, r => baseline = r);
            Log($"ab {level} {view.Name} baseline: {baseline}");
            Log($"ab {level} {view.Name} baseline loop: {baseline.PhaseSplit}");

            foreach (var (name, on, off) in toggles)
            {
                on();
                Stats stats = default;
                yield return Measure(1.0f, 2.0f, r => stats = r);
                off();

                var saved = baseline.GpuAvg - stats.GpuAvg;
                if (!results.TryGetValue(name, out var list))
                    results[name] = list = [];
                list.Add(saved);
                Log($"ab {level} {view.Name} {name}: {stats} (gpu saved {saved:F2} ms, main saved {baseline.MainAvg - stats.MainAvg:F2} ms)");
            }

            Stats after = default;
            yield return Measure(1.0f, 2.0f, r => after = r);
            Log($"ab {level} {view.Name} baseline again: {after} (drift {after.GpuAvg - baseline.GpuAvg:F2} ms)");
        }

        foreach (var (name, saved) in results.OrderByDescending(r => r.Value.Average()))
            Log($"ab {level} summary {name}: gpu saved avg {saved.Average():F2} ms ({string.Join(", ", saved.Select(s => s.ToString("F2")))})", true);
    }

    // ------------------------------------------------------------------------------------------------ audit

    private void Audit(string level)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"audit {level}:");
        sb.AppendLine($"  XR: mode {XRSettings.stereoRenderingMode}, eye {XRSettings.eyeTextureWidth}x{XRSettings.eyeTextureHeight}, scale {XRSettings.eyeTextureResolutionScale:F2}, " +
                      $"msaa {XRSettings.eyeTextureDesc.msaaSamples}, refresh {XRDevice.refreshRate:F0} Hz, frame timing stats {FrameTimingManager.IsFeatureEnabled()}, " +
                      $"incremental GC {UnityEngine.Scripting.GarbageCollector.isIncremental}, graphics jobs {SystemInfo.renderingThreadingMode}");
        sb.AppendLine($"  Quality: level {QualitySettings.GetQualityLevel()} ({QualitySettings.names[QualitySettings.GetQualityLevel()]}), pixel lights {QualitySettings.pixelLightCount}, " +
                      $"shadows {QualitySettings.shadows}, shadow res {QualitySettings.shadowResolution}, shadow distance {QualitySettings.shadowDistance}, " +
                      $"cascades {QualitySettings.shadowCascades}, shadowmask {QualitySettings.shadowmaskMode}, aa {QualitySettings.antiAliasing}, " +
                      $"lod bias {QualitySettings.lodBias}, aniso {QualitySettings.anisotropicFiltering}, soft particles {QualitySettings.softParticles}, " +
                      $"realtime reflection probes {QualitySettings.realtimeReflectionProbes}, vsync {QualitySettings.vSyncCount}");

        foreach (var cam in Camera.allCameras)
        {
            var layer = cam.GetComponent<PostProcessLayer>();
            sb.AppendLine($"  Camera '{cam.name}': depth {cam.depth}, eye {cam.stereoTargetEye}, target {(cam.targetTexture ? cam.targetTexture.name : "-")}, " +
                          $"clear {cam.clearFlags}, path {cam.actualRenderingPath}, hdr {cam.allowHDR}, msaa {cam.allowMSAA}, depthTex {cam.depthTextureMode}, " +
                          $"near {cam.nearClipPlane} far {cam.farClipPlane}, mask {MaskNames(cam.cullingMask)}, occlusion {cam.useOcclusionCulling}" +
                          (layer ? $", postfx aa {layer.antialiasingMode}" : ""));
        }

        if (PostProcessing.Instance && PostProcessing.Instance.volume && PostProcessing.Instance.volume.profile)
            sb.AppendLine("  Postfx: " + string.Join(", ", PostProcessing.Instance.volume.profile.settings
                .Select(s => $"{s.GetType().Name}={(s.enabled.value && s.active ? "on" : "off")}")));

        var lights = FindObjectsByType<Light>(FindObjectsSortMode.None);
        var on = lights.Where(l => l.isActiveAndEnabled && l.intensity > 0).ToList();
        sb.AppendLine($"  Lights: {lights.Length} total, {on.Count} enabled; " +
                      string.Join(", ", on.GroupBy(l => $"{l.type}/{l.shadows}/{l.renderMode}").Select(g => $"{g.Key} x{g.Count()}")));
        var shadowLights = on.Where(l => l.shadows != LightShadows.None).OrderBy(l => Vector3.Distance(l.transform.position, Head.position)).Take(12);
        sb.AppendLine("  Nearest shadow lights: " + string.Join("; ", shadowLights.Select(l =>
            $"{l.name} {l.type} range {l.range:F1} res {l.shadowResolution}/{l.shadowCustomResolution} dist {Vector3.Distance(l.transform.position, Head.position):F1}")));

        var renderers = FindObjectsByType<Renderer>(FindObjectsSortMode.None);
        sb.AppendLine($"  Renderers: {renderers.Length} total, {renderers.Count(r => r.enabled && r.gameObject.activeInHierarchy)} active, " +
                      $"shadow casting {renderers.Count(r => r.enabled && r.gameObject.activeInHierarchy && r.shadowCastingMode != ShadowCastingMode.Off)}");
        var top = Camera.allCameras.FirstOrDefault(c => c.name == "Camera Top");
        if (top)
        {
            var only = renderers.Where(r => r.enabled && r.gameObject.activeInHierarchy && (top!.cullingMask & (1 << r.gameObject.layer)) != 0)
                .GroupBy(r => LayerMask.LayerToName(r.gameObject.layer));
            sb.AppendLine($"  Camera Top path {GetPath(top!.transform)}; draws: " + string.Join("; ", only.Select(g =>
                $"{g.Key}: " + string.Join(", ", g.Take(8).Select(r => r.name)) + (g.Count() > 8 ? $" (+{g.Count() - 8})" : ""))));
        }
        sb.AppendLine($"  Reflection probes: {FindObjectsByType<ReflectionProbe>(FindObjectsSortMode.None).Count(p => p.isActiveAndEnabled && p.mode == ReflectionProbeMode.Realtime)} realtime active");
        sb.AppendLine($"  Profiler counters valid: drawcalls {drawCalls.Valid}, setpass {setPass.Valid}, tris {triangles.Valid}, shadowcasters {shadowCasters.Valid}");

        foreach (var line in sb.ToString().Split('\n'))
            if (line.Trim().Length > 0)
                Log(line.TrimEnd(), true);
    }

    private static string ActiveChain(Transform t) =>
        t.parent ? ActiveChain(t.parent) + $"/{t.name}:{(t.gameObject.activeSelf ? 1 : 0)}" : $"{t.name}:{(t.gameObject.activeSelf ? 1 : 0)}";

    private static string GetPath(Transform t) => t.parent ? GetPath(t.parent) + "/" + t.name : t.name;

    private static void DumpHud(RectTransform hud)
    {
        Log($"hud: {GetPath(hud)} size {hud.rect.size} scale {hud.lossyScale.x:E2} layer {LayerMask.LayerToName(hud.gameObject.layer)}");
        foreach (RectTransform child in hud)
        {
            var text = child.GetComponentInChildren<TMPro.TMP_Text>(true);
            Log($"  {child.name}: active {child.gameObject.activeInHierarchy} anchors {child.anchorMin}-{child.anchorMax} pivot {child.pivot} " +
                $"pos {child.anchoredPosition} size {child.rect.size} scale {child.localScale.x:F2}" +
                (text ? $", text '{text!.text.Replace("\n", " ")}' font {text.fontSize:F0}" : ""));
        }
    }

    private static string MaskNames(int mask)
    {
        var names = new List<string>();
        for (var i = 0; i < 32; i++)
            if ((mask & (1 << i)) != 0)
                names.Add(LayerMask.LayerToName(i) is { Length: > 0 } n ? n : i.ToString());
        return names.Count == 32 ? "Everything" : string.Join("|", names);
    }

    // ------------------------------------------------------------------------------------------------ pictures

    private void Capture(string name)
    {
        var file = Path.Combine(outDir, name + "-mirror.png");
        ScreenCapture.CaptureScreenshot(file);
        Log($"capture {file}");
    }

    private void Photo(string name, Vector3 position, Vector3 target, float fov = 40, Vector3? upHint = null)
    {
        const int width = 1280, height = 960;
        var main = VRSession.Instance.MainCamera;

        var go = new GameObject("AutoTest Photo");
        var cam = go.AddComponent<Camera>();
        cam.enabled = false;
        cam.stereoTargetEye = StereoTargetEyeMask.None;
        cam.cullingMask = main.cullingMask;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.25f, 0.27f, 0.3f);
        cam.nearClipPlane = 0.01f;
        cam.farClipPlane = 30;
        cam.fieldOfView = fov;
        go.transform.SetPositionAndRotation(position, Quaternion.LookRotation(target - position, upHint ?? Vector3.up));

        // A small fill light so the shape reads in dark levels
        var light = new GameObject("AutoTest Photo Light").AddComponent<Light>();
        light.type = LightType.Point;
        light.range = 1.5f;
        light.intensity = 1.2f;
        light.transform.position = position + (target - position) * 0.3f + Vector3.up * 0.1f;

        var rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
        cam.targetTexture = rt;
        cam.Render();

        var previous = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
        tex.Apply();
        RenderTexture.active = previous;

        var file = Path.Combine(outDir, name + ".png");
        File.WriteAllBytes(file, tex.EncodeToPNG());
        Log($"photo {file}");

        cam.targetTexture = null;
        RenderTexture.ReleaseTemporary(rt);
        Destroy(tex);
        Destroy(light.gameObject);
        Destroy(go);
    }
}
