using HarmonyLib;
using OstranautsMultiplayer.Sync;

namespace OstranautsMultiplayer.Patches
{
    /// <summary>
    /// Captures interactions queued by the local player's crew member and broadcasts them to the remote peer.
    /// </summary>
    [HarmonyPatch(typeof(CondOwner), nameof(CondOwner.QueueInteraction))]
    public static class InteractionSyncPatch
    {
        private static void Postfix(CondOwner __instance, CondOwner objTarget, Interaction objInteraction, bool bInsert, bool bUrgent, bool __result)
        {
            if (!__result) return;
            if (InteractionSyncManager.IsApplyingRemoteInteraction) return;
            if (Plugin.Instance == null || Plugin.Instance.InteractionSync == null) return;

            // Only broadcast interactions initiated by our locally controlled crew member
            var localCrew = CrewSyncManager.GetLocalControlledCrew();
            if (localCrew != null && __instance == localCrew)
            {
                Plugin.Instance.InteractionSync.BroadcastLocalInteraction(__instance, objTarget, objInteraction, bInsert, bUrgent);
            }
        }
    }
}
