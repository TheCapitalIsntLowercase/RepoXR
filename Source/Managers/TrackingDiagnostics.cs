using System.Linq;
using RepoXR.Input;
using RepoXR.Player.Camera;
using UnityEngine;
using UnityEngine.InputSystem;

namespace RepoXR.Managers;

/// <summary>
/// Logs which cameras render, which one is head tracked and what the tracking inputs report, once per second for
/// the first seconds of a level.
/// shortcut: temporary diagnostics for the R.E.P.O. 0.5 head tracking port, remove once tracking is verified.
/// </summary>
public class TrackingDiagnostics : MonoBehaviour
{
    private float elapsed;
    private float nextLog;

    private void Update()
    {
        elapsed += Time.unscaledDeltaTime;
        if (elapsed > 15)
        {
            Destroy(this);
            return;
        }

        if (elapsed < nextLog)
            return;

        nextLog = elapsed + 1;

        Logger.LogInfo($"[Diag] t={elapsed:F0}s head local rot={TrackingInput.Instance.HeadTransform.localEulerAngles} pos={TrackingInput.Instance.HeadTransform.localPosition}");

        foreach (var camera in Camera.allCameras)
            Logger.LogInfo($"[Diag]  cam {Path(camera.transform)} scene={camera.gameObject.scene.name} tag={camera.tag} depth={camera.depth} rt={(camera.targetTexture ? camera.targetTexture.name : "none")} eye={camera.stereoTargetEye} localRot={camera.transform.localEulerAngles} worldRot={camera.transform.eulerAngles}");

        foreach (var tracker in FindObjectsByType<VRCameraTracker>(FindObjectsSortMode.None))
            Logger.LogInfo($"[Diag]  tracker on {Path(tracker.transform)} enabled={tracker.isActiveAndEnabled} pos={Describe(tracker.positionInput.action)} rot={Describe(tracker.rotationInput.action)} state={Describe(tracker.trackingStateInput.action)}");

        if (VRCameraAim.instance is { } aim)
            Logger.LogInfo($"[Diag]  aim on {Path(aim.transform)} reads {Path(aim.GetComponentInChildren<Camera>().transform)} localRot={aim.transform.localEulerAngles}");
    }

    private static string Describe(InputAction? action) => action == null
        ? "null"
        : $"'{action.name}' enabled={action.enabled} controls={action.controls.Count} [{string.Join(",", action.bindings.Select(b => b.effectivePath))}]";

    private static string Path(Transform t) => t.parent ? $"{Path(t.parent)}/{t.name}" : t.name;
}
