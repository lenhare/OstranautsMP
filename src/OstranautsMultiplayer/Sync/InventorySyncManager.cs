using System;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json;
using Ostranauts.Inventory;
using OstranautsMultiplayer.Network;
using UnityEngine;

namespace OstranautsMultiplayer.Sync
{
    /// <summary>
    /// Phase 3: Synchronizes item pickups, equipment slotting, container placement, and floor drops.
    /// </summary>
    public class InventorySyncManager : MonoBehaviour
    {
        public static bool IsApplyingRemoteTransfer { get; private set; }
        public static bool SuppressBroadcast { get; set; }
        public bool Enabled { get; set; } = true;
        public string LastSyncedTransfer { get; private set; } = "-";

        private readonly Dictionary<string, float> _recentSent = new Dictionary<string, float>();
        private const float DuplicateWindowSeconds = 0.25f;

        private static readonly string[] IgnoredItemPrefixes =
        {
            "Social", "ItmSocial", "STK", "Body", "Wound", "Organ", "Blood"
        };

        private static readonly string[] IgnoredSlotPrefixes =
        {
            "Social", "Wound", "armUpper", "armLower", "legUpper", "legLower", "handL", "handR", "footL", "footR"
        };

        private void Start()
        {
            Plugin.Instance.Network.OnPacketReceived += HandlePacket;
        }

