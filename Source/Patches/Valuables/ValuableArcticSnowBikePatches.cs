using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using RepoXR.Managers;
using RepoXR.Networking;
using UnityEngine;

using static HarmonyLib.AccessTools;

namespace RepoXR.Patches.Valuables;

[RepoXRPatch(RepoXRPatchTarget.Universal)]
internal static class ValuableArcticSnowBikePatches
{
    /// <summary>
    /// Steer the arctic bike using your hand instead of head
    /// </summary>
    // R.E.P.O. 0.5 reads the heading in DriveHeadingUpdate (playerAvatar.localCamera.GetOverrideTransform())
    [HarmonyPatch(typeof(ValuableArcticSnowBike), nameof(ValuableArcticSnowBike.DriveHeadingUpdate))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> BikeHandSteeringPatch(IEnumerable<CodeInstruction> instructions)
    {
        return new CodeMatcher(instructions)
            .MatchForward(false,
                new CodeMatch(OpCodes.Ldfld, Field(typeof(PlayerAvatar), nameof(PlayerAvatar.localCamera))),
                new CodeMatch(OpCodes.Callvirt,
                    Method(typeof(PlayerLocalCamera), nameof(PlayerLocalCamera.GetOverrideTransform))))
            .ThrowIfInvalid("localCamera.GetOverrideTransform() not found in DriveHeadingUpdate")
            .SetAndAdvance(OpCodes.Call, ((Func<PlayerAvatar, Transform>)GetSourceTransform).Method)
            .RemoveInstruction()
            .InstructionEnumeration();

        static Transform GetSourceTransform(PlayerAvatar player)
        {
            if (player.isLocal)
                return VRSession.InVR ? VRSession.Instance.Player.MainHand : player.localCamera.GetOverrideTransform();

            if (!NetworkSystem.instance)
                return player.localCamera.GetOverrideTransform();

            return NetworkSystem.instance.GetNetworkPlayer(player, out var networkPlayer)
                ? networkPlayer.PrimaryHand
                : player.localCamera.GetOverrideTransform();
        }
    }
}