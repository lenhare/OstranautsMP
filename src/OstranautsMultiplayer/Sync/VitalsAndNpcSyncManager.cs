using System;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json;
using OstranautsMultiplayer.Network;
using UnityEngine;

namespace OstranautsMultiplayer.Sync
{
    /// <summary>
    /// Phase 5 (v0.7.3): Synchronizes player KO/death transitions (event-driven, zero animation stutter)
    /// and Host-authoritative nearby NPCs (within 16 tiles of players, delta-filtered at 5 Hz).
    /// </summary>
    public class VitalsAndNpcSyncManager : MonoBehaviour
    {
        public static bool IsApplyingRemoteVitals { get; private set; }
        public bool SyncVitalsEnabled { get; set; } = true;
        public bool SyncNpcsEnabled { get; set; } = true;
        public int SyncedNpcCount { get; private set; }

        private const float NpcSyncInterval = 0.20f; // 5 Hz (lightweight, zero stutter)
        private const float NpcSyncRadiusSq = 16f * 16f; // Only NPCs within 16 tiles of P1 or P2
        private const float NpcLerpSpeed = 10f;

        private static MethodInfo _koMethod;
        private static bool _koResolved;

        private float _npcTimer;
        private bool _hasSentInitialVitals;
        private bool _lastLocalAlive = true;
        private bool _lastLocalUnconscious;

        private readonly Dictionary<string, NpcStateData> _lastSentNpcs = new Dictionary<string, NpcStateData>();
        private readonly Dictionary<string, NpcStateData> _remoteNpcTargets = new Dictionary<string, NpcStateData>();
        private readonly Dictionary<string, CondOwner> _remoteNpcCache = new Dictionary<string, CondOwner>();
        private static readonly HashSet<string> _hostControlledNpcIds = new HashSet<string>();

        public static bool IsHostControlledNpc(CondOwner co)
        {
            if (co == null || string.IsNullOrEmpty(co.strID)) return false;
            if (Plugin.Instance == null || Plugin.Instance.Network == null) return false;
            var net = Plugin.Instance.Network;
            if (!net.IsConnected || net.Role != NetworkRole.Client) return false;

            var local = CrewSyncManager.GetLocalControlledCrew();
            if (local != null && co == local) return false;
            if (co == CrewSim.coPlayer || co.IsPlayerOrCrew || co.strID == CrewSyncManager.DefaultP2CrewId)
                return false;

            return _hostControlledNpcIds.Contains(co.strID);
        }

        private void Start()
        {
            var net = Plugin.Instance.Network;
            net.OnPacketReceived += HandlePacket;
            net.OnDisconnected += _ =>
            {
                _lastSentNpcs.Clear();
                _remoteNpcTargets.Clear();
                _remoteNpcCache.Clear();
                _hostControlledNpcIds.Clear();
                _hasSentInitialVitals = false;
                SyncedNpcCount = 0;
            };
        }

        private void Update()
        {
            var net = Plugin.Instance.Network;
            if (net == null || !net.IsConnected || CrewSim.objInstance == null || !CrewSim.objInstance.FinishedLoading)
                return;

            // 1. Event-driven player vitals sync (only sends on KO / Death / Revive transitions)
            if (SyncVitalsEnabled)
            {
                var localCrew = CrewSyncManager.GetLocalControlledCrew();
                if (localCrew != null)
                {
                    bool alive = localCrew.bAlive;
                    bool unconscious = localCrew.HasCond("Unconscious");
                    if (!_hasSentInitialVitals || alive != _lastLocalAlive || unconscious != _lastLocalUnconscious)
                    {
                        _hasSentInitialVitals = true;
                        _lastLocalAlive = alive;
                        _lastLocalUnconscious = unconscious;
                        SendLocalVitals(localCrew, alive, unconscious);
                    }
                }
            }

            // 2. Host broadcasts nearby NPCs (within 16 tiles of P1 or P2) at 5 Hz with delta filtering
            if (SyncNpcsEnabled && net.Role == NetworkRole.Host)
            {
                _npcTimer += Time.unscaledDeltaTime;
                if (_npcTimer >= NpcSyncInterval)
                {
                    _npcTimer = 0f;
                    SendHostNpcBatch();
                }
            }
        }

        private void LateUpdate()
        {
            var net = Plugin.Instance.Network;
            if (net == null || !net.IsConnected || net.Role != NetworkRole.Client) return;
            if (!SyncNpcsEnabled || CrewSim.objInstance == null || !CrewSim.objInstance.FinishedLoading) return;

            ApplyRemoteNpcStates();
        }