        public static bool IsIgnoredNameOrSlot(string strCODef, string strName, string friendlyName, string extraName = null)
        {
            for (int i = 0; i < IgnoredItemPrefixes.Length; i++)
            {
                string p = IgnoredItemPrefixes[i];
                if (!string.IsNullOrEmpty(strCODef) && strCODef.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (!string.IsNullOrEmpty(strName) && strName.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            if (!string.IsNullOrEmpty(friendlyName) && friendlyName.Equals("Social Moves", StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(extraName))
            {
                for (int i = 0; i < IgnoredSlotPrefixes.Length; i++)
                {
                    if (extraName.StartsWith(IgnoredSlotPrefixes[i], StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        private static bool IsIgnoredItemOrContainer(CondOwner co, string extraName = null)
        {
            return IsIgnoredNameOrSlot(
                co != null ? co.strCODef : null,
                co != null ? co.strName : null,
                co != null ? co.FriendlyName : null,
                extraName);
        }

        private static FieldInfo _slotsCoUsField;
        private static bool _slotsCoUsResolved;

        public static CondOwner GetSlotOwner(Slot slot, CondOwner item = null)
        {
            if (slot != null && slot.compSlots != null)
            {
                if (!_slotsCoUsResolved)
                {
                    _slotsCoUsResolved = true;
                    _slotsCoUsField = typeof(Slots).GetField("coUs", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                }
                if (_slotsCoUsField != null)
                {
                    var coUs = _slotsCoUsField.GetValue(slot.compSlots) as CondOwner;
                    if (coUs != null && coUs != item) return coUs;
                }
                var comp = slot.compSlots.GetComponent<CondOwner>();
                if (comp != null && comp != item) return comp;
            }
            if (item != null && item.objCOParent != null && item.objCOParent != item)
                return item.objCOParent;
            return null;
        }

        public static CondOwner GetRootOwner(CondOwner co)
        {
            if (co == null) return null;
            var current = co;
            for (int depth = 0; depth < 12; depth++)
            {
                var parent = current.objCOParent;
                if (parent == null)
                {
                    var slotParent = current.GetSlotParent();
                    if (slotParent != null)
                        parent = GetSlotOwner(slotParent, current);
                }
                if (parent == null || parent == current)
                    break;
                current = parent;
            }
            return current;
        }

        public void BroadcastSlotAdd(Slot slot, CondOwner item)
        {
            if (!CanBroadcast(item) || slot == null) return;
            if (IsIgnoredItemOrContainer(item, slot.strName)) return;
            var owner = GetSlotOwner(slot, item);
            if (owner == null || owner == item) return;
            var root = GetRootOwner(owner);

            var pkt = new ItemTransferPacket
            {
                Action = ItemTransferAction.SlotAdd,
                ItemId = item.strID,
                ItemTemplateName = !string.IsNullOrEmpty(item.strCODef) ? item.strCODef : item.strName,
                ItemName = item.FriendlyName ?? item.strName,
                TargetOwnerId = owner.strID,
                RootOwnerId = root != null ? root.strID : owner.strID,
                SlotName = slot.strName,
                ShipRegId = owner.ship != null ? owner.ship.strRegID : string.Empty,
                ContainedItems = CaptureContainedItems(item)
            };

            SendTransfer(pkt, $"Equipou/Pegou {pkt.ItemName} -> {slot.strName}");
        }

        public void BroadcastContainerAdd(Container container, CondOwner item, PairXY pairXY)
        {
            if (!CanBroadcast(item) || container == null || container.CO == null) return;
            if (IsIgnoredItemOrContainer(item) || IsIgnoredItemOrContainer(container.CO)) return;
            var root = GetRootOwner(container.CO);

            var pkt = new ItemTransferPacket
            {
                Action = ItemTransferAction.ContainerAdd,
                ItemId = item.strID,
                ItemTemplateName = !string.IsNullOrEmpty(item.strCODef) ? item.strCODef : item.strName,
                ItemName = item.FriendlyName ?? item.strName,
                TargetOwnerId = container.CO.strID,
                RootOwnerId = root != null ? root.strID : container.CO.strID,
                GridX = pairXY.x,
                GridY = pairXY.y,
                ShipRegId = container.CO.ship != null ? container.CO.ship.strRegID : string.Empty,
                ContainedItems = CaptureContainedItems(item)
            };

            SendTransfer(pkt, $"Guardou {pkt.ItemName} em {container.CO.FriendlyName ?? container.CO.strName}");
        }

        public void BroadcastDropToFloor(CondOwner dropper, CondOwner item)
        {
            if (!CanBroadcast(item) || dropper == null) return;
            if (IsIgnoredItemOrContainer(item)) return;

            var pos = item.transform.localPosition;
            float rotZ = item.transform.localEulerAngles.z;
            if (Mathf.Approximately(rotZ, 0f) && item.Item != null && !Mathf.Approximately(item.Item.fLastRotation, 0f))
            {
                rotZ = item.Item.fLastRotation;
            }
            var pkt = new ItemTransferPacket
            {
                Action = ItemTransferAction.DropToFloor,
                ItemId = item.strID,
                ItemTemplateName = !string.IsNullOrEmpty(item.strCODef) ? item.strCODef : item.strName,
                ItemName = item.FriendlyName ?? item.strName,
                TargetOwnerId = dropper.strID,
                ShipRegId = item.ship != null ? item.ship.strRegID : (dropper.ship != null ? dropper.ship.strRegID : string.Empty),
                LocalX = pos.x,
                LocalY = pos.y,
                LocalZ = pos.z,
                RotZ = rotZ,
                ContainedItems = CaptureContainedItems(item)
            };

            SendTransfer(pkt, $"Soltou {pkt.ItemName} no chão");
        }

        private bool CanBroadcast(CondOwner item)
        {
            if (!Enabled || IsApplyingRemoteTransfer || SuppressBroadcast) return false;
            if (CrewSim.objInstance == null || !CrewSim.objInstance.FinishedLoading) return false;
            var net = Plugin.Instance.Network;
            if (net == null || !net.IsConnected) return false;
            if (item == null || string.IsNullOrEmpty(item.strID)) return false;
            return true;
        }

        private void SendTransfer(ItemTransferPacket pkt, string summary)
        {
            string dedupeKey = $"{pkt.Action}|{pkt.ItemId}|{pkt.TargetOwnerId}|{pkt.SlotName}|{pkt.GridX},{pkt.GridY}";
            float now = Time.unscaledTime;
            if (_recentSent.TryGetValue(dedupeKey, out float lastSent) && (now - lastSent) < DuplicateWindowSeconds)
                return;
            _recentSent[dedupeKey] = now;

            Plugin.Instance.Network.Send(PacketType.ItemTransfer, pkt);
            LastSyncedTransfer = $"Enviou: {summary}";
            Plugin.Log.LogInfo($"[InventorySync] {LastSyncedTransfer} (ItemID={pkt.ItemId})");
        }

        private void HandlePacket(NetEnvelope env)
        {
            if (!Enabled || env.Type != PacketType.ItemTransfer) return;
            if (CrewSim.objInstance == null) return;

            var pkt = JsonConvert.DeserializeObject<ItemTransferPacket>(env.Payload);
            if (pkt == null || string.IsNullOrEmpty(pkt.ItemId)) return;
            if (IsIgnoredNameOrSlot(pkt.ItemTemplateName, pkt.ItemName, pkt.ItemName, pkt.SlotName)) return;

            var item = FindCOByIdGlobal(pkt.ItemId, pkt.ShipRegId);
            if (item == null && !string.IsNullOrEmpty(pkt.ItemTemplateName))
            {
                // Item didn't exist on this peer yet (e.g., starter item on spawned P2) -> spawn with matching ID!
                try
                {
                    item = DataHandler.GetCondOwner(pkt.ItemTemplateName, pkt.ItemId);
                    if (item != null)
                    {
                        Plugin.Log.LogInfo($"[InventorySync] Spawnou item faltante '{pkt.ItemTemplateName}' (ID={pkt.ItemId})");
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"[InventorySync] Falha ao spawnar '{pkt.ItemTemplateName}': {ex.Message}");
                }
            }

            if (item == null)
            {
                Plugin.Log.LogWarning($"[InventorySync] Item não encontrado: {pkt.ItemName} ({pkt.ItemId})");
                return;
            }

            try
            {
                IsApplyingRemoteTransfer = true;
                SuppressBroadcast = true;
                switch (pkt.Action)
                {
                    case ItemTransferAction.SlotAdd:
                        ApplySlotAdd(item, pkt);
                        break;
                    case ItemTransferAction.ContainerAdd:
                        ApplyContainerAdd(item, pkt);
                        break;
                    case ItemTransferAction.DropToFloor:
                        ApplyDropToFloor(item, pkt);
                        break;
                }
                if (pkt.ContainedItems != null && item.objContainer != null)
                {
                    SyncContainedItems(item, pkt.ContainedItems, pkt.ShipRegId, 0);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[InventorySync] Erro aplicando {pkt.Action} para {pkt.ItemId}: {ex}");
            }
            finally
            {
                SuppressBroadcast = false;
                IsApplyingRemoteTransfer = false;
            }
        }

        private static List<ContainedItemData> CaptureContainedItems(CondOwner containerCo, int depth = 0)
        {
            if (containerCo == null || containerCo.objContainer == null || depth >= 4)
                return null;

            var list = new List<ContainedItemData>();
            var children = containerCo.objContainer.GetCOs(true, null);
            if (children != null)
            {
                for (int i = 0; i < children.Count; i++)
                {
                    var child = children[i];
                    if (child == null || string.IsNullOrEmpty(child.strID)) continue;
                    if (IsIgnoredItemOrContainer(child)) continue;

                    list.Add(new ContainedItemData
                    {
                        ItemId = child.strID,
                        ItemTemplateName = !string.IsNullOrEmpty(child.strCODef) ? child.strCODef : child.strName,
                        ItemName = child.FriendlyName ?? child.strName,
                        GridX = child.pairInventoryXY.x,
                        GridY = child.pairInventoryXY.y,
                        ContainedItems = CaptureContainedItems(child, depth + 1)
                    });
                }
            }
            return list;
        }

        private static void SyncContainedItems(CondOwner containerCo, List<ContainedItemData> expectedItems, string shipRegId, int depth)
        {
            if (containerCo == null || containerCo.objContainer == null || expectedItems == null || depth >= 4)
                return;

            var container = containerCo.objContainer;
            var expectedIds = new HashSet<string>();
            for (int i = 0; i < expectedItems.Count; i++)
            {
                if (expectedItems[i] != null && !string.IsNullOrEmpty(expectedItems[i].ItemId))
                    expectedIds.Add(expectedItems[i].ItemId);
            }

            // 1. Remove any locally-rolled random loot items that don't match the sender's real contents
            var currentChildren = container.GetCOs(true, null);
            var existingById = new Dictionary<string, CondOwner>();
            if (currentChildren != null)
            {
                var toRemove = new List<CondOwner>();
                for (int i = 0; i < currentChildren.Count; i++)
                {
                    var cur = currentChildren[i];
                    if (cur == null) continue;
                    if (!string.IsNullOrEmpty(cur.strID) && expectedIds.Contains(cur.strID))
                    {
                        existingById[cur.strID] = cur;
                    }
                    else
                    {
                        toRemove.Add(cur);
                    }
                }

                for (int i = 0; i < toRemove.Count; i++)
                {
                    var rem = toRemove[i];
                    container.RemoveCO(rem, true);
                    if (GUIInventory.instance != null && GUIInventory.instance.IsOpen)
                        GUIInventory.instance.RemoveAndDestroy(rem.strID);
                    rem.Destroy();
                }
            }

            // 2. Ensure every expected item exists with matching strID and exact grid coordinates
            for (int i = 0; i < expectedItems.Count; i++)
            {
                var data = expectedItems[i];
                if (data == null || string.IsNullOrEmpty(data.ItemId)) continue;
                if (IsIgnoredNameOrSlot(data.ItemTemplateName, data.ItemName, data.ItemName)) continue;

                CondOwner child;
                if (!existingById.TryGetValue(data.ItemId, out child) || child == null)
                {
                    child = FindCOByIdGlobal(data.ItemId, shipRegId);
                    if (child == null && !string.IsNullOrEmpty(data.ItemTemplateName))
                    {
                        try
                        {
                            child = DataHandler.GetCondOwner(data.ItemTemplateName, data.ItemId);
                        }
                        catch (Exception ex)
                        {
                            Plugin.Log.LogWarning($"[InventorySync] Falha ao spawnar item interno '{data.ItemTemplateName}': {ex.Message}");
                        }
                    }

                    if (child == null || child == containerCo) continue;

                    if (child.ship != null) child.ship.RemoveCO(child, true);
                    child.RemoveFromCurrentHome(true);
                    container.AddCOSimple(child, new PairXY(data.GridX, data.GridY));
                    child.transform.SetParent(containerCo.transform, false);
                    child.transform.localPosition = Vector3.zero;
                    child.Visible = false;
                    child.gameObject.SetActive(false);
                }

                if (data.ContainedItems != null && child.objContainer != null)
                {
                    SyncContainedItems(child, data.ContainedItems, shipRegId, depth + 1);
                }
            }

            container.Redraw();
        }

        private void ApplySlotAdd(CondOwner item, ItemTransferPacket pkt)
        {
            var owner = FindCOByIdGlobal(pkt.TargetOwnerId, pkt.ShipRegId);
            if (owner == null || owner == item)
                owner = FindCOByIdGlobal(pkt.RootOwnerId, pkt.ShipRegId);
            if (owner == null || owner == item) return;

            var slots = owner.GetSlots(true, default);
            Slot targetSlot = null;
            if (slots != null)
            {
                for (int i = 0; i < slots.Count; i++)
                {
                    if (slots[i] != null && slots[i].strName == pkt.SlotName)
                    {
                        targetSlot = slots[i];
                        break;
                    }
                }
            }

            if (item.ship != null) item.ship.RemoveCO(item, true);
            item.RemoveFromCurrentHome(true);
            if (GUIInventory.instance != null && GUIInventory.instance.IsOpen)
            {
                GUIInventory.instance.RemoveAndDestroy(item.strID);
            }

            if (targetSlot != null)
            {
                bool slotted = targetSlot.compSlots != null && targetSlot.compSlots.SlotItem(targetSlot.strName, item, true);
                if (!slotted)
                {
                    var rem = targetSlot.AddCO(item, true, true, true);
                    if (rem != null)
                    {
                        item.transform.SetParent(owner.transform, false);
                        item.transform.localPosition = Vector3.zero;
                        item.Visible = false;
                        item.gameObject.SetActive(false);
                    }
                }
                if (CrewSyncManager.IsRemoteControlled(owner))
                    owner.AICancelAll(null);
                owner.RefreshAnim();
                LastSyncedTransfer = $"Recebeu: {pkt.ItemName} -> {pkt.SlotName}";
                Plugin.Log.LogInfo($"[InventorySync] {LastSyncedTransfer}");
            }
            else
            {
                // Fallback: hide from floor and add directly to owner CO
                item.Visible = false;
                item.gameObject.SetActive(false);
                owner.AddCO(item, true, true, true);
                if (CrewSyncManager.IsRemoteControlled(owner))
                    owner.AICancelAll(null);
                owner.RefreshAnim();
                LastSyncedTransfer = $"Recebeu: {pkt.ItemName} -> {owner.FriendlyName ?? owner.strName}";
                Plugin.Log.LogInfo($"[InventorySync] {LastSyncedTransfer} (fallback owner)");
            }
        }

        private void ApplyContainerAdd(CondOwner item, ItemTransferPacket pkt)
        {
            var containerOwner = FindCOByIdGlobal(pkt.TargetOwnerId, pkt.ShipRegId);
            if (containerOwner != null && containerOwner != item && containerOwner.objContainer != null)
            {
                if (item.ship != null) item.ship.RemoveCO(item, true);
                item.RemoveFromCurrentHome(true);
                containerOwner.objContainer.AddCOSimple(item, new PairXY(pkt.GridX, pkt.GridY));
                item.transform.SetParent(containerOwner.transform, false);
                item.transform.localPosition = Vector3.zero;
                item.Visible = false;
                item.gameObject.SetActive(false);
                if (GUIInventory.instance != null && GUIInventory.instance.IsOpen)
                {
                    GUIInventory.instance.RemoveAndDestroy(item.strID);
                }
                LastSyncedTransfer = $"Recebeu: {pkt.ItemName} -> {containerOwner.FriendlyName ?? containerOwner.strName}";
                Plugin.Log.LogInfo($"[InventorySync] {LastSyncedTransfer}");
                return;
            }

            // Fallback when pocket/container GUID differs (e.g., P2's starter clothing pocket):
            // remove item from floor and place it into the RootOwner (P2/P1) so it disappears from the floor cleanly!
            var rootOwner = FindCOByIdGlobal(pkt.RootOwnerId, pkt.ShipRegId);
            if (rootOwner != null && rootOwner != item)
            {
                if (item.ship != null) item.ship.RemoveCO(item, true);
                item.RemoveFromCurrentHome(true);
                item.Visible = false;
                item.gameObject.SetActive(false);
                if (GUIInventory.instance != null && GUIInventory.instance.IsOpen)
                {
                    GUIInventory.instance.RemoveAndDestroy(item.strID);
                }
                rootOwner.AddCO(item, false, true, true);
                if (CrewSyncManager.IsRemoteControlled(rootOwner))
                    rootOwner.AICancelAll(null);
                rootOwner.RefreshAnim();
                LastSyncedTransfer = $"Recebeu: {pkt.ItemName} -> {rootOwner.FriendlyName ?? rootOwner.strName}";
                Plugin.Log.LogInfo($"[InventorySync] {LastSyncedTransfer} (fallback RootOwner)");
            }
        }

        private void ApplyDropToFloor(CondOwner item, ItemTransferPacket pkt)
        {
            Ship targetShip = !string.IsNullOrEmpty(pkt.ShipRegId)
                ? CrewSim.GetLoadedShipByRegId(pkt.ShipRegId)
                : null;

            if (targetShip == null)
            {
                var dropper = FindCOByIdGlobal(pkt.TargetOwnerId, pkt.ShipRegId);
                targetShip = dropper != null ? dropper.ship : (CrewSyncManager.GetLocalControlledCrew()?.ship);
            }

            // Follow the exact sequence from GUIInventoryItem.MoveToGround:
            // 1. Remove from current container/slot/ship
            // 2. Make visible & active
            // 3. Position at exact world coordinates on targetShip BEFORE Ship.AddCO so Ship registers it on the right tile
            // 4. AddCO to targetShip
            item.RemoveFromCurrentHome(true);
            item.gameObject.SetActive(true);
            item.Visible = true;

            var localPos = new Vector3(pkt.LocalX, pkt.LocalY, pkt.LocalZ);
            if (item.Item != null)
            {
                item.Item.fLastRotation = pkt.RotZ;
            }
            var targetEuler = new Vector3(0f, 0f, pkt.RotZ);

            if (targetShip != null && targetShip.ShipCO != null)
            {
                item.transform.SetParent(targetShip.ShipCO.transform, false);
                item.transform.localPosition = localPos;
                item.transform.localEulerAngles = targetEuler;
                targetShip.AddCO(item, false);
                // Re-apply exact localPosition & rotation in case AddCO nudged them
                item.transform.localPosition = localPos;
                item.transform.localEulerAngles = targetEuler;
            }
            else
            {
                item.transform.localPosition = localPos;
                item.transform.localEulerAngles = targetEuler;
            }

            item.Visible = true;
            var dropperCo = FindCOByIdGlobal(pkt.TargetOwnerId, pkt.ShipRegId);
            if (dropperCo != null)
            {
                if (CrewSyncManager.IsRemoteControlled(dropperCo))
                    dropperCo.AICancelAll(null);
                dropperCo.RefreshAnim();
            }
            LastSyncedTransfer = $"Recebeu: Soltou {pkt.ItemName} ({pkt.LocalX:0.0},{pkt.LocalY:0.0})";
            Plugin.Log.LogInfo($"[InventorySync] {LastSyncedTransfer} em {targetShip?.strRegID}");
        }

        public static CondOwner FindCOByIdGlobal(string coId, string preferredShipRegId = null)
        {
            if (string.IsNullOrEmpty(coId)) return null;

            if (DataHandler.mapCOs != null && DataHandler.mapCOs.TryGetValue(coId, out var fromMap) && fromMap != null)
                return fromMap;

            var crew = CrewSyncManager.FindCrewById(coId);
            if (crew != null) return crew;

            if (!string.IsNullOrEmpty(preferredShipRegId))
            {
                var ship = CrewSim.GetLoadedShipByRegId(preferredShipRegId);
                var found = ship != null ? ship.GetCOByID(coId) : null;
                if (found != null) return found;
            }

            var ships = CrewSim.GetAllLoadedShips();
            if (ships != null)
            {
                for (int i = 0; i < ships.Count; i++)
                {
                    var found = ships[i] != null ? ships[i].GetCOByID(coId) : null;
                    if (found != null) return found;
                }
            }

            return null;
        }
    }
}
