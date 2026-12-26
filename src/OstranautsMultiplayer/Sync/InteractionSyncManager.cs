using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using OstranautsMultiplayer.Network;
using UnityEngine;

namespace OstranautsMultiplayer.Sync
{
    /// <summary>
    /// Phase 2: Replicates player interactions (doors, switches, items, consoles, tools) between peers.
    /// </summary>
    public class InteractionSyncManager : MonoBehaviour
    {
        public static bool IsApplyingRemoteInteraction { get; private set; }
        public bool Enabled { get; set; } = true;
        public string LastSyncedInteraction { get; private set; } = "-";

        private readonly Dictionary<string, float> _recentSent = new Dictionary<string, float>();
        private const float DuplicateWindowSeconds = 0.6f;

        // System, encounter, tutorial, and pure-movement interactions must NOT be replicated as player actions.
        private static readonly string[] IgnoredPrefixes =
        {
            "Sys",
            "ENC",
            "Tut",
            "Plot",
            "Dialog",
            "ActWalk",
            "Walk",
            "Move",
            "Idle",
            "Stand",
            "AI",
            "Auto",
            "CancelAction",
            "Inventory",
            "STK",
            "Social",
            "Pickup",
            "Drop",
            "ACTInstall",
            "ACTUninstall",
            "ACTDeconstruct",
            "ACTDemolish",
            "ItmInsta"
        };

