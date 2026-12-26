using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using OstranautsMultiplayer.Network;
using UnityEngine;

namespace OstranautsMultiplayer.Sync
{
    /// <summary>
    /// Phase 4 (v0.7.0): Synchronizes ship construction placeholders, uninstall/repair/haul WorkManager orders,
    /// and authoritative ship part spawning & destruction (walls, floors, doors, equipment, loose salvage).
    /// </summary>
    public class ConstructionSyncManager : MonoBehaviour
    {
        public static bool IsApplyingRemote { get; private set; }
        public bool Enabled { get; set; } = true;
        public string LastSyncedEvent { get; private set; } = "-";

        private readonly Dictionary<string, float> _recentSent = new Dictionary<string, float>();
        private const float DuplicateWindowSeconds = 0.25f;

        private void Start()
        {
            Plugin.Instance.Network.OnPacketReceived += HandlePacket;
        }

        private bool CanBroadcast()
        {
            if (!Enabled || IsApplyingRemote || InventorySyncManager.IsApplyingRemoteTransfer || InventorySyncManager.SuppressBroadcast)
                return false;
            if (CrewSim.objInstance == null || !CrewSim.objInstance.FinishedLoading)
                return false;
            var net = Plugin.Instance.Network;
            return net != null && net.IsConnected;
        }

        private bool IsDuplicate(string key)
        {
            float now = Time.unscaledTime;
            if (_recentSent.TryGetValue(key, out float last) && (now - last) < DuplicateWindowSeconds)
                return true;
            _recentSent[key] = now;
            return false;
        }

        public static bool IsSyncableShipPart(CondOwner co, bool bTiles)
        {
            if (co == null || string.IsNullOrEmpty(co.strID)) return false;
            if (co.HasCond("IsHuman") || co.Crew != null) return false;
            if (co.objCOParent != null || co.GetSlotParent() != null) return false;
            if (InventorySyncManager.IsIgnoredNameOrSlot(co.strCODef, co.strName, co.FriendlyName))
                return false;

            if (co.GetComponent<Placeholder>() != null) return true;
            if (bTiles) return true;
            if (co.HasCond("IsInstalled") || co.HasCond("IsWall") || co.HasCond("IsFloor") || co.HasCond("IsPortal"))
                return true;

            // Loose parts / salvage spawned onto the ship floor (e.g., from uninstalling a wall/floor/device)
            return !string.IsNullOrEmpty(co.strCODef);
        }

        public void BroadcastWorkTask(Task2 task, bool isRemove)
        {
            if (!CanBroadcast() || task == null || string.IsNullOrEmpty(task.strTargetCOID)) return;

            string key = $"TASK|{isRemove}|{task.strDuty}|{task.strInteraction}|{task.strTargetCOID}";
            if (IsDuplicate(key)) return;

            var pkt = new WorkTaskSyncPacket
            {
                IsRemove = isRemove,
                Duty = task.strDuty ?? string.Empty,
                Interaction = task.strInteraction ?? string.Empty,
                TaskName = task.strName ?? string.Empty,
                TargetCoId = task.strTargetCOID,
                TileShipRegId = task.strTileShip ?? string.Empty,
                TileIndex = task.nTile,
                IsManual = task.bManual
            };

            Plugin.Instance.Network.Send(PacketType.WorkTaskSync, pkt);
            LastSyncedEvent = isRemove
                ? $"Removed order: {pkt.Duty} ({pkt.Interaction})"
                : $"Order: {pkt.Duty} ({pkt.Interaction})";
            Plugin.Log.LogInfo($"[ConstructionSync] Sent {LastSyncedEvent} on {pkt.TargetCoId}");
        }

