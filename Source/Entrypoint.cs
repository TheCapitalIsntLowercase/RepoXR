using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RepoXR.Assets;
using RepoXR.Input;
using RepoXR.Managers;
using RepoXR.Networking;
using RepoXR.Patches;
using RepoXR.Player.Camera;
using RepoXR.UI;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace RepoXR;

[RepoXRPatch]
internal static class Entrypoint
{
    /// <summary>
    /// The default setup for VR for every scene
    /// </summary>
    internal static void SetupDefaultSceneVR(Scene scene)
    {
        // We grab all these references manually as most of the instances aren't set yet
        // Since most of them run in the "Start" lifetime function.
        // Everything is looked up in the loaded scene: R.E.P.O. 0.5 loads the next scene while the previous one
        // (with its own UI and MainCamera) is still loaded, so GameObject.Find and Camera.main can hit the old one.
        var ui = SceneRoot(scene, "UI");
        if (!ui)
        {
            Logger.LogDebug($"[Scene] {scene.name} has no game UI, skipping VR scene setup");
            return;
        }

        // Disable blocking UI
        ui!.transform.Find("UI/Canvas").GetComponent<Canvas>().enabled = false;

        var canvas = ui.transform.Find("HUD/HUD Canvas");
        var fade = canvas.Find("Fade");
        var video = canvas.Find("Render Texture Video");
        var loading = canvas.Find("Loading");
        var moon = canvas.Find("Moon UI");
        var splash = canvas.Find("Splash Screen");
        var result = canvas.Find("Result Screen");

        // The overlay camera is always in the same position in the hierarchy, in every scene
        var overlayCamera = canvas.parent.Find("Camera Overlay").GetComponent<Camera>();
        var mainCamera = MainCameraIn(scene);
        Logger.LogDebug($"[Scene] {scene.name}: VR camera is {mainCamera.name}");

        // Add tracking to camera
        mainCamera.gameObject.AddComponent<VRCameraTracker>();

        // Parent overlay to main camera
        overlayCamera.transform.SetParent(mainCamera.transform, false);
        overlayCamera.transform.localPosition = Vector3.zero;

        overlayCamera.depth = 2;
        overlayCamera.farClipPlane = 1000;
        overlayCamera.orthographic = false;
        overlayCamera.clearFlags = CameraClearFlags.Depth;
        // UI only, stacked on a non-HDR, non-MSAA main camera: HDR + MSAA here cost an extra full-resolution
        // render target and resolve per eye (about 3 ms of GPU time per frame on an RTX 4060)
        overlayCamera.allowHDR = false;
        overlayCamera.allowMSAA = false;
        overlayCamera.targetTexture = null;
        overlayCamera.nearClipPlane = 0.01f;

        // Disable post-processing layer on UI camera (it's sort of broken)
        Object.Destroy(overlayCamera.GetComponent<PostProcessLayer>());

        // Make sure main camera renders to VR
        mainCamera.targetTexture = null;

        // Create blocking overlay (fade + static video)
        var overlayCanvas = new GameObject("VR Overlay Canvas") { layer = 5 }.AddComponent<Canvas>();
        overlayCanvas.renderMode = RenderMode.ScreenSpaceCamera;
        overlayCanvas.worldCamera = overlayCamera;
        overlayCanvas.sortingOrder = 5; // Put a little higher up the order so it renders on top

        fade.SetParent(overlayCanvas.transform, false);
        video.SetParent(overlayCanvas.transform, false);

        // Replace original material since that one has some transparency issues
        video.GetComponent<RawImage>().material = AssetCollection.VideoOverlay;

        // Make sure the components on the overlay fill the entire screen
        overlayCanvas.transform.GetComponentsInChildren<RectTransform>(true).Do(rect =>
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
        });