        private void SendLocalVitals(CondOwner localCrew, bool alive, bool unconscious)
        {
            var pkt = new CrewVitalsPacket
            {
                CrewId = localCrew.strID,
                IsAlive = alive,
                IsUnconscious = unconscious,
                AnimStateId = localCrew.GetAnimState()
            };

            Plugin.Instance.Network.Send(PacketType.CrewVitalsSync, pkt);
            Plugin.Log.LogInfo($"[VitalsSync] Sent vitals for {localCrew.strID}: Alive={alive}, KO={unconscious}");
        }

        private void SendHostNpcBatch()
        {
            var p1 = CrewSim.coPlayer;
            var sync = Plugin.Instance.CrewSync;
            CondOwner p2 = (sync != null && !string.IsNullOrEmpty(sync.AssignedRemoteCrewId))
                ? CrewSyncManager.FindCrewById(sync.AssignedRemoteCrewId)
                : null;

            var activeShips = new HashSet<Ship>();
            if (p1 != null && p1.ship != null) activeShips.Add(p1.ship);
            if (p2 != null && p2.ship != null) activeShips.Add(p2.ship);

            if (activeShips.Count == 0)
            {
                SyncedNpcCount = 0;
                return;
            }

            var batch = new List<NpcStateData>();
            int nearbyTotal = 0;

            foreach (var ship in activeShips)
            {
                var people = ship.GetPeople(false);
                if (people == null) continue;

                for (int i = 0; i < people.Count; i++)
                {
                    var co = people[i];
                    if (co == null || string.IsNullOrEmpty(co.strID)) continue;
                    if (co == p1 || co == p2 || co.IsPlayerOrCrew || co.strID == CrewSyncManager.DefaultP2CrewId) continue;

                    // Only sync NPCs near P1 or P2 (prevents flooding network with 80+ distant station NPCs)
                    bool nearPlayer = false;
                    var pos = co.transform.localPosition;
                    if (p1 != null && p1.ship == ship && (p1.transform.localPosition - pos).sqrMagnitude <= NpcSyncRadiusSq)
                        nearPlayer = true;
                    else if (p2 != null && p2.ship == ship && (p2.transform.localPosition - pos).sqrMagnitude <= NpcSyncRadiusSq)
                        nearPlayer = true;

                    if (!nearPlayer) continue;
                    nearbyTotal++;

                    float rotZ = co.transform.localEulerAngles.z;
                    int anim = co.GetAnimState();
                    bool alive = co.bAlive;
                    bool ko = co.HasCond("Unconscious");

                    // Delta check: skip unchanged stationary NPCs
                    if (_lastSentNpcs.TryGetValue(co.strID, out var prev)
                        && prev.ShipRegId == ship.strRegID
                        && Mathf.Abs(prev.LocalX - pos.x) < 0.05f
                        && Mathf.Abs(prev.LocalY - pos.y) < 0.05f
                        && Mathf.Abs(Mathf.DeltaAngle(prev.RotZ, rotZ)) < 3f
                        && prev.AnimStateId == anim
                        && prev.IsAlive == alive
                        && prev.IsUnconscious == ko)
                    {
                        continue;
                    }

                    var data = new NpcStateData
                    {
                        NpcId = co.strID,
                        ShipRegId = ship.strRegID,
                        LocalX = pos.x,
                        LocalY = pos.y,
                        RotZ = rotZ,
                        AnimStateId = anim,
                        IsAlive = alive,
                        IsUnconscious = ko
                    };
                    _lastSentNpcs[co.strID] = data;
                    batch.Add(data);
                }
            }

            SyncedNpcCount = nearbyTotal;
            if (batch.Count > 0)
            {
                Plugin.Instance.Network.Send(PacketType.NpcBatchState, new NpcBatchStatePacket { Npcs = batch });
            }
        }

        private void HandlePacket(NetEnvelope env)
        {
            if (CrewSim.objInstance == null || !CrewSim.objInstance.FinishedLoading) return;

            if (env.Type == PacketType.CrewVitalsSync && SyncVitalsEnabled)
            {
                var pkt = JsonConvert.DeserializeObject<CrewVitalsPacket>(env.Payload);
                if (pkt != null) ApplyRemoteVitals(pkt);
            }
            else if (env.Type == PacketType.NpcBatchState && SyncNpcsEnabled)
            {
                var pkt = JsonConvert.DeserializeObject<NpcBatchStatePacket>(env.Payload);
                if (pkt != null && pkt.Npcs != null)
                {
                    for (int i = 0; i < pkt.Npcs.Count; i++)
                    {
                        var npc = pkt.Npcs[i];
                        if (npc == null || string.IsNullOrEmpty(npc.NpcId)) continue;
                        _hostControlledNpcIds.Add(npc.NpcId);
                        _remoteNpcTargets[npc.NpcId] = npc;
                    }
                    SyncedNpcCount = _remoteNpcTargets.Count;
                }
            }
        }

