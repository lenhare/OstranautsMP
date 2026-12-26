using System;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json;
using OstranautsMultiplayer.Network;
using UnityEngine;

namespace OstranautsMultiplayer.Sync
{
    /// <summary>
    /// Phase 5 (v0.7.2): Synchronizes player vitals (KO, death, key physiological conditions)
    /// and Host-authoritative NPC positions/animations/life states on active player ships/stations.
    /// </summary>
    public class VitalsAndNpcSyncManager : MonoBehaviour
    {
        public static bool IsApplyingRemoteVitals { get; private set; }
        public bool SyncVitalsEnabled { get; set; } = true;
        public bool SyncNpcsEnabled { get; set; } = true;
        public int SyncedNpcCount { get; private set; }

        private const float VitalsSyncInterval = 1.0f;
        private const float NpcSyncInterval = 0.10f; // 10 Hz
        private const float NpcLerpSpeed = 12f;

        private static readonly string[] TrackedVitalConditions =
        {
            "Unconscious",
            "IsDead",
            "StatBlood",
            "StatOxygen",
            "StatPain",
            "StatSleep",
            "StatFood",
            "StatHydration"
        };

        private static MethodInfo _koMethod;
        private static bool _koResolved;

        private float _vitalsTimer;
        private float _npcTimer;
        private bool _lastLocalAlive = true;
        private bool _lastLocalUnconscious;

        private readonly Dictionary<string, NpcStateData> _remoteNpcTargets = new Dictionary<string, NpcStateData>();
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

            if (_hostControlledNpcIds.Contains(co.strID))
                return true;

            // On the Client, any non-player human/robot NPC on a loaded ship is Host-authoritative
            return co.HasCond("IsHuman") || co.HasCond("IsRobot");
        }

        private void Start()
        {
            var net = Plugin.Instance.Network;
            net.OnPacketReceived += HandlePacket;
            net.OnDisconnected += _ =>
            {
                _remoteNpcTargets.Clear();
                _hostControlledNpcIds.Clear();
                SyncedNpcCount = 0;
            };
        }

        private void Update()
        {
            var net = Plugin.Instance.Network;
            if (net == null || !net.IsConnected || CrewSim.objInstance == null || !CrewSim.objInstance.FinishedLoading)
                return;

            // 1. Sync local player vitals (immediate on KO/Death transition, plus 1 Hz heartbeat)
            if (SyncVitalsEnabled)
            {
                var localCrew = CrewSyncManager.GetLocalControlledCrew();
                if (localCrew != null)
                {
                    bool alive = localCrew.bAlive;
                    bool unconscious = localCrew.HasCond("Unconscious");
                    bool stateChanged = (alive != _lastLocalAlive) || (unconscious != _lastLocalUnconscious);

                    _vitalsTimer += Time.unscaledDeltaTime;
                    if (stateChanged || _vitalsTimer >= VitalsSyncInterval)
                    {
                        _vitalsTimer = 0f;
                        _lastLocalAlive = alive;
                        _lastLocalUnconscious = unconscious;
                        SendLocalVitals(localCrew);
                    }
                }
            }

            // 2. Host broadcasts NPCs on ships occupied by players at 10 Hz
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

        private void SendLocalVitals(CondOwner localCrew)
        {
            var conds = new Dictionary<string, double>();
            for (int i = 0; i < TrackedVitalConditions.Length; i++)
            {
                string c = TrackedVitalConditions[i];
                double val = localCrew.GetCondAmount(c);
                if (val > 0.0001 || c == "Unconscious" || c == "IsDead")
                {
                    conds[c] = val;
                }
            }

            var pkt = new CrewVitalsPacket
            {
                CrewId = localCrew.strID,
                IsAlive = localCrew.bAlive,
                IsUnconscious = localCrew.HasCond("Unconscious"),
                AnimStateId = localCrew.GetAnimState(),
                Conditions = conds
            };

            Plugin.Instance.Network.Send(PacketType.CrewVitalsSync, pkt);
        }

        private void SendHostNpcBatch()
        {
            var activeShips = new HashSet<Ship>();
            var p1 = CrewSim.coPlayer;
            if (p1 != null && p1.ship != null) activeShips.Add(p1.ship);

            var sync = Plugin.Instance.CrewSync;
            if (sync != null && !string.IsNullOrEmpty(sync.AssignedRemoteCrewId))
            {
                var p2 = CrewSyncManager.FindCrewById(sync.AssignedRemoteCrewId);
                if (p2 != null && p2.ship != null) activeShips.Add(p2.ship);
            }

            if (activeShips.Count == 0)
            {
                SyncedNpcCount = 0;
                return;
            }

            var batch = new List<NpcStateData>();
            foreach (var ship in activeShips)
            {
                var people = ship.GetPeople(false);
                if (people == null) continue;

                for (int i = 0; i < people.Count; i++)
                {
                    var co = people[i];
                    if (co == null || string.IsNullOrEmpty(co.strID)) continue;
                    if (co == p1 || co.IsPlayerOrCrew || co.strID == CrewSyncManager.DefaultP2CrewId) continue;
                    if (sync != null && co.strID == sync.AssignedRemoteCrewId) continue;

                    var pos = co.transform.localPosition;
                    batch.Add(new NpcStateData
                    {
                        NpcId = co.strID,
                        ShipRegId = ship.strRegID,
                        LocalX = pos.x,
                        LocalY = pos.y,
                        RotZ = co.transform.localEulerAngles.z,
                        AnimStateId = co.GetAnimState(),
                        IsAlive = co.bAlive,
                        IsUnconscious = co.HasCond("Unconscious")
                    });
                }
            }

            SyncedNpcCount = batch.Count;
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
                    SyncedNpcCount = pkt.Npcs.Count;
                    for (int i = 0; i < pkt.Npcs.Count; i++)
                    {
                        var npc = pkt.Npcs[i];
                        if (npc == null || string.IsNullOrEmpty(npc.NpcId)) continue;
                        _hostControlledNpcIds.Add(npc.NpcId);
                        _remoteNpcTargets[npc.NpcId] = npc;
                    }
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

            ApplyLifeState(target, pkt.IsAlive, pkt.IsUnconscious, pkt.Conditions);
        }

        private void ApplyRemoteNpcStates()
        {
            foreach (var kvp in _remoteNpcTargets)
            {
                var state = kvp.Value;
                var co = InventorySyncManager.FindCOByIdGlobal(state.NpcId, state.ShipRegId);
                if (co == null) continue;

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
                    ApplyLifeState(co, state.IsAlive, state.IsUnconscious, null);
                }
            }
        }

        private static void ApplyLifeState(CondOwner target, bool isAlive, bool isUnconscious, Dictionary<string, double> conditions)
        {
            if (target == null) return;

            try
            {
                IsApplyingRemoteVitals = true;
                InventorySyncManager.SuppressBroadcast = true;

                if (conditions != null)
                {
                    foreach (var kv in conditions)
                    {
                        if (kv.Key == "IsDead" || kv.Key == "Unconscious") continue;
                        double cur = target.GetCondAmount(kv.Key);
                        if (Math.Abs(cur - kv.Value) > 0.05)
                        {
                            target.SetCondAmount(kv.Key, kv.Value, 0.0);
                        }
                    }
                }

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