        // Create loading canvas
        var loadingCanvas = new GameObject("VR Loading Canvas") { layer = 5 }.AddComponent<Canvas>();
        loadingCanvas.renderMode = RenderMode.WorldSpace;
        loadingCanvas.sortingOrder = 6; // Loading canvas needs to render on top of literally everything
        loadingCanvas.transform.localPosition = Vector3.zero;
        loadingCanvas.transform.localEulerAngles = Vector3.zero;
        loadingCanvas.transform.localScale = Vector3.one * 0.01f;
        loadingCanvas.transform.SetParent(mainCamera.transform.parent, false);
        loadingCanvas.gameObject.AddComponent<UI.LoadingUI>();
        loadingCanvas.GetComponent<RectTransform>().sizeDelta = new Vector2(720, 400); // For masking

        loading.SetParent(loadingCanvas.transform, false);

        // Moon UI stuff
        var moonMask = new GameObject("Moon Mask")
        {
            transform =
            {
                parent = loadingCanvas.transform,
                localScale = Vector3.one,
                localPosition = Vector3.zero,
                localRotation = Quaternion.identity
            }
        }.AddComponent<RectMask2D>().GetComponent<RectTransform>();
        moonMask.sizeDelta = new Vector2(800, 550);

        moon.SetParent(moonMask.transform, false);
        moon.localScale = Vector3.one * 0.8f;

        // Result screen stuff (Cosmetic tokens)
        var resultMask = new GameObject("Result Mask")
        {
            transform =
            {
                parent = loadingCanvas.transform,
                localScale = Vector3.one,
                localPosition = Vector3.zero,
                localRotation = Quaternion.identity
            }
        }.AddComponent<RectMask2D>().GetComponent<RectTransform>();
        resultMask.sizeDelta = new Vector2(720, 405);

        result.SetParent(resultMask.transform, false);

        splash.SetParent(loadingCanvas.transform, false);
        splash.SetAsFirstSibling(); // Prevent obscuring the loading UI

        // Create custom camera (if enabled)
        if (Plugin.Config.CustomCamera.Value)
            Object.Instantiate(AssetCollection.CustomCamera, mainCamera.transform.parent);

        // Create haptic feedback manager
        new GameObject("Haptic Manager").AddComponent<HapticManager>();

        // Create persistent data manager
        new GameObject("Data Manager").AddComponent<DataManager>();

        if (Plugin.Config.PlaytestRecording.Value)
            new GameObject("Playtest Recorder").AddComponent<PlaytestRecorder>();
    }

    internal static GameObject? SceneRoot(Scene scene, string name) =>
        scene.GetRootGameObjects().FirstOrDefault(root => root.name == name);

    /// <summary>
    /// The scene's own camera tagged MainCamera, preferring an enabled one
    /// </summary>
    private static Camera MainCameraIn(Scene scene)
    {
        var cameras = scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<Camera>(true))
            .Where(camera => camera.CompareTag("MainCamera"))
            .ToArray();

        return cameras.FirstOrDefault(camera => camera.isActiveAndEnabled) ?? cameras.FirstOrDefault() ?? Camera.main!;
    }

    /// <summary>
    /// <see cref="GameDirector"/> is always present in the `Main` scene, so we use it as a base entrypoint
    /// </summary>
    [HarmonyPatch(typeof(GameDirector), nameof(GameDirector.Start))]
    [HarmonyPostfix]
    private static void OnStartup(GameDirector __instance)
    {
        VRInputSystem.Instance.ActivateInput();

        if (RunManager.instance.levelCurrent == RunManager.instance.levelMainMenu ||
            RunManager.instance.levelCurrent == RunManager.instance.levelSplashScreen)
            OnStartupMainMenu();

        // We have to do some magic for the Lobby Menu level because of ✨late join✨
    }

    /// <summary>
    /// Special custom entrypoint since we might swap levels shortly after GameDirector startup (Late join)
    /// </summary>
    [HarmonyPatch(typeof(LobbyMenuOpen), nameof(LobbyMenuOpen.Awake))]
    [HarmonyPostfix]
    private static void OnStartLobbyMenu()
    {
        if (RunManager.instance.levelCurrent == RunManager.instance.levelLobbyMenu)
            OnStartupMainMenu();
    }

    /// <summary>
    /// Use the Truck Start Room module to detect if we are in the actual game
    /// </summary>
    [HarmonyPatch(typeof(StartRoom), nameof(StartRoom.Start))]
    [HarmonyPostfix]
    private static void OnStartTruck(StartRoom __instance)
    {
        // The menu levels also have the truck so we should just ignore them
        if (__instance.name is "Start Room - Main Menu(Clone)" or "Start Room - Lobby Menu(Clone)"
            or "Start Room - Splash Screen(Clone)")
            return;

        OnStartupInGame();
    }

    [HarmonyPatch(typeof(SplashScreen), nameof(SplashScreen.Start))]
    [HarmonyPostfix]
    private static void OnStartupSplashScreen()
    {
        UI.LoadingUI.instance.ResetPosition();
    }

    private static void OnStartupMainMenu()
    {
        HUDCanvas.instance.gameObject.AddComponent<MainMenu>();
        DataManager.instance.ResetData();
    }

    private static void OnStartupInGame()
    {
        GameDirector.instance.gameObject.AddComponent<VRSession>();
    }
}

