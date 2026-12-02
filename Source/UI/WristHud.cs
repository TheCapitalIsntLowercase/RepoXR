using RepoXR.Assets;
using RepoXR.Managers;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace RepoXR.UI;

/// <summary>
/// Moves the info HUD (health, energy, haul, goal, upgrades, level) to one of three places (Config.HUDMode):
/// - Terminal: a wrist computer strapped to the off-hand arm; the HUD is on its screen with the live map behind it
/// - Wrist: a flat panel above the off-hand arm that turns to face the eyes
/// - Belt: the original waist-level plane
///
/// The semibot arm is a cone, 70.5 mm in radius at the shoulder and 13.4 mm at the hand; detached arms are the same
/// cone at 30% scale. The terminal keeps its real size in both modes and rests on two straps that are generated to
/// hug the cone exactly where they sit. It rolls with the controller like a real wrist device, so turning the wrist
/// brings the screen into view.
/// </summary>
public class WristHud : MonoBehaviour
{
    // Arm cone from arm_L/arm_R, in arm-local units: radius at the shoulder end and radius lost per unit of length
    private const float ArmRootRadius = 0.0705f;
    private const float ArmTaper = 0.10918f;

    // Terminal device (Blender/wrist_terminal.py): origin under the saddle, +Y out of the screen, +Z towards the
    // elbow, straps under the saddle lugs. World sizes in metres.
    private const float StrapOffset = 0.030f;
    private const float StrapWidth = 0.014f;
    private const float StrapThickness = 0.003f;
    private const float StrapClearance = 0.0005f;
    private const float ScreenSize = 0.046f;
    // HUD text is sized for a 600 x 400 panel; a 320 unit screen makes it about 6 mm tall, readable at arm's length
    private static readonly Vector2 CanvasSize = new(320, 320);
    private static readonly Color StrapColor = new(0.30f, 0.17f, 0.09f);
    private static readonly Color BuckleColor = new(0.55f, 0.52f, 0.47f);

    // Device centre along the arm, arm-local units from the shoulder end. Attached: 16 cm behind the hand anchor
    // (0.582), on the forearm with a gap to the flashlight held in that hand. Detached: the stub's thick back end, so
    // the device covers the back half of the floating hand.
    private const float AttachedCentre = 0.42f;
    private const float DetachedCentre = 0.13f;

    // Screen tilt from the back of the wrist towards the thumb, so a half-turned wrist already faces the eyes
    private const float ScreenTiltToThumb = 35f;

    // Look hysteresis so the screen and map do not flicker at the edge
    private const float LookEnter = 25f;
    private const float LookExit = 35f;

    // Panel mode: 600x400 canvas -> 15 x 10 cm, floating just above the arm, always facing the eyes
    private const float PanelScale = 0.00025f;
    private const float PanelLift = 0.05f;

    /// <summary>
    /// Direction the terminal screen faces, in controller (aim pose) space: back of the wrist (-X on the left hand,
    /// +X on the right) tilted towards the thumb (+Y)
    /// </summary>
    public static Vector3 ScreenNormalLocal(bool left)
    {
        var t = ScreenTiltToThumb * Mathf.Deg2Rad;
        return new Vector3((left ? -1 : 1) * Mathf.Cos(t), Mathf.Sin(t), 0);
    }

    private static float ArmRadius(float z) => ArmRootRadius - ArmTaper * z;

    /// <summary>
    /// The terminal screen is showing the map tool's display (the map tool must keep its render texture alive)
    /// </summary>
    public static bool ShowingMap { get; private set; }

    private bool looking;

    private CanvasGroup group;
    private RectMask2D mask;
    private Transform head;
    private RectTransform rect;

    private GameObject? terminal;
    private Transform? screen;
    private MeshRenderer? mapScreen;
    private Material? mapScreenIdle;
    private bool mapOwned;

    private readonly MeshFilter?[] straps = new MeshFilter?[2];
    private readonly Transform?[] buckles = new Transform?[2];
    private Material? strapMaterial, buckleMaterial;
    private float builtScale, builtCentre;

    private Transform? arm;
    private Transform? controller;
    private bool leftArm;
    private Vector3 canvasUp = Vector3.right;

    private Transform beltParent;
    private Vector3 beltPosition;
    private Quaternion beltRotation;
    private Vector3 beltScale;
    private Vector2 beltSize;