        private void ApplyRemoteVitals(CrewVitalsPacket pkt)
        {
            if (string.IsNullOrEmpty(pkt.CrewId)) return;
            var local = CrewSyncManager.GetLocalControlledCrew();
            if (local != null && local.strID == pkt.CrewId) return;

            var target = CrewSyncManager.FindCrewById(pkt.CrewId) ?? InventorySyncManager.FindCOByIdGlobal(pkt.CrewId);
            if (target == null) return;

            ApplyLifeState(target, pkt.IsAlive, pkt.IsUnconscious);
        }

        private void ApplyRemoteNpcStates()
        {
            foreach (var kvp in _remoteNpcTargets)
            {
                var state = kvp.Value;
                if (!_remoteNpcCache.TryGetValue(state.NpcId, out var co) || co == null)
                {
                    co = InventorySyncManager.FindCOByIdGlobal(state.NpcId, state.ShipRegId);
                    if (co == null) continue;
                    _remoteNpcCache[state.NpcId] = co;
                }

                // Handle ship transitions for NPCs
                if (!string.IsNullOrEmpty(state.ShipRegId))
                {
                    string curShipId = co.ship != null ? co.ship.strRegID : string.Empty;
                    if (curShipId != state.ShipRegId)
                    {
                        var targetShip = CrewSim.GetLoadedShipByRegId(state.ShipRegId);
                        if (targetShip != null)
                        {
                            targetShip.AddCO(co, false);
                            co.transform.localPosition = new Vector3(state.LocalX, state.LocalY, co.transform.localPosition.z);
                        }
                    }
                }

                var targetPos = new Vector3(state.LocalX, state.LocalY, co.transform.localPosition.z);
                var currentPos = co.transform.localPosition;
                if (Vector3.Distance(currentPos, targetPos) > 4f)
                {
                    co.transform.localPosition = targetPos;
                }
                else
                {
                    co.transform.localPosition = Vector3.Lerp(currentPos, targetPos, Time.unscaledDeltaTime * NpcLerpSpeed);
                }

                var euler = co.transform.localEulerAngles;
                euler.z = Mathf.LerpAngle(euler.z, state.RotZ, Time.unscaledDeltaTime * NpcLerpSpeed);
                co.transform.localEulerAngles = euler;

                if (co.GetAnimState() != state.AnimStateId)
                {
                    co.SetAnimState(state.AnimStateId);
                }

                if (co.bAlive != state.IsAlive || co.HasCond("Unconscious") != state.IsUnconscious)
                {
                    ApplyLifeState(co, state.IsAlive, state.IsUnconscious);
                }
            }
        }

        private static void ApplyLifeState(CondOwner target, bool isAlive, bool isUnconscious)
        {
            if (target == null) return;
            if (target.bAlive == isAlive && target.HasCond("Unconscious") == isUnconscious) return;

            try
            {
                IsApplyingRemoteVitals = true;
                InventorySyncManager.SuppressBroadcast = true;

                if (!isAlive && target.bAlive)
                {
                    target.Kill = true;
                    Plugin.Log.LogInfo($"[VitalsSync] Remote death applied to {target.FriendlyName ?? target.strID}");
                }
                else if (isAlive && !target.bAlive)
                {
                    target.Kill = false;
                }

                if (isAlive)
                {
                    bool curUnconscious = target.HasCond("Unconscious");
                    if (isUnconscious && !curUnconscious)
                    {
                        InvokeKO(target);
                        Plugin.Log.LogInfo($"[VitalsSync] Remote KO applied to {target.FriendlyName ?? target.strID}");
                    }
                    else if (!isUnconscious && curUnconscious)
                    {
                        target.ZeroCondAmount("Unconscious");
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[VitalsSync] Error applying life state to {target.strID}: {ex}");
            }
            finally
            {
                InventorySyncManager.SuppressBroadcast = false;
                IsApplyingRemoteVitals = false;
            }
        }

        private static void InvokeKO(CondOwner target)
        {
            if (!_koResolved)
            {
                _koResolved = true;
                _koMethod = typeof(CondOwner).GetMethod("KO", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            }
            if (_koMethod != null)
            {
                _koMethod.Invoke(target, null);
            }
            else
            {
                target.AddCondAmount("Unconscious", 1.0, 0.0, 0f);
            }
        }
    }
}