[RepoXRPatch(RepoXRPatchTarget.Universal)]
internal static class UniversalEntrypoint
{
    private static bool hasShownErrorMessage;
    
    public static void OnSceneLoad(Scene scene, LoadSceneMode mode)
    {
        var active = SceneManager.GetActiveScene();
        Logger.LogDebug($"[Scene] {scene.name} loaded ({mode}), active scene is {active.name}");

        // R.E.P.O. 0.5 scene handoff: the previous scene stays loaded (and active) while this one starts. Its camera
        // is still tagged MainCamera, and much of RepoXR reads Camera.main in Awake/Start, so untag it.
        if (Entrypoint.SceneRoot(scene, "UI"))
            UntagOtherMainCameras(scene);

        // Objects created below land in the active scene. If that is the outgoing scene they would be unloaded
        // with it, so remember what was there and move anything new into the loaded scene afterwards.
        var before = active == scene ? null : new HashSet<GameObject>(active.GetRootGameObjects());

        try
        {
            if (Plugin.Flags.HasFlag(Flags.VR))
                Entrypoint.SetupDefaultSceneVR(scene);

            SetupDefaultSceneUniversal();
        }
        finally
        {
            if (before != null)
                foreach (var root in active.GetRootGameObjects().Where(root => !before.Contains(root)))
                    SceneManager.MoveGameObjectToScene(root, scene);
        }
    }

    private static void UntagOtherMainCameras(Scene scene)
    {
        for (var i = 0; i < SceneManager.sceneCount; i++)
        {
            var other = SceneManager.GetSceneAt(i);
            if (other == scene || !other.isLoaded)
                continue;

            foreach (var camera in other.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Camera>(true)))
                if (camera.CompareTag("MainCamera"))
                    camera.tag = "Untagged";
        }
    }

    /// <summary>
    /// The default setup for every scene (including for non-vr players)
    /// </summary>
    private static void SetupDefaultSceneUniversal()
    {
        new GameObject("RepoXR Network System").AddComponent<NetworkSystem>();

        ShowVRFailedWarning();

#if DEBUG
        ShowEarlyAccessWarning();
#endif
    }
    
    private static void ShowVRFailedWarning()
    {
        if (!Plugin.Flags.HasFlag(Flags.StartupFailed) ||
            hasShownErrorMessage || RunManager.instance.levelCurrent != RunManager.instance.levelMainMenu)
            return;

        hasShownErrorMessage = true;
        MenuManager.instance.PagePopUpScheduled("VR Startup Failed", Color.red,
            "RepoXR tried to launch the game in VR, however an error occured during initialization.\n\nYou will still be able to play the game and make use of this mod's features, however you will not be in VR.\n\nYou can disable VR in the settings if you want to suppress this error in the future.",
            "Alright fam",
            true);
    }

#if DEBUG
    private static bool earlyAccessWarningShown;

    private static void ShowEarlyAccessWarning()
    {
        if (earlyAccessWarningShown || !VRSession.InVR)
            return;

        earlyAccessWarningShown = true;
        MenuManager.instance.PagePopUpScheduled("VR Development Build", Color.red,
            "You are using a development build of RepoXR. This build is not finished and might contain bugs or other unforeseen \"features\".\n\nEnter with caution.",
            "Let me play!",
            true);
    }
#endif
}