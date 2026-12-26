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

            if (CrewSyncManager.IsRemoteControlled(__instance) || VitalsAndNpcSyncManager.IsHostControlledNpc(__instance))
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
            if (__instance != null && (CrewSyncManager.IsRemoteControlled(__instance)
                || VitalsAndNpcSyncManager.IsHostControlledNpc(__instance)
                || __instance.strID == CrewSyncManager.DefaultP2CrewId))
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
            if (__instance != null && (CrewSyncManager.IsRemoteControlled(__instance)
                || VitalsAndNpcSyncManager.IsHostControlledNpc(__instance)
                || __instance.strID == CrewSyncManager.DefaultP2CrewId))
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
        public static bool IsForbiddenCrewSelection(CondOwner target)
        {
            if (target == null) return false;
            if (Plugin.Instance == null || Plugin.Instance.Network == null || Plugin.Instance.CrewSync == null)
                return false;

            var net = Plugin.Instance.Network;
            if (!net.IsConnected)
                return false;

            var sync = Plugin.Instance.CrewSync;

            // Client is strictly locked to its assigned P2 crew member and cannot select any other human/crew
            if (net.Role == Network.NetworkRole.Client && !string.IsNullOrEmpty(sync.AssignedLocalCrewId))
            {
                if (target.strID != sync.AssignedLocalCrewId && (target.HasCond("IsHuman") || target.IsPlayerOrCrew || target == CrewSim.coPlayer))
                {
                    return true;
                }
            }

            // Host cannot select or control the Client's assigned remote crew member (P2)
            if (net.Role == Network.NetworkRole.Host)
            {
                if ((!string.IsNullOrEmpty(sync.AssignedRemoteCrewId) && target.strID == sync.AssignedRemoteCrewId)
                    || target.strID == CrewSyncManager.DefaultP2CrewId
                    || CrewSyncManager.IsRemoteControlled(target))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsLockedLocalCrew(CondOwner target)
        {
            if (target == null) return false;
            if (Plugin.Instance == null || Plugin.Instance.Network == null || Plugin.Instance.CrewSync == null)
                return false;

            var net = Plugin.Instance.Network;
            if (!net.IsConnected)
                return false;

            var sync = Plugin.Instance.CrewSync;
            return net.Role == Network.NetworkRole.Client
                && !string.IsNullOrEmpty(sync.AssignedLocalCrewId)
                && target.strID == sync.AssignedLocalCrewId;
        }

        private static bool Prefix(CondOwner becomes)
        {
            if (CrewSyncManager.IsModSwitchingCrew)
                return true;

            if (Plugin.Instance == null || Plugin.Instance.Network == null || Plugin.Instance.CrewSync == null)
                return true;

            var net = Plugin.Instance.Network;
            if (!net.IsConnected)
                return true;

            // Block Tab-cycling (becomes == null) or switching to the other player's crew member
            if (becomes == null || IsForbiddenCrewSelection(becomes))
            {
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Prevents clicking or box-selecting the other player's crew member in the world via CrewSim.SelectCO.
    /// </summary>
    [HarmonyPatch(typeof(CrewSim), "SelectCO")]
    public static class CrewSelectCOLockPatch
    {
        private static bool Prefix(CondOwner co, bool bUnselect)
        {
            if (CrewSyncManager.IsModSwitchingCrew)
                return true;

            if (Plugin.Instance == null || Plugin.Instance.Network == null || !Plugin.Instance.Network.IsConnected)
                return true;

            if (!bUnselect && CrewControlLockPatch.IsForbiddenCrewSelection(co))
            {
                return false;
            }

            // Prevent Client from unselecting P2 (which would fall back GetSelectedCrew() to CrewSim.coPlayer / P1)
            if (bUnselect && CrewControlLockPatch.IsLockedLocalCrew(co))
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
            if (CrewSyncManager.IsRemoteControlled(co) || VitalsAndNpcSyncManager.IsHostControlledNpc(co))
            {
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Prevents triggering local Game Over when the OTHER (remote) player dies while the local player is still alive.
    /// </summary>
    [HarmonyPatch(typeof(CanvasManager), nameof(CanvasManager.GameOver))]
    public static class RemotePlayerGameOverGuardPatch
    {
        private static bool Prefix(CondOwner coDead)
        {
            if (VitalsAndNpcSyncManager.IsApplyingRemoteVitals || CrewSyncManager.IsRemoteControlled(coDead))
            {
                return false;
            }
            return true;
        }
    }
}