    private static Config.HUDModeOption Mode => Plugin.Config.HUDMode.Value;
    private bool TerminalMode => Mode == Config.HUDModeOption.Terminal && terminal && screen;

    private void Awake()
    {
        rect = (RectTransform)transform;
        group = gameObject.AddComponent<CanvasGroup>();
        group.interactable = false;
        group.blocksRaycasts = false;
        // Keep HUD elements that slide in and out inside the screen glass
        mask = gameObject.AddComponent<RectMask2D>();
        mask.enabled = false;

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

            foreach (var r in terminal.GetComponentsInChildren<Renderer>())
                r.shadowCastingMode = ShadowCastingMode.Off;

            if (mapScreen)
                mapScreenIdle = mapScreen!.sharedMaterial;

            CreateStraps(terminal.GetComponentInChildren<MeshRenderer>().sharedMaterial);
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

        foreach (var strap in straps)
            if (strap)
                Destroy(strap!.gameObject);

        foreach (var buckle in buckles)
            if (buckle)
                Destroy(buckle!.gameObject);
    }

    private void OnSettingChanged(object sender, System.EventArgs e) => Apply();

    // The rig disables this HUD together with the arms (camera overrides, death); the terminal and straps go with it.
    // Only renderers are switched: the HUD itself sits on the terminal's screen and must stay active to come back.
    private void OnEnable() => SetDeviceVisible(TerminalMode);

    private void OnDisable()
    {
        SetDeviceVisible(false);
        SetMap(false);
        looking = false;
    }

    private void SetDeviceVisible(bool visible)
    {
        if (terminal)
            foreach (var r in terminal!.GetComponentsInChildren<Renderer>(true))
                r.enabled = visible;
        SetStrapsActive(visible);
    }

    /// <summary>
    /// HUD element positions (SemiUI keeps each element at the local position it had when placed, so a new screen
    /// size needs new positions): the terminal's square screen, or GameHud's panel/belt layout
    /// </summary>
    private static void Layout(bool terminal)
    {
        Place(HealthUI.instance, terminal ? new Vector2(14, -14) : new Vector2(30, 0));
        Place(EnergyUI.instance, terminal ? new Vector2(14, -58) : new Vector2(30, -30));
        Place(HaulUI.instance, terminal ? new Vector2(-70, -14) : Vector2.zero);
        Place(GoalUI.instance, terminal ? new Vector2(-70, -58) : new Vector2(0, -30));
    }

    private static void Place(SemiUI? ui, Vector2 position)
    {
        if (ui)
            ui!.SetUIAnchoredPosition(position);
    }

    private void Apply()
    {
        SetMap(false);
        looking = false;

        var terminalMode = TerminalMode;
        if (terminal)
            terminal!.SetActive(terminalMode);
        SetStrapsActive(terminalMode);
        mask.enabled = terminalMode;

        if (Mode == Config.HUDModeOption.Belt)
        {
            arm = null;
            transform.SetParent(beltParent, false);
            transform.localPosition = beltPosition;
            transform.localRotation = beltRotation;
            transform.localScale = beltScale;
            rect.sizeDelta = beltSize;
            group.alpha = 1;
            Layout(false);
            return;
        }

        var rig = VRSession.Instance.Player.Rig;
        leftArm = !VRSession.IsLeftHanded;
        arm = leftArm ? rig.leftArm : rig.rightArm;
        controller = leftArm ? rig.leftArmTarget : rig.rightArmTarget;
        builtScale = -1; // straps and device are placed on the next LateUpdate

        if (terminalMode)
        {
            terminal!.transform.SetParent(arm, false);
            foreach (var strap in straps)
                strap!.transform.SetParent(arm, false);
            foreach (var buckle in buckles)
                buckle!.SetParent(arm, false);

            transform.SetParent(screen!, false);
            transform.localPosition = Vector3.up * 0.0005f;
            transform.localScale = Vector3.one * (ScreenSize / CanvasSize.x);
            rect.sizeDelta = CanvasSize;
            SnapCanvas(force: true);
            Layout(true);
            return;
        }

        transform.SetParent(arm, false);
        rect.sizeDelta = beltSize;
        Layout(false);
    }

