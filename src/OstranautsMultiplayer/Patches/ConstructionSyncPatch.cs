using HarmonyLib;
using OstranautsMultiplayer.Sync;

namespace OstranautsMultiplayer.Patches
{
    /// <summary>
    /// Replicates adding construction, uninstall, repair, restore, and haul orders to WorkManager.
    /// </summary>
    [HarmonyPatch(typeof(WorkManager), nameof(WorkManager.AddTask))]
    public static class WorkManagerAddTaskPatch
    {
        private static void Postfix(Task2 task, bool __result)
        {
            if (!__result || task == null) return;
            if (ConstructionSyncManager.IsApplyingRemote) return;
            if (Plugin.Instance == null || Plugin.Instance.ConstructionSync == null) return;

            Plugin.Instance.ConstructionSync.BroadcastWorkTask(task, isRemove: false);
        }
    }

    /// <summary>
    /// Replicates removing/canceling WorkManager orders.
    /// </summary>
    [HarmonyPatch(typeof(WorkManager), nameof(WorkManager.RemoveTask), new[] { typeof(Task2) })]
    public static class WorkManagerRemoveTaskPatch
    {
        private static void Postfix(Task2 task)
        {
            if (task == null) return;
            if (ConstructionSyncManager.IsApplyingRemote) return;
            if (Plugin.Instance == null || Plugin.Instance.ConstructionSync == null) return;

            Plugin.Instance.ConstructionSync.BroadcastWorkTask(task, isRemove: true);
        }
    }

    /// <summary>
    /// Replicates spawning construction placeholders, installed ship parts, and newly uninstalled loose parts on a ship.
    /// </summary>
    [HarmonyPatch(typeof(Ship), nameof(Ship.AddCO), new[] { typeof(CondOwner), typeof(bool) })]
    public static class ShipAddCOPartPatch
    {
        private static void Prefix(Ship __instance, CondOwner objICO, out bool __state)
        {
            // Remember if objICO was already on this ship (e.g., door state refresh) to avoid redundant SpawnPart broadcasts
            __state = __instance != null && objICO != null && objICO.ship == __instance;
        }

        private static void Postfix(Ship __instance, CondOwner objICO, bool bTiles, bool __state)
        {
            if (__state) return;
            if (__instance == null || objICO == null) return;
            if (ConstructionSyncManager.IsApplyingRemote || InventorySyncManager.IsApplyingRemoteTransfer || InventorySyncManager.SuppressBroadcast)
                return;
            if (Plugin.Instance == null || Plugin.Instance.ConstructionSync == null) return;

            Plugin.Instance.ConstructionSync.BroadcastShipAddCO(__instance, objICO, bTiles);
        }
    }

    /// <summary>
    /// Replicates canceling a construction placeholder blueprint.
    /// </summary>
    [HarmonyPatch(typeof(Placeholder), nameof(Placeholder.Cancel))]
    public static class PlaceholderCancelPatch
    {
        private static void Prefix(Placeholder __instance)
        {
            if (__instance == null) return;
            if (ConstructionSyncManager.IsApplyingRemote) return;
            if (Plugin.Instance == null || Plugin.Instance.ConstructionSync == null) return;

            Plugin.Instance.ConstructionSync.BroadcastCancelPlaceholder(__instance);
        }
    }

    /// <summary>
    /// Replicates destroying ship parts (walls, floors, doors, equipment, placeholders) during uninstall/salvage.
    /// </summary>
    [HarmonyPatch(typeof(CondOwner), nameof(CondOwner.Destroy))]
    public static class CondOwnerDestroyPartPatch
    {
        private static void Prefix(CondOwner __instance)
        {
            if (__instance == null) return;
            if (ConstructionSyncManager.IsApplyingRemote || InventorySyncManager.IsApplyingRemoteTransfer || InventorySyncManager.SuppressBroadcast)
                return;
            if (Plugin.Instance == null || Plugin.Instance.ConstructionSync == null) return;

            Plugin.Instance.ConstructionSync.BroadcastDestroyPart(__instance);
        }
    }
}
