using HarmonyLib;
using Ostranauts.Inventory;
using OstranautsMultiplayer.Sync;

namespace OstranautsMultiplayer.Patches
{
    /// <summary>
    /// Replicates equipping or slotting items (hands, helmet, EVA suit, tool slots, etc.) via Slot.AddCO.
    /// </summary>
    [HarmonyPatch(typeof(Slot), nameof(Slot.AddCO))]
    public static class SlotAddCOPatch
    {
        private static void Postfix(Slot __instance, CondOwner coAdd, CondOwner __result)
        {
            // In Ostranauts, Slot.AddCO returns null (no remainder) on SUCCESS, and returns coAdd on FAILURE!
            if (__result != null || coAdd == null || __instance == null) return;
            if (InventorySyncManager.IsApplyingRemoteTransfer) return;
            if (Plugin.Instance == null || Plugin.Instance.InventorySync == null) return;

            // Only broadcast if coAdd was placed DIRECTLY into this slot (not delegated into a container held in this slot)
            bool directlyInSlot = false;
            if (__instance.aCOs != null)
            {
                for (int i = 0; i < __instance.aCOs.Length; i++)
                {
                    if (__instance.aCOs[i] == coAdd)
                    {
                        directlyInSlot = true;
                        break;
                    }
                }
            }
            if (!directlyInSlot) return;

            var owner = InventorySyncManager.GetSlotOwner(__instance, coAdd);
            var rootOwner = InventorySyncManager.GetRootOwner(owner);
            var localCrew = CrewSyncManager.GetLocalControlledCrew();
            bool isLocalAction = (localCrew != null && (owner == localCrew || rootOwner == localCrew))
                || (GUIInventory.instance != null && GUIInventory.instance.IsOpen);

            if (isLocalAction)
            {
                Plugin.Instance.InventorySync.BroadcastSlotAdd(__instance, coAdd);
            }
        }
    }

    /// <summary>
    /// Replicates equipping or dragging items onto paper-doll slots (hands, armor, pockets) via Slots.SlotItem.
    /// </summary>
    [HarmonyPatch(typeof(Slots), nameof(Slots.SlotItem))]
    public static class SlotsSlotItemPatch
    {
        private static void Postfix(Slots __instance, string strSlot, CondOwner co, bool __result)
        {
            if (!__result || co == null || __instance == null || string.IsNullOrEmpty(strSlot)) return;
            if (InventorySyncManager.IsApplyingRemoteTransfer) return;
            if (Plugin.Instance == null || Plugin.Instance.InventorySync == null) return;

            var slot = __instance.GetSlot(strSlot);
            if (slot == null) return;

            var owner = InventorySyncManager.GetSlotOwner(slot, co);
            var rootOwner = InventorySyncManager.GetRootOwner(owner);
            var localCrew = CrewSyncManager.GetLocalControlledCrew();
            bool isLocalAction = (localCrew != null && (owner == localCrew || rootOwner == localCrew))
                || (GUIInventory.instance != null && GUIInventory.instance.IsOpen);

            if (isLocalAction)
            {
                Plugin.Instance.InventorySync.BroadcastSlotAdd(slot, co);
            }
        }
    }

    /// <summary>
    /// Replicates placing items into grid containers (backpacks, pockets, crates, lockers).
    /// </summary>
    [HarmonyPatch(typeof(Container), nameof(Container.AddCOSimple))]
    public static class ContainerAddCOSimplePatch
    {
        private static void Postfix(Container __instance, CondOwner objCO, PairXY pairXY)
        {
            if (objCO == null || __instance == null || __instance.CO == null) return;
            if (InventorySyncManager.IsApplyingRemoteTransfer) return;
            if (Plugin.Instance == null || Plugin.Instance.InventorySync == null) return;

            var localCrew = CrewSyncManager.GetLocalControlledCrew();
            var rootOwner = InventorySyncManager.GetRootOwner(__instance.CO);
            bool isLocalAction = (localCrew != null && (__instance.CO == localCrew || rootOwner == localCrew))
                || (GUIInventory.instance != null && GUIInventory.instance.IsOpen);

            if (isLocalAction)
            {
                Plugin.Instance.InventorySync.BroadcastContainerAdd(__instance, objCO, pairXY);
            }
        }
    }

    /// <summary>
    /// Replicates dropping items onto the ship/station floor via CondOwner.DropCO.
    /// </summary>
    [HarmonyPatch(typeof(CondOwner), nameof(CondOwner.DropCO))]
    public static class CondOwnerDropCOPatch
    {
        private static void Postfix(CondOwner __instance, CondOwner objCO, CondOwner __result)
        {
            if (__result == null || objCO == null) return;
            if (InventorySyncManager.IsApplyingRemoteTransfer) return;
            if (Plugin.Instance == null || Plugin.Instance.InventorySync == null) return;

            var localCrew = CrewSyncManager.GetLocalControlledCrew();
            bool isLocalAction = (localCrew != null && __instance == localCrew)
                || (GUIInventory.instance != null && GUIInventory.instance.IsOpen);

            if (isLocalAction)
            {
                Plugin.Instance.InventorySync.BroadcastDropToFloor(localCrew ?? __instance, objCO);
            }
        }
    }

    /// <summary>
    /// Replicates drag-and-drop floor drops from GUIInventoryItem.MoveToGround.
    /// </summary>
    [HarmonyPatch(typeof(GUIInventoryItem), "MoveToGround")]
    public static class GUIInventoryMoveToGroundPatch
    {
        private static void Postfix(GUIInventoryItem __instance, bool __result)
        {
            if (!__result || __instance == null || __instance.CO == null) return;
            if (InventorySyncManager.IsApplyingRemoteTransfer) return;
            if (Plugin.Instance == null || Plugin.Instance.InventorySync == null) return;

            var localCrew = CrewSyncManager.GetLocalControlledCrew();
            if (localCrew != null)
            {
                Plugin.Instance.InventorySync.BroadcastDropToFloor(localCrew, __instance.CO);
            }
        }
    }

    /// <summary>
    /// Replicates drag-and-drop floor placement from GUIInventoryItem.PlaceOnGround.
    /// </summary>
    [HarmonyPatch(typeof(GUIInventoryItem), "PlaceOnGround")]
    public static class GUIInventoryPlaceOnGroundPatch
    {
        private static void Postfix(GUIInventoryItem __instance, bool __result)
        {
            if (!__result || __instance == null || __instance.CO == null) return;
            if (InventorySyncManager.IsApplyingRemoteTransfer) return;
            if (Plugin.Instance == null || Plugin.Instance.InventorySync == null) return;

            var localCrew = CrewSyncManager.GetLocalControlledCrew();
            if (localCrew != null)
            {
                Plugin.Instance.InventorySync.BroadcastDropToFloor(localCrew, __instance.CO);
            }
        }
    }
}