        public void BroadcastShipAddCO(Ship ship, CondOwner co, bool bTiles)
        {
            if (!CanBroadcast() || ship == null || co == null) return;
            if (!IsSyncableShipPart(co, bTiles)) return;

            var ph = co.GetComponent<Placeholder>();
            var pos = co.transform.localPosition;
            float rotZ = co.transform.localEulerAngles.z;
            if (Mathf.Approximately(rotZ, 0f) && co.Item != null && !Mathf.Approximately(co.Item.fLastRotation, 0f))
            {
                rotZ = co.Item.fLastRotation;
            }

            if (ph != null)
            {
                string key = $"PH_SPAWN|{co.strID}|{ship.strRegID}";
                if (IsDuplicate(key)) return;

                var pkt = new WorldPartSyncPacket
                {
                    Action = WorldPartAction.SpawnPlaceholder,
                    PartId = co.strID,
                    TemplateName = ph.strInstalledCO ?? co.strCODef ?? co.strName,
                    ActionCoName = ph.strActionCO ?? string.Empty,
                    InstallInteraction = ph.strInstallIA ?? string.Empty,
                    ShipRegId = ship.strRegID,
                    LocalX = pos.x,
                    LocalY = pos.y,
                    LocalZ = pos.z,
                    RotZ = rotZ,
                    UpdateTiles = bTiles
                };

                Plugin.Instance.Network.Send(PacketType.WorldPartSync, pkt);
                LastSyncedEvent = $"Blueprint: {pkt.TemplateName}";
                Plugin.Log.LogInfo($"[ConstructionSync] Sent SpawnPlaceholder {pkt.TemplateName} (ID={pkt.PartId}) on {pkt.ShipRegId}");
                return;
            }

            string partKey = $"PART_SPAWN|{co.strID}|{ship.strRegID}|{bTiles}";
            if (IsDuplicate(partKey)) return;

            var partPkt = new WorldPartSyncPacket
            {
                Action = WorldPartAction.SpawnPart,
                PartId = co.strID,
                TemplateName = !string.IsNullOrEmpty(co.strCODef) ? co.strCODef : co.strName,
                ShipRegId = ship.strRegID,
                LocalX = pos.x,
                LocalY = pos.y,
                LocalZ = pos.z,
                RotZ = rotZ,
                UpdateTiles = bTiles
            };

            Plugin.Instance.Network.Send(PacketType.WorldPartSync, partPkt);
            LastSyncedEvent = bTiles
                ? $"Installed: {co.FriendlyName ?? partPkt.TemplateName}"
                : $"Part spawned: {co.FriendlyName ?? partPkt.TemplateName}";
            Plugin.Log.LogInfo($"[ConstructionSync] Sent SpawnPart {partPkt.TemplateName} (ID={partPkt.PartId}, tiles={bTiles}) on {partPkt.ShipRegId}");
        }

        public void BroadcastCancelPlaceholder(Placeholder ph)
        {
            var co = ph != null ? ph.GetComponent<CondOwner>() : null;
            if (!CanBroadcast() || co == null || string.IsNullOrEmpty(co.strID)) return;

            string key = $"PH_CANCEL|{co.strID}";
            if (IsDuplicate(key)) return;

            var pkt = new WorldPartSyncPacket
            {
                Action = WorldPartAction.CancelPlaceholder,
                PartId = co.strID,
                ShipRegId = co.ship != null ? co.ship.strRegID : string.Empty
            };

            Plugin.Instance.Network.Send(PacketType.WorldPartSync, pkt);
            LastSyncedEvent = $"Canceled blueprint: {ph.strInstalledCO}";
            Plugin.Log.LogInfo($"[ConstructionSync] Sent CancelPlaceholder ID={pkt.PartId}");
        }

        public void BroadcastDestroyPart(CondOwner co)
        {
            if (!CanBroadcast() || co == null || string.IsNullOrEmpty(co.strID)) return;
            if (co.ship == null || co.objCOParent != null || co.GetSlotParent() != null) return;
            if (co.HasCond("IsHuman") || co.Crew != null) return;
            if (InventorySyncManager.IsIgnoredNameOrSlot(co.strCODef, co.strName, co.FriendlyName)) return;

            string key = $"PART_DESTROY|{co.strID}";
            if (IsDuplicate(key)) return;

            var pkt = new WorldPartSyncPacket
            {
                Action = WorldPartAction.DestroyPart,
                PartId = co.strID,
                TemplateName = !string.IsNullOrEmpty(co.strCODef) ? co.strCODef : co.strName,
                ShipRegId = co.ship.strRegID
            };

            Plugin.Instance.Network.Send(PacketType.WorldPartSync, pkt);
            LastSyncedEvent = $"Removed: {co.FriendlyName ?? pkt.TemplateName}";
            Plugin.Log.LogInfo($"[ConstructionSync] Sent DestroyPart {pkt.TemplateName} (ID={pkt.PartId}) on {pkt.ShipRegId}");
        }

