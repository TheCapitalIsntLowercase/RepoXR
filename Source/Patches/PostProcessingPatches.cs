using HarmonyLib;

namespace RepoXR.Patches;

[RepoXRPatch]
internal static class PostProcessingPatches
{
    /// <summary>
    /// Disable certain post-processing effects that do not work well with VR
    /// </summary>
    [HarmonyPatch(typeof(PostProcessing), nameof(PostProcessing.Awake))]
    [HarmonyPostfix]
    private static void PostProcessingPatch(PostProcessing __instance)
    {
        __instance.lensDistortion.active = false;
        __instance.chromaticAberration.active = false;
    }

    [HarmonyPatch(typeof(GraphicsManager), nameof(GraphicsManager.UpdateLensDistortion))]
    [HarmonyPrefix]
    private static bool DisableLensDistortion()
    {
        return false;
    }

    [HarmonyPatch(typeof(GraphicsManager), nameof(GraphicsManager.UpdateChromaticAberration))]
    [HarmonyPrefix]
    private static bool DisableChromaticAberration()
    {
        return false;
    }

    /// <summary>
    /// The game's flat-screen filters are off in VR unless the player allows them in the mod settings
    /// </summary>
    [HarmonyPatch(typeof(GraphicsManager), nameof(GraphicsManager.UpdateMotionBlur))]
    [HarmonyPrefix]
    private static bool VRMotionBlur()
    {
        if (Plugin.Config.MotionBlur.Value)
            return true;

        PostProcessing.Instance.motionBlur.active = false;
        return false;
    }

    [HarmonyPatch(typeof(GraphicsManager), nameof(GraphicsManager.UpdateGrain))]
    [HarmonyPrefix]
    private static bool VRFilmGrain()
    {
        if (Plugin.Config.FilmGrain.Value)
            return true;

        PostProcessing.Instance.grain.active = false;
        return false;
    }
}