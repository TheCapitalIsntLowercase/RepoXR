using UnityEngine;
using UnityEngine.XR;

namespace RepoXR.Rendering;

/// <summary>
/// Scales the rendered part of the eye textures (XRSettings.renderViewportScale, no reallocation) so the XR GPU time
/// stays inside the headset's frame budget. Config: Rendering.DynamicResolution.
/// </summary>
public class DynamicResolution : MonoBehaviour
{
    private const float MinScale = 0.7f;
    private const float Step = 0.05f;
    private const float AdjustInterval = 0.5f;

    // Lower above 90% of the budget, raise below 75%: the gap keeps one step from bouncing back and forth
    private const float LowerAt = 0.9f;
    private const float RaiseAt = 0.75f;

    public static float Scale { get; private set; } = 1;

    private float gpuAverage;
    private float maxRefresh;
    private float timer;

    private void OnDisable()
    {
        Scale = 1;
        XRSettings.renderViewportScale = 1;
    }

    private void Update()
    {
        if (!Plugin.Config.DynamicResolution.Value)
        {
            if (Scale < 1)
                OnDisable();
            return;
        }

        if (!XRStats.TryGetGPUTimeLastFrame(out var gpu) || gpu <= 0)
            return;

        // OpenXR reports milliseconds; other providers report seconds
        var gpuMs = gpu > 1 ? gpu : gpu * 1000;
        gpuAverage = gpuAverage <= 0 ? gpuMs : Mathf.Lerp(gpuAverage, gpuMs, 0.1f);

        // SteamVR drops the reported rate to half while reprojecting; budget against the real panel rate
        maxRefresh = Mathf.Max(maxRefresh, XRDevice.refreshRate);
        if (maxRefresh < 60)
            return;

        timer += Time.unscaledDeltaTime;
        if (timer < AdjustInterval)
            return;
        timer = 0;

        var budget = 1000 / maxRefresh;
        var scale = Scale;

        if (gpuAverage > budget * LowerAt)
            scale -= Step;
        else if (gpuAverage < budget * RaiseAt)
            scale += Step;

        scale = Mathf.Clamp(scale, MinScale, 1);
        if (Mathf.Approximately(scale, Scale))
            return;

        Scale = scale;
        XRSettings.renderViewportScale = scale;
    }
}
