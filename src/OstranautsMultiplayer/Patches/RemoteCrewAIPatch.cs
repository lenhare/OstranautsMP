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
    /// Locks each connected player to their own crew member so Host cannot take over P2 and Client cannot take over P1.
    /// </summary>
    [HarmonyPatch(typeof(CrewSim), nameof(CrewSim.CycleCrew))]
    public static class CrewControlLockPatch
    {
        private static bool Prefix(CondOwner becomes)
        {
            if (CrewSyncManager.IsModSwitchingCrew)
                return true;

            if (Plugin.Instance == null || Plugin.Instance.Network == null || Plugin.Instance.CrewSync == null)
                return true;

            var net = Plugin.Instance.Network;
            if (!net.IsConnected)
                return true;

            var sync = Plugin.Instance.CrewSync;

            // Client is strictly locked to its assigned P2 crew member
            if (net.Role == Network.NetworkRole.Client && !string.IsNullOrEmpty(sync.AssignedLocalCrewId))
            {
                if (becomes == null || becomes.strID != sync.AssignedLocalCrewId)
                {
                    return false;
                }
            }

            // Host cannot switch control to the Client's assigned remote crew member
            if (net.Role == Network.NetworkRole.Host && !string.IsNullOrEmpty(sync.AssignedRemoteCrewId))
            {
                if (becomes == null || becomes.strID == sync.AssignedRemoteCrewId)
                {
                    return false;
                }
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
