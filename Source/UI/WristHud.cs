using RepoXR.Assets;
using RepoXR.Managers;
using UnityEngine;

namespace RepoXR.UI;

/// <summary>
/// Moves the info HUD (health, energy, haul, goal, upgrades, level) between the off-hand wrist and the original
/// waist-level plane. On the wrist it is shown on the screen of the wrist terminal model (when the asset bundle has
/// it) and lights up when the wrist is turned towards the eyes.
/// </summary>
public class WristHud : MonoBehaviour
{
    // Wrist terminal model axes (Unity, from Blender/wrist_terminal.py): -Z towards the hand, +Y out of the wrist,
    // ScreenAnchor at the screen centre. The screen is 90 mm along the forearm.
    private const float ScreenWidth = 0.088f;
    private static readonly Vector2 CanvasSize = new(600, 400);

    // shortcut: placement tuned without a headset (wrist ~13 cm behind the grip, screen facing up-and-out);
    // expose offsets in the settings if testers need it
    private static readonly Vector3 WristOffset = new(0, -0.01f, -0.13f);

    // Fallback when the bundle has no wrist terminal: bare canvas on the back of the wrist
    private const float BareScale = 0.0003f;
    private static readonly Vector3 BarePosition = new(0, 0.03f, -0.1f);

    private CanvasGroup group;
    private Transform head;
    private RectTransform rect;
    private GameObject? terminal;
    private Transform? screen;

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
        }

        Plugin.Config.HUDMode.SettingChanged += OnSettingChanged;
        Plugin.Config.LeftHandDominant.SettingChanged += OnSettingChanged;
        Apply();
    }

    private void OnDestroy()
    {
        Plugin.Config.HUDMode.SettingChanged -= OnSettingChanged;
        Plugin.Config.LeftHandDominant.SettingChanged -= OnSettingChanged;

        if (terminal)
            Destroy(terminal);
    }

    private void OnSettingChanged(object sender, System.EventArgs e) => Apply();

    private void Apply()
    {
        var wrist = Plugin.Config.HUDMode.Value == Config.HUDModeOption.Wrist;

        if (terminal)
            terminal.SetActive(wrist);

        if (!wrist)
        {
            transform.SetParent(beltParent, false);
            transform.localPosition = beltPosition;
            transform.localRotation = beltRotation;
            transform.localScale = beltScale;
            rect.sizeDelta = beltSize;
            group.alpha = 1;
            return;
        }

        var rig = VRSession.Instance.Player.Rig;
        var leftWrist = !VRSession.IsLeftHanded;
        var hand = leftWrist ? rig.leftHandAnchor : rig.rightHandAnchor;

        if (terminal && screen)
        {
            // Model forward (+Z) points to the elbow; its top faces up and away from the body (outside of the wrist)
            terminal.transform.SetParent(hand, false);
            terminal.transform.localPosition = WristOffset;
            terminal.transform.localRotation =
                Quaternion.LookRotation(Vector3.back, new Vector3(leftWrist ? -1 : 1, 1, 0).normalized);

            // Text reads along the forearm when the arm is raised across the chest (towards the hand on the left
            // wrist, towards the elbow on the right). A canvas is read looking along its forward.
            // Use the model root's axes: FBX empties can import with an extra rotation
            var normal = terminal.transform.up;
            var right = leftWrist ? -terminal.transform.forward : terminal.transform.forward;
            transform.SetParent(screen, false);
            transform.position = screen.position + normal * 0.0004f;
            // up = forward x right gives a rotation whose right axis is exactly `right`
            transform.rotation = Quaternion.LookRotation(-normal, Vector3.Cross(-normal, right));
            rect.sizeDelta = CanvasSize;
            transform.localScale = Vector3.one * (ScreenWidth / CanvasSize.x);
            return;
        }

        transform.SetParent(hand, false);
        transform.localPosition = BarePosition;
        transform.localRotation = Quaternion.LookRotation(Vector3.down, leftWrist ? Vector3.left : Vector3.right);
        transform.localScale = Vector3.one * BareScale;
    }

    private void LateUpdate()
    {
        if (Plugin.Config.HUDMode.Value != Config.HUDModeOption.Wrist || !head)
            return;

        // The readable side faces -forward; light up when that side points at the eyes
        var toHead = (head.position - transform.position).normalized;
        var facing = Vector3.Dot(-transform.forward, toHead);

        group.alpha = Mathf.MoveTowards(group.alpha, Mathf.Lerp(0.15f, 1f, Mathf.InverseLerp(0.3f, 0.7f, facing)),
            Time.deltaTime * 6);
    }
}
