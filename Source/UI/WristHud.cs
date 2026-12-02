using RepoXR.Assets;
using RepoXR.Managers;
using UnityEngine;

namespace RepoXR.UI;

/// <summary>
/// Moves the info HUD (health, energy, haul, goal, upgrades, level) between the off-hand wrist terminal and the
/// original waist-level plane.
///
/// Semibot arms are one rigid peg from shoulder to hand with no wrist joint, so the terminal is mounted on the peg
/// behind the hand and swivels around the peg to face the eyes; the HUD on its screen snaps upright in 90 degree
/// steps. Looking at the terminal lights it up and shows the live level map.
/// </summary>
public class WristHud : MonoBehaviour
{
    // Wrist terminal model axes (Unity, from Blender/wrist_terminal.py): +Z towards the elbow, +Y out of the screen,
    // ScreenAnchor at the screen centre. The screen glass is 64 x 74 mm.
    private const float ScreenSize = 0.060f;
    private static readonly Vector2 CanvasSize = new(500, 500);

    // shortcut: tuned without a headset; distance from the hand end of the arm peg and model scale.
    // Expose in the settings if testers need it.
    private const float DistanceFromHand = 0.13f;

    // Terminal cuff inner radius in the model (metres); the model is scaled so the cuff wraps the arm peg
    private const float CuffRadius = 0.046f;

    // Look hysteresis so the screen and map do not flicker at the edge
    private const float LookEnter = 25f;
    private const float LookExit = 35f;

    // Panel mode: 600x400 canvas -> 15 x 10 cm, floating just above the arm, always facing the eyes
    private const float PanelScale = 0.00025f;
    private const float PanelLift = 0.05f;

    private bool looking;

    private CanvasGroup group;
    private Transform head;
    private RectTransform rect;
    private GameObject? terminal;
    private Transform? screen;
    private MeshRenderer? mapScreen;
    private Material? mapScreenIdle;
    private bool mapOwned;

    private Transform? arm;
    private Vector3 canvasUp = Vector3.right;

    private Transform beltParent;
    private Vector3 beltPosition;
    private Quaternion beltRotation;
    private Vector3 beltScale;
    private Vector2 beltSize;

    private void Awake()
    {
        rect = (RectTransform)transform;
        group = gameObject.AddComponent<CanvasGroup>();
        group.interactable = false;
        group.blocksRaycasts = false;

        beltParent = transform.parent;
        beltPosition = transform.localPosition;
        beltRotation = transform.localRotation;
        beltScale = transform.localScale;
        beltSize = rect.sizeDelta;

        head = CameraUtils.Instance.MainCamera.transform;

        if (AssetCollection.WristTerminal)
        {
            terminal = Instantiate(AssetCollection.WristTerminal);
            terminal.name = "Wrist Terminal";
            foreach (var t in terminal.GetComponentsInChildren<Transform>())
                if (t.name == "ScreenAnchor")
                    screen = t;
                else if (t.name == "MapScreen")
                    mapScreen = t.GetComponent<MeshRenderer>();

            if (mapScreen)
                mapScreenIdle = mapScreen.sharedMaterial;
        }

        Plugin.Config.HUDMode.SettingChanged += OnSettingChanged;
        Plugin.Config.LeftHandDominant.SettingChanged += OnSettingChanged;
        Apply();
    }

    private void OnDestroy()
    {
        Plugin.Config.HUDMode.SettingChanged -= OnSettingChanged;
        Plugin.Config.LeftHandDominant.SettingChanged -= OnSettingChanged;

        SetMap(false);

        if (terminal)
            Destroy(terminal);
    }

    private void OnSettingChanged(object sender, System.EventArgs e) => Apply();

    private void Apply()
    {
        var mode = Plugin.Config.HUDMode.Value;
        var useTerminal = mode == Config.HUDModeOption.Terminal && terminal && screen;

        if (terminal)
            terminal.SetActive(useTerminal);

        if (mode == Config.HUDModeOption.Belt)
        {
            SetMap(false);
            arm = null;
            transform.SetParent(beltParent, false);
            transform.localPosition = beltPosition;
            transform.localRotation = beltRotation;
            transform.localScale = beltScale;
            rect.sizeDelta = beltSize;
            group.alpha = 1;
            return;
        }

        SetMap(false);
        looking = false;

        var rig = VRSession.Instance.Player.Rig;
        var left = !VRSession.IsLeftHanded;
        arm = left ? rig.leftArm : rig.rightArm;
        var handZ = (left ? rig.leftHandAnchor : rig.rightHandAnchor).localPosition.z;

        if (useTerminal)
        {
            // Size the cuff to the arm peg (semibot arms are much thicker than a human wrist)
            var armMesh = left ? rig.leftArmMesh : rig.rightArmMesh;
            var armRadius = armMesh.GetComponent<MeshFilter>().sharedMesh.bounds.extents.y *
                            armMesh.transform.lossyScale.y / arm.lossyScale.y;
            terminal!.transform.SetParent(arm, false);
            terminal.transform.localPosition = Vector3.forward * Mathf.Max(0.05f, handZ - DistanceFromHand);
            terminal.transform.localRotation = Quaternion.LookRotation(Vector3.back, Vector3.up);
            terminal.transform.localScale = Vector3.one * Mathf.Clamp(armRadius * 1.1f / CuffRadius, 0.6f, 2f);

            transform.SetParent(screen!, false);
            transform.localPosition = Vector3.up * 0.0005f;
            rect.sizeDelta = CanvasSize;
            transform.localScale = Vector3.one * (ScreenSize / CanvasSize.x);
            SnapCanvas(force: true);
            return;
        }

        transform.SetParent(arm, false);
        transform.localPosition = new Vector3(0, PanelLift, Mathf.Max(0.05f, handZ - DistanceFromHand));
        rect.sizeDelta = beltSize;
        transform.localScale = Vector3.one * PanelScale;
    }

    private void LateUpdate()
    {
        if (Plugin.Config.HUDMode.Value == Config.HUDModeOption.Belt || !head || !arm)
            return;

        if (Plugin.Config.HUDMode.Value == Config.HUDModeOption.Terminal && terminal && screen)
        {
            // Swivel around the arm peg so the screen faces the eyes
            var axis = arm.forward;
            var toHead = Vector3.ProjectOnPlane(head.position - terminal.transform.position, axis);
            if (toHead.sqrMagnitude > 0.0001f)
            {
                var target = Quaternion.LookRotation(-axis, toHead.normalized);
                terminal.transform.rotation = Quaternion.Slerp(terminal.transform.rotation, target, 12 * Time.deltaTime);
            }

            SnapCanvas(force: false);
        }
        else
        {
            transform.rotation = Quaternion.LookRotation(transform.position - head.position, head.up);
        }

        // Light up and show the map while the terminal is being looked at
        var toTerminal = transform.position - head.position;
        var angle = Vector3.Angle(head.forward, toTerminal);
        var wasLooking = looking;
        looking = toTerminal.magnitude < 0.9f && angle < (looking ? LookExit : LookEnter);

        if (looking && !wasLooking)
            PlaytestRecorder.Instance?.Capture("wrist");

        group.alpha = Mathf.MoveTowards(group.alpha, looking ? 1 : 0.35f, Time.deltaTime * 5);

        if (looking != wasLooking)
            SetMap(Plugin.Config.WristMap.Value && looking && CanShowMap() &&
                   Plugin.Config.HUDMode.Value == Config.HUDModeOption.Terminal);
    }

    /// <summary>
    /// Keep the HUD upright for the viewer by turning it in 90 degree steps on the (square) screen
    /// </summary>
    private void SnapCanvas(bool force)
    {
        if (!screen)
            return;

        var viewUp = screen.InverseTransformDirection(head.up);
        viewUp.y = 0;

        var best = canvasUp;
        var bestDot = force ? float.MinValue : Vector3.Dot(canvasUp, viewUp) + 0.25f; // hysteresis
        foreach (var candidate in new[] { Vector3.right, Vector3.left, Vector3.forward, Vector3.back })
        {
            var dot = Vector3.Dot(candidate, viewUp);
            if (dot > bestDot)
            {
                best = candidate;
                bestDot = dot;
            }
        }

        canvasUp = best;
        // A canvas is read looking along its forward, i.e. into the screen (-Y)
        transform.localRotation = Quaternion.LookRotation(Vector3.down, canvasUp);
    }

    private static bool CanShowMap()
    {
        var player = PlayerController.instance ? PlayerController.instance.playerAvatarScript : null;
        return Map.Instance && MapToolController.instance && player && !player.isDisabled && !SemiFunc.MenuLevel();
    }

    /// <summary>
    /// Show the map tool's display (the map camera feed) on the terminal screen. The map is only switched on and off
    /// here when the map tool itself is not in use, so taking out the map tool keeps working as before.
    /// </summary>
    private void SetMap(bool show)
    {
        if (!mapScreen)
            return;

        if (show)
        {
            if (!MapToolController.instance.Active && !Map.Instance.Active)
            {
                Map.Instance.ActiveSet(true);
                mapOwned = true;
            }

            mapScreen.sharedMaterial = MapToolController.instance.DisplayMaterial;
            return;
        }

        if (mapOwned && Map.Instance && MapToolController.instance && !MapToolController.instance.Active)
            Map.Instance.ActiveSet(false);

        mapOwned = false;
        mapScreen.sharedMaterial = mapScreenIdle;
    }
}