        private void HandlePacket(NetEnvelope env)
        {
            if (!Enabled || CrewSim.objInstance == null || !CrewSim.objInstance.FinishedLoading) return;

            if (env.Type == PacketType.WorkTaskSync)
            {
                var pkt = JsonConvert.DeserializeObject<WorkTaskSyncPacket>(env.Payload);
                if (pkt != null) ApplyWorkTask(pkt);
            }
            else if (env.Type == PacketType.WorldPartSync)
            {
                var pkt = JsonConvert.DeserializeObject<WorldPartSyncPacket>(env.Payload);
                if (pkt != null) ApplyWorldPart(pkt);
            }
        }

        private void ApplyWorkTask(WorkTaskSyncPacket pkt)
        {
            var wm = CrewSim.objInstance.workManager;
            if (wm == null || string.IsNullOrEmpty(pkt.TargetCoId)) return;

            try
            {
                IsApplyingRemote = true;
                if (pkt.IsRemove)
                {
                    if (!string.IsNullOrEmpty(pkt.Duty) && !string.IsNullOrEmpty(pkt.Interaction))
                    {
                        wm.RemoveTask(pkt.Duty, pkt.Interaction, pkt.TargetCoId);
                    }
                    else
                    {
                        wm.RemoveTask(pkt.TargetCoId);
                    }
                    LastSyncedEvent = $"Remote removed order: {pkt.Duty}";
                }
                else
                {
                    var existing = wm.GetTask(pkt.TargetCoId, pkt.Interaction);
                    if (existing != null) return;

                    var task = new Task2
                    {
                        strDuty = pkt.Duty,
                        strInteraction = pkt.Interaction,
                        strName = pkt.TaskName,
                        strTargetCOID = pkt.TargetCoId,
                        strTileShip = pkt.TileShipRegId,
                        nTile = pkt.TileIndex,
                        bManual = pkt.IsManual
                    };
                    wm.AddTask(task, 1);
                    LastSyncedEvent = $"Remote order: {pkt.Duty} ({pkt.Interaction})";
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[ConstructionSync] Error applying WorkTaskSync: {ex}");
            }
            finally
            {
                IsApplyingRemote = false;
            }
        }

        private void ApplyWorldPart(WorldPartSyncPacket pkt)
        {
            if (string.IsNullOrEmpty(pkt.PartId)) return;

            try
            {
                IsApplyingRemote = true;
                switch (pkt.Action)
                {
                    case WorldPartAction.SpawnPlaceholder:
                        ApplySpawnPlaceholder(pkt);
                        break;
                    case WorldPartAction.CancelPlaceholder:
                        ApplyCancelPlaceholder(pkt);
                        break;
                    case WorldPartAction.SpawnPart:
                        ApplySpawnPart(pkt);
                        break;
                    case WorldPartAction.DestroyPart:
                        ApplyDestroyPart(pkt);
                        break;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[ConstructionSync] Error applying {pkt.Action} for {pkt.PartId}: {ex}");
            }
            finally
            {
                IsApplyingRemote = false;
            }
        }

        private void ApplySpawnPlaceholder(WorldPartSyncPacket pkt)
        {
            var existing = InventorySyncManager.FindCOByIdGlobal(pkt.PartId, pkt.ShipRegId);
            if (existing != null) return;

            var targetShip = !string.IsNullOrEmpty(pkt.ShipRegId) ? CrewSim.GetLoadedShipByRegId(pkt.ShipRegId) : null;
            if (targetShip == null || targetShip.ShipCO == null) return;
            if (string.IsNullOrEmpty(pkt.TemplateName)) return;

            CondOwner tempCursor = DataHandler.GetCondOwner(pkt.TemplateName, null);
            CondOwner tempAction = !string.IsNullOrEmpty(pkt.ActionCoName)
                ? DataHandler.GetCondOwner(pkt.ActionCoName, null)
                : null;

            if (tempCursor == null) return;

            try
            {
                var phCo = DataHandler.GetCOPlaceholder(tempCursor, tempAction ?? tempCursor, pkt.InstallInteraction);
                if (phCo == null) return;

                phCo.strID = pkt.PartId;
                var localPos = new Vector3(pkt.LocalX, pkt.LocalY, pkt.LocalZ);
                var euler = new Vector3(0f, 0f, pkt.RotZ);

                phCo.transform.SetParent(targetShip.ShipCO.transform, false);
                phCo.transform.localPosition = localPos;
                phCo.transform.localEulerAngles = euler;
                if (phCo.Item != null) phCo.Item.fLastRotation = pkt.RotZ;

                targetShip.AddCO(phCo, pkt.UpdateTiles);
                phCo.transform.localPosition = localPos;
                phCo.transform.localEulerAngles = euler;

                LastSyncedEvent = $"Remote blueprint: {pkt.TemplateName}";
                Plugin.Log.LogInfo($"[ConstructionSync] Applied SpawnPlaceholder {pkt.TemplateName} (ID={pkt.PartId}) on {pkt.ShipRegId}");
            }
            finally
            {
                if (tempCursor != null) tempCursor.Destroy();
                if (tempAction != null) tempAction.Destroy();
            }
        }

        private void ApplyCancelPlaceholder(WorldPartSyncPacket pkt)
        {
            var existing = InventorySyncManager.FindCOByIdGlobal(pkt.PartId, pkt.ShipRegId);
            if (existing == null) return;

            var ph = existing.GetComponent<Placeholder>();
            if (ph != null)
            {
                ph.Cancel(CrewSim.coPlayer);
            }
            else
            {
                ApplyDestroyPart(pkt);
            }
            LastSyncedEvent = $"Remote canceled blueprint: {pkt.PartId}";
        }

        private void ApplySpawnPart(WorldPartSyncPacket pkt)
        {
            var targetShip = !string.IsNullOrEmpty(pkt.ShipRegId) ? CrewSim.GetLoadedShipByRegId(pkt.ShipRegId) : null;
            if (targetShip == null || targetShip.ShipCO == null) return;

            var localPos = new Vector3(pkt.LocalX, pkt.LocalY, pkt.LocalZ);
            var euler = new Vector3(0f, 0f, pkt.RotZ);

            var existing = InventorySyncManager.FindCOByIdGlobal(pkt.PartId, pkt.ShipRegId);
            if (existing != null)
            {
                // Already exists (e.g. synced by DropToFloor) — ensure exact position & rotation match
                if (existing.objCOParent == null && existing.GetSlotParent() == null)
                {
                    if (existing.Item != null) existing.Item.fLastRotation = pkt.RotZ;
                    existing.transform.localPosition = localPos;
                    existing.transform.localEulerAngles = euler;
                }
                return;
            }

            if (string.IsNullOrEmpty(pkt.TemplateName)) return;

            var part = DataHandler.GetCondOwner(pkt.TemplateName, pkt.PartId);
            if (part == null) return;

            part.gameObject.SetActive(true);
            part.Visible = true;
            if (part.Item != null) part.Item.fLastRotation = pkt.RotZ;

            part.transform.SetParent(targetShip.ShipCO.transform, false);
            part.transform.localPosition = localPos;
            part.transform.localEulerAngles = euler;

            targetShip.AddCO(part, pkt.UpdateTiles);
            part.transform.localPosition = localPos;
            part.transform.localEulerAngles = euler;

            if (pkt.UpdateTiles)
            {
                targetShip.UpdatePower();
            }

            LastSyncedEvent = pkt.UpdateTiles
                ? $"Remote installed: {part.FriendlyName ?? pkt.TemplateName}"
                : $"Remote part: {part.FriendlyName ?? pkt.TemplateName}";
            Plugin.Log.LogInfo($"[ConstructionSync] Applied SpawnPart {pkt.TemplateName} (ID={pkt.PartId}, tiles={pkt.UpdateTiles}) on {pkt.ShipRegId}");
        }

        private void ApplyDestroyPart(WorldPartSyncPacket pkt)
        {
            var existing = InventorySyncManager.FindCOByIdGlobal(pkt.PartId, pkt.ShipRegId);
            if (existing == null) return;

            var wm = CrewSim.objInstance.workManager;
            if (wm != null)
            {
                wm.RemoveTask(existing.strID);
            }

            var ship = existing.ship;
            if (ship != null)
            {
                ship.RemoveCO(existing, true);
            }
            existing.Destroy();

            if (ship != null)
            {
                ship.UpdatePower();
            }

            LastSyncedEvent = $"Remote removed: {pkt.TemplateName ?? pkt.PartId}";
            Plugin.Log.LogInfo($"[ConstructionSync] Applied DestroyPart {pkt.TemplateName} (ID={pkt.PartId})");
        }
    }
}
