using RepoXR.Assets;
using RepoXR.Player;
using RepoXR.UI;
using UnityEngine;
using UnityEngine.InputSystem.UI;

namespace RepoXR.Managers;

public class VRSession : MonoBehaviour
{
    public static VRSession Instance { get; private set; }

    /// <summary>
    /// Whether the game has VR enabled. This field will only be populated after RepoXR has loaded.
    /// </summary>
    public static bool InVR => Plugin.Flags.HasFlag(Flags.VR);

    /// <summary>
    /// Whether the player is using their left hand as dominant hand
    /// </summary>
    public static bool IsLeftHanded => Plugin.Config.LeftHandDominant.Value;

    public Camera MainCamera { get; private set; }
    public VRPlayer Player { get; private set; }
    public GameHud HUD { get; private set; }
    public FocusSphere FocusSphere { get; private set; }

    private Camera? topCamera;

    private void Awake()
    {
        Instance = this;
        
        if (InVR)
            InitializeVRSession();
    }

    private void OnDestroy()
    {
        Instance = null!;
        Application.onBeforeRender -= KeepTopCameraOff;
    }

    // The game switches all of its cameras back on after resizing its render texture or a camera freeze
    private void KeepTopCameraOff()
    {
        if (topCamera)
            topCamera!.enabled = false;
    }

    private void InitializeVRSession()
    {
        // Disable base UI input system
        Utils.DisableGameUIInput();

        MainCamera = CameraUtils.Instance.MainCamera;
        MainCamera.targetTexture = null;
        MainCamera.depth = 0;
        
        // The "on top" camera draws held items, the arms, the flashlight and the wrist HUD again after clearing depth.
        // In VR that shows them through walls and costs a second deferred pass per eye (2-3 ms of GPU time), so draw
        // its layers in the main pass instead. The camera object stays: game code looks it up by name.
        topCamera = MainCamera.transform.Find("Camera Top").GetComponent<Camera>();
        topCamera.depth = 1;
        topCamera.targetTexture = null;
        MainCamera.cullingMask |= topCamera.cullingMask;
        topCamera.enabled = false;
        Application.onBeforeRender += KeepTopCameraOff;
        
        // Initialize VR Player
        Player = PlayerController.instance.gameObject.AddComponent<VRPlayer>();
        
        // Initialize VR HUD
        HUD = global::HUD.instance.gameObject.AddComponent<GameHud>();
        
        // Initialize Handheld Map (if it wasn't created yet)
        VRMapTool.Create();

        // Initialize Focus Sphere
        FocusSphere = Instantiate(AssetCollection.FocusSphere, MainCamera.transform.parent).GetComponent<FocusSphere>();
    }
}