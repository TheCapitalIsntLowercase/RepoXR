using System.Reflection;
using HarmonyLib;

namespace RepoXR.Patches;

[RepoXRPatch]
internal static class XRPatches
{
    // XRSupport is internal in the Input System the game ships, so it is looked up by name
    private static MethodBase TargetMethod() =>
        AccessTools.Method("UnityEngine.InputSystem.XR.XRSupport:Initialize");

    /// <summary>
    /// Fixes some issues with the input system
    /// </summary>
    [HarmonyPrefix]
    private static bool OnBeforeInitialize()
    {
        return false;
    }
}