        public static bool ShouldIgnoreInteraction(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            for (int i = 0; i < IgnoredPrefixes.Length; i++)
            {
                if (name.StartsWith(IgnoredPrefixes[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private void Start()
        {
            Plugin.Instance.Network.OnPacketReceived += HandlePacket;
        }

        public void BroadcastLocalInteraction(CondOwner actor, CondOwner target, Interaction interaction, bool isInsert, bool isUrgent)
        {
            if (!Enabled || IsApplyingRemoteInteraction) return;
            var net = Plugin.Instance.Network;
            if (net == null || !net.IsConnected) return;
            if (actor == null || interaction == null || string.IsNullOrEmpty(interaction.strName)) return;

            if (ShouldIgnoreInteraction(interaction.strName))
                return;

            string dedupeKey = $"{actor.strID}|{target?.strID}|{interaction.strName}";
            float now = Time.unscaledTime;
            if (_recentSent.TryGetValue(dedupeKey, out float lastSent) && (now - lastSent) < DuplicateWindowSeconds)
                return;
            _recentSent[dedupeKey] = now;

            var pkt = new InteractionOrderPacket
            {
                ActorCrewId = actor.strID,
                TargetId = target != null ? target.strID : string.Empty,
                TargetName = target != null ? target.strName : string.Empty,
                TargetShipRegId = target != null && target.ship != null ? target.ship.strRegID : (actor.ship != null ? actor.ship.strRegID : string.Empty),
                TargetLocalX = target != null ? target.transform.localPosition.x : 0f,
                TargetLocalY = target != null ? target.transform.localPosition.y : 0f,
                InteractionName = interaction.strName,
                IsInsert = isInsert,
                IsUrgent = isUrgent
            };

            net.Send(PacketType.InteractionOrder, pkt);
            LastSyncedInteraction = $"Enviou: {interaction.strName} -> {(target != null ? (target.FriendlyName ?? target.strName) : "self")}";
            Plugin.Log.LogInfo($"[InteractionSync] {LastSyncedInteraction} (TargetID={pkt.TargetId})");
        }

        private void HandlePacket(NetEnvelope env)
        {
            if (!Enabled || env.Type != PacketType.InteractionOrder) return;
            if (CrewSim.objInstance == null) return;

            var pkt = JsonConvert.DeserializeObject<InteractionOrderPacket>(env.Payload);
            if (pkt == null || string.IsNullOrEmpty(pkt.InteractionName)) return;

            var actor = CrewSyncManager.FindCrewById(pkt.ActorCrewId);
            if (actor == null)
            {
                Plugin.Log.LogWarning($"[InteractionSync] Ator não encontrado: {pkt.ActorCrewId}");
                return;
            }

            CondOwner target = FindTargetCO(pkt, actor);
            Interaction interaction = ResolveInteraction(actor, target, pkt.InteractionName);
            if (interaction == null)
            {
                Plugin.Log.LogWarning($"[InteractionSync] Interação '{pkt.InteractionName}' não encontrada para {actor.strID} -> {pkt.TargetId}.");
                return;
            }

            try
            {
                IsApplyingRemoteInteraction = true;
                actor.QueueInteraction(target, interaction, pkt.IsInsert, pkt.IsUrgent);
                LastSyncedInteraction = $"Recebeu: {pkt.InteractionName} -> {(target != null ? (target.FriendlyName ?? target.strName) : "self")}";
                Plugin.Log.LogInfo($"[InteractionSync] {LastSyncedInteraction}");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[InteractionSync] Erro ao aplicar '{pkt.InteractionName}': {ex}");
            }
            finally
            {
                IsApplyingRemoteInteraction = false;
            }
        }

        private static CondOwner FindTargetCO(InteractionOrderPacket pkt, CondOwner actor)
        {
            if (string.IsNullOrEmpty(pkt.TargetId))
                return null;

            if (pkt.TargetId == actor.strID)
                return actor;

            // 1. Direct lookup on the reported ship
            if (!string.IsNullOrEmpty(pkt.TargetShipRegId))
            {
                var ship = CrewSim.GetLoadedShipByRegId(pkt.TargetShipRegId);
                if (ship != null)
                {
                    var found = ship.GetCOByID(pkt.TargetId);
                    if (found != null) return found;
                }
            }

            // 2. Direct lookup across all loaded ships
            var ships = CrewSim.GetAllLoadedShips();
            if (ships != null)
            {
                for (int i = 0; i < ships.Count; i++)
                {
                    var s = ships[i];
                    if (s == null) continue;
                    var found = s.GetCOByID(pkt.TargetId);
                    if (found != null) return found;
                }
            }

            // 3. Crew lookup (e.g., interacting with another crew member)
            var crewTarget = CrewSyncManager.FindCrewById(pkt.TargetId);
            if (crewTarget != null) return crewTarget;

            // 4. Fallback: find closest matching CO by strName near (TargetLocalX, TargetLocalY) on TargetShip
            if (!string.IsNullOrEmpty(pkt.TargetShipRegId) && !string.IsNullOrEmpty(pkt.TargetName))
            {
                var ship = CrewSim.GetLoadedShipByRegId(pkt.TargetShipRegId);
                if (ship != null && ship.ShipCO != null)
                {
                    var worldPos = ship.ShipCO.transform.TransformPoint(new Vector3(pkt.TargetLocalX, pkt.TargetLocalY, 0f));
                    var candidates = new List<CondOwner>();
                    ship.GetCOsAtWorldCoords1(new Vector2(worldPos.x, worldPos.y), null, true, true, candidates);
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        if (candidates[i] != null && candidates[i].strName == pkt.TargetName)
                            return candidates[i];
                    }
                }
            }

            return null;
        }

        private static Interaction ResolveInteraction(CondOwner actor, CondOwner target, string interactionName)
        {
            // Prefer CrewSim.GetAvailActionsForCO because it binds context & references cleanly
            if (target != null)
            {
                var avail = CrewSim.GetAvailActionsForCO(actor, target);
                if (avail != null)
                {
                    for (int i = 0; i < avail.Count; i++)
                    {
                        if (avail[i] != null && avail[i].Ia != null && avail[i].Ia.strName == interactionName)
                            return avail[i].Ia;
                    }
                }
            }

            // Fallback to DataHandler.GetInteraction
            return DataHandler.GetInteraction(interactionName, null, false);
        }
    }
}
