using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace RepoXR.Patches;

[RepoXRPatch]
internal static class DebugPatches
{
    /// <summary>
    /// Add "(VR)" to the version number in the tester debug UI
    /// </summary>
    [HarmonyPatch(typeof(DebugTesterUI), nameof(DebugTesterUI.OnGUI))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> InjectVRTextPatch(IEnumerable<CodeInstruction> instructions)
    {
        // R.E.P.O. 0.5 builds the text by concatenation: version.title + "\n" + username + ...
        return new CodeMatcher(instructions)
            .MatchForward(true,
                new CodeMatch(ins => ins.opcode == OpCodes.Ldfld && ins.operand is FieldInfo { Name: "title" }))
            .ThrowIfInvalid("version title not found in DebugTesterUI.OnGUI")
            .Advance(1)
            .Insert(new CodeInstruction(OpCodes.Call, ((Func<string, string>)AppendVR).Method))
            .InstructionEnumeration();

        static string AppendVR(string title) => title + " (VR)";
    }
}
