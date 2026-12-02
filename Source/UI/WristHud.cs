using RepoXR.Managers;
using UnityEngine;

namespace RepoXR.UI;

/// <summary>
/// Moves the info HUD (health, energy, haul, goal, upgrades, level) between the off-hand wrist and the original
/// waist-level plane. On the wrist it fades in when the wrist is turned towards the eyes, like checking a watch.
/// </summary>
public class WristHud : MonoBehaviour
{
    // 600x200 canvas units -> 15 x 5 cm on the wrist
    private const float WristScale = 0.00025f;

    // shortcut: fixed placement on the back of the wrist, tuned without a headset; expose offsets if testers need it
    private static readonly Vector3 WristPosition = new(0, 0.03f, -0.1f);

    private CanvasGroup group;
    private Transform head;
    private Transform beltParent;
    private Vector3 beltPosition;
    private Quaternion beltRotation;
    private Vector3 beltScale;

    private void Awake()
    {
        group = gameObject.AddComponent<CanvasGroup>();
        group.interactable = false;
        group.blocksRaycasts = false;

        beltParent = transform.parent;
        beltPosition = transform.localPosition;
        beltRotation = transform.localRotation;
        beltScale = transform.localScale;

        head = CameraUtils.Instance.MainCamera.transform;

        Plugin.Config.HUDMode.SettingChanged += OnSettingChanged;
        Plugin.Config.LeftHandDominant.SettingChanged += OnSettingChanged;
        Apply();
    }

    private void OnDestroy()
    {
        Plugin.Config.HUDMode.SettingChanged -= OnSettingChanged;
        Plugin.Config.LeftHandDominant.SettingChanged -= OnSettingChanged;
    }

    private void OnSettingChanged(object sender, System.EventArgs e) => Apply();

    private void Apply()
    {
        if (Plugin.Config.HUDMode.Value != Config.HUDModeOption.Wrist)
        {
            transform.SetParent(beltParent, false);
            transform.localPosition = beltPosition;
            transform.localRotation = beltRotation;
            transform.localScale = beltScale;
            group.alpha = 1;
            return;
        }

        var rig = VRSession.Instance.Player.Rig;
        var leftWrist = !VRSession.IsLeftHanded;

        transform.SetParent(leftWrist ? rig.leftHandAnchor : rig.rightHandAnchor, false);
        transform.localPosition = WristPosition;
        // Face up out of the back of the hand; text runs along the forearm when it is held across the chest
        transform.localRotation = Quaternion.LookRotation(Vector3.down, leftWrist ? Vector3.left : Vector3.right);
        transform.localScale = Vector3.one * WristScale;
    }

    private void LateUpdate()
    {
        if (Plugin.Config.HUDMode.Value != Config.HUDModeOption.Wrist || !head)
            return;

        // The readable side faces -forward; show when that side points at the eyes
        var toHead = (head.position - transform.position).normalized;
        var facing = Vector3.Dot(-transform.forward, toHead);

        group.alpha = Mathf.MoveTowards(group.alpha, Mathf.InverseLerp(0.4f, 0.75f, facing), Time.deltaTime * 6);
    }
}
