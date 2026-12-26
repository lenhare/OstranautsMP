using System.Collections;
using HarmonyLib;
using OstranautsMultiplayer.Sync;

namespace OstranautsMultiplayer.Patches
{
    /// <summary>
    /// Prevents local autonomous AI from issuing orders to a remote-controlled crew member or P2.
    /// </summary>
    [HarmonyPatch(typeof(CondOwner), nameof(CondOwner.AIIssueOrder))]
    public static class RemoteCrewAIPatch
    {
        private static bool Prefix(CondOwner __instance, bool bPlayerOrdered)
        {
            if (InteractionSyncManager.IsApplyingRemoteInteraction)
                return true;

            if (CrewSyncManager.IsRemoteControlled(__instance))
            {
                return false;
            }

            // Never allow autonomous NPC/AutoTask AI (!bPlayerOrdered) to hijack P2.
            if (!bPlayerOrdered && __instance != null && __instance.strID == CrewSyncManager.DefaultP2CrewId)
            {
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Blocks CondOwner.GetMove2 (the main NPC autonomous decision coroutine) on remote-controlled crew and P2.
    /// </summary>
    [HarmonyPatch(typeof(CondOwner), "GetMove2")]
    public static class RemoteCrewGetMovePatch
    {
        private static bool Prefix(CondOwner __instance, ref IEnumerator __result)
        {
            if (__instance != null && (CrewSyncManager.IsRemoteControlled(__instance) || __instance.strID == CrewSyncManager.DefaultP2CrewId))
            {
                __result = EmptyCoroutine();
                return false;
            }
            return true;
        }

        private static IEnumerator EmptyCoroutine()
        {
            yield break;
        }
    }

    /// <summary>
    /// Blocks ProcessAutoTasks on remote-controlled crew and P2 so AutoTask never takes over.
    /// </summary>
    [HarmonyPatch(typeof(CondOwner), "ProcessAutoTasks")]
    public static class RemoteCrewAutoTasksPatch
    {
        private static bool Prefix(CondOwner __instance)
        {
            if (__instance != null && (CrewSyncManager.IsRemoteControlled(__instance) || __instance.strID == CrewSyncManager.DefaultP2CrewId))
            {
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Prevents local Pathfinder from snapping/fighting network-interpolated movement on remote-controlled crew.
    /// </summary>
    [HarmonyPatch(typeof(Pathfinder), nameof(Pathfinder.UpdateManual))]
    public static class RemoteCrewPathfinderPatch
    {
        private static bool Prefix(Pathfinder __instance)
        {
            if (__instance == null) return true;
            var co = __instance.GetComponent<CondOwner>();
            if (CrewSyncManager.IsRemoteControlled(co))
            {
                return false;
            }
            return true;
        }
    }
}