    private void LateUpdate()
    {
        if (Mode == Config.HUDModeOption.Belt || !head || !arm)
            return;

        // Arm scale (0.3 when detached) and mount point; both change when the arms are detached or attached
        var scale = Mathf.Max(arm!.localScale.x, 0.01f);
        var centre = Plugin.Config.DetachedArms.Value ? DetachedCentre : AttachedCentre;

        if (TerminalMode)
        {
            if (!Mathf.Approximately(scale, builtScale) || !Mathf.Approximately(centre, builtCentre))
            {
                BuildStraps(scale, centre);
                builtScale = scale;
                builtCentre = centre;
            }

            PlaceDevice(scale, centre);
            SnapCanvas(force: false);
        }
        else
        {
            transform.localPosition = new Vector3(0, PanelLift / scale, centre);
            transform.localScale = Vector3.one * (PanelScale / scale);
            transform.rotation = Quaternion.LookRotation(transform.position - head.position, head.up);
        }

        // Light up and show the map while the HUD is being looked at
        var toHud = transform.position - head.position;
        var angle = Vector3.Angle(head.forward, toHud);
        var wasLooking = looking;
        looking = toHud.magnitude < 0.9f && angle < (looking ? LookExit : LookEnter);

        if (looking && !wasLooking)
            PlaytestRecorder.Instance?.Capture("wrist");

        group.alpha = Mathf.MoveTowards(group.alpha, looking ? 1 : 0.35f, Time.deltaTime * 5);

        if (looking != wasLooking)
            SetMap(Plugin.Config.WristMap.Value && looking && CanShowMap() && TerminalMode);
    }

    /// <summary>
    /// Rest the device on the two straps, on the side of the arm the screen faces (back of the wrist, rolled with
    /// the controller), tilted along the cone's slope. Everything is in arm-local units.
    /// </summary>
    private void PlaceDevice(float scale, float centre)
    {
        // Screen direction around the arm, from the controller's roll
        var normal = controller ? arm!.InverseTransformDirection(controller!.rotation * ScreenNormalLocal(leftArm)) : Vector3.up;
        normal.z = 0;
        normal = normal.sqrMagnitude > 1e-6f ? normal.normalized : Vector3.up;

        var offset = StrapOffset / scale;
        var lift = (StrapClearance + StrapThickness) / scale;
        var back = normal * (ArmRadius(centre - offset) + lift) + Vector3.forward * (centre - offset);
        var front = normal * (ArmRadius(centre + offset) + lift) + Vector3.forward * (centre + offset);
        var towardsHand = (front - back).normalized;
        var up = Vector3.ProjectOnPlane(normal, towardsHand).normalized;

        var device = terminal!.transform;
        device.localPosition = (back + front) * 0.5f;
        device.localRotation = Quaternion.LookRotation(-towardsHand, up);
        device.localScale = Vector3.one / scale;

        // Buckles under the straps, opposite the device
        for (var i = 0; i < 2; i++)
        {
            var z = centre + (i == 0 ? -offset : offset);
            var buckle = buckles[i]!;
            buckle.localPosition = -normal * (ArmRadius(z) + lift + 0.0015f / scale) + Vector3.forward * z;
            buckle.localRotation = Quaternion.LookRotation(Vector3.forward, -normal);
            buckle.localScale = new Vector3(0.009f, 0.003f, 0.012f) / scale;
        }
    }

    private void CreateStraps(Material deviceMaterial)
    {
        strapMaterial = new Material(deviceMaterial);
        strapMaterial.SetTexture("_AlbedoTexture", Texture2D.whiteTexture);
        strapMaterial.SetColor("_AlbedoColor", StrapColor);

        buckleMaterial = new Material(strapMaterial);
        buckleMaterial.SetColor("_AlbedoColor", BuckleColor);
        buckleMaterial.SetFloat("_Metallic", 0.6f);

        for (var i = 0; i < 2; i++)
        {
            var strap = new GameObject($"Wrist Terminal Strap {i}");
            straps[i] = strap.AddComponent<MeshFilter>();
            var renderer = strap.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = strapMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;

            var buckle = GameObject.CreatePrimitive(PrimitiveType.Cube);
            buckle.name = $"Wrist Terminal Buckle {i}";
            DestroyImmediate(buckle.GetComponent<Collider>());
            var buckleRenderer = buckle.GetComponent<MeshRenderer>();
            buckleRenderer.sharedMaterial = buckleMaterial;
            buckleRenderer.shadowCastingMode = ShadowCastingMode.Off;
            buckles[i] = buckle.transform;
        }
    }

    private void SetStrapsActive(bool active)
    {
        foreach (var strap in straps)
            if (strap)
                strap!.gameObject.SetActive(active);
        foreach (var buckle in buckles)
            if (buckle)
                buckle!.gameObject.SetActive(active);
    }

    private void BuildStraps(float scale, float centre)
    {
        var layer = arm!.GetComponentInChildren<MeshRenderer>().gameObject.layer;
        terminal!.SetLayerRecursively(layer);

        for (var i = 0; i < 2; i++)
        {
            var z = centre + (i == 0 ? -1 : 1) * StrapOffset / scale;
            var filter = straps[i]!;
            if (filter.sharedMesh)
                Destroy(filter.sharedMesh);
            filter.sharedMesh = BuildStrapMesh(z, scale);
            filter.gameObject.layer = layer;
            buckles[i]!.gameObject.layer = layer;
        }
    }

    /// <summary>
    /// A band around the arm cone at <paramref name="zCentre"/> (arm-local), its inner surface following the cone's
    /// taper with a small clearance, so it fits like a tightened strap
    /// </summary>
    private static Mesh BuildStrapMesh(float zCentre, float scale)
    {
        const int segments = 32;
        var halfWidth = StrapWidth * 0.5f / scale;
        var clearance = StrapClearance / scale;
        var thickness = StrapThickness / scale;

        var z = new[] { zCentre - halfWidth, zCentre + halfWidth };
        var inner = new[] { ArmRadius(z[0]) + clearance, ArmRadius(z[1]) + clearance };

        // Four surfaces with their own vertices for hard edges: outer, inner, back rim, front rim
        var vertices = new Vector3[4 * 2 * (segments + 1)];
        var uvs = new Vector2[vertices.Length];
        var triangles = new int[4 * segments * 6];
        var v = 0;
        var t = 0;

        for (var surface = 0; surface < 4; surface++)
        {
            var start = v;
            for (var s = 0; s <= segments; s++)
            {
                var a = s * Mathf.PI * 2 / segments;
                var dir = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0);
                for (var k = 0; k < 2; k++)
                {
                    vertices[v] = surface switch
                    {
                        0 => dir * (inner[k] + thickness) + Vector3.forward * z[k], // outer, back to front
                        1 => dir * inner[k] + Vector3.forward * z[k], // inner, back to front
                        2 => dir * (inner[0] + thickness * k) + Vector3.forward * z[0], // back rim, in to out
                        _ => dir * (inner[1] + thickness * k) + Vector3.forward * z[1] // front rim, in to out
                    };
                    uvs[v] = new Vector2((float)s / segments, k);
                    v++;
                }
            }

            for (var s = 0; s < segments; s++)
            {
                var a0 = start + s * 2;
                var b0 = a0 + 1;
                var a1 = a0 + 2;
                var b1 = a0 + 3;

                // Front face = Cross(p1 - p0, p2 - p0): outward for the outer surface, inward for the inner one,
                // -Z for the back rim, +Z for the front rim
                var flip = surface is 1 or 3;
                triangles[t++] = a0;
                triangles[t++] = flip ? b1 : a1;
                triangles[t++] = flip ? a1 : b1;
                triangles[t++] = a0;
                triangles[t++] = flip ? b0 : b1;
                triangles[t++] = flip ? b1 : b0;
            }
        }

        var mesh = new Mesh { name = "Wrist Terminal Strap", vertices = vertices, uv = uvs, triangles = triangles };
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    /// <summary>
    /// Keep the HUD upright for the viewer by turning it in 90 degree steps on the (square) screen
    /// </summary>
    private void SnapCanvas(bool force)
    {
        if (!screen)
            return;

        var viewUp = screen!.InverseTransformDirection(head.up);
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

    internal bool Looking => looking;

    internal static bool CanShowMap()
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

            mapScreen!.sharedMaterial = MapToolController.instance.DisplayMaterial;
            ShowingMap = true;
            return;
        }

        ShowingMap = false;

        if (mapOwned && Map.Instance && MapToolController.instance && !MapToolController.instance.Active)
            Map.Instance.ActiveSet(false);

        mapOwned = false;
        mapScreen!.sharedMaterial = mapScreenIdle;
    }
}
