using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using OstranautsMultiplayer.Network;
using UnityEngine;

namespace OstranautsMultiplayer.Sync
{
    /// <summary>
    /// Synchronizes crew spawning, control assignment, cross-ship movement, and animations.
    /// </summary>
    public class CrewSyncManager : MonoBehaviour
    {
        public const string DefaultP2CrewId = "MP_Player2";

        private const float SyncIntervalSeconds = 0.05f; // 20 Hz
        private const float LerpSpeed = 14f;

        public static bool IsModSwitchingCrew { get; private set; }
        public string AssignedRemoteCrewId { get; private set; } = string.Empty;
        public string AssignedLocalCrewId { get; private set; } = string.Empty;

        private float _syncTimer;
        private float _reacquireTimer;
        private readonly Dictionary<string, CrewTransformStatePacket> _remoteTargets = new Dictionary<string, CrewTransformStatePacket>();
        private static readonly HashSet<string> _remoteControlledIds = new HashSet<string>();

        // Cached crew lookup to avoid calling FindObjectsByType inside OnGUI/LateUpdate (prevents FPS drops)
        private static readonly List<CondOwner> _cachedCrewList = new List<CondOwner>();
        private static readonly Dictionary<string, CondOwner> _cachedCrewById = new Dictionary<string, CondOwner>();
        private static float _lastCrewCacheTime = -10f;
        private const float CrewCacheIntervalSeconds = 1.0f;

        public static void InvalidateCrewCache()
        {
            _lastCrewCacheTime = -10f;
        }

        private static void EnsureCrewCacheFresh()
        {
            float now = Time.unscaledTime;
            if (now - _lastCrewCacheTime < CrewCacheIntervalSeconds && _cachedCrewList.Count > 0)
                return;

            _lastCrewCacheTime = now;
            _cachedCrewList.Clear();
            _cachedCrewById.Clear();

            void TryAdd(CondOwner co)
            {
                if (co == null) return;
                string id = co.strID ?? co.GetInstanceID().ToString();
                if (!_cachedCrewById.ContainsKey(id))
                {
                    _cachedCrewById[id] = co;
                    _cachedCrewList.Add(co);
                }
            }

            TryAdd(CrewSim.coPlayer);
            TryAdd(CrewSim.GetSelectedCrew());

            var company = CrewSim.coPlayer != null ? CrewSim.coPlayer.Company : null;
            if (company != null)
            {
                var members = company.GetCrewMembers(null);
                if (members != null)
                {
                    for (int i = 0; i < members.Count; i++)
                        TryAdd(members[i]);
                }
            }

            if (CrewSim.aCrew != null)
            {
                for (int i = 0; i < CrewSim.aCrew.Count; i++)
                    TryAdd(CrewSim.aCrew[i]);
            }

            var allCrews = UnityEngine.Object.FindObjectsByType<Crew>(FindObjectsSortMode.None);
            if (allCrews != null)
            {
                for (int i = 0; i < allCrews.Length; i++)
                {
                    var co = allCrews[i] != null ? allCrews[i].GetComponent<CondOwner>() : null;
                    if (co != null && (co.IsPlayerOrCrew || co.strID == DefaultP2CrewId))
                    {
                        TryAdd(co);
                    }
                }
            }
        }

        private static readonly FieldInfo CrewFacePartsField = AccessTools.Field(typeof(Crew), "aFaceParts");

        public static void ConfigureAsPlayerControlled(CondOwner co)
        {
            if (co == null) return;
            co.AddCondAmount("IsPlayer", 1.0, 0.0, 0f);
            co.AddCondAmount("IsPlayerCrew", 1.0, 0.0, 0f);
            co.AddCondAmount("IsAIManual", 1.0, 0.0, 0f);
            co.ZeroCondAmount("IsNPC");
            co.ZeroCondAmount("IsFollowCommand");
        }

        public static CondOwner GetLocalControlledCrew()
        {
            var selected = CrewSim.GetSelectedCrew();
            return selected != null ? selected : CrewSim.coPlayer;
        }

        public static bool IsRemoteControlled(CondOwner co)
        {
            if (co == null || string.IsNullOrEmpty(co.strID)) return false;
            // Never block the currently active local player character
            var local = GetLocalControlledCrew();
            if (local != null && co == local) return false;
            return _remoteControlledIds.Contains(co.strID);
        }

        private void Start()
        {
            var net = Plugin.Instance.Network;
            net.OnPacketReceived += HandlePacket;
            net.OnPeerConnected += HandlePeerConnected;
            net.OnDisconnected += _ =>
            {
                _remoteTargets.Clear();
                _remoteControlledIds.Clear();
            };
        }

        private void HandlePeerConnected()
        {
            var net = Plugin.Instance.Network;
            if (net.Role == NetworkRole.Host && !string.IsNullOrEmpty(AssignedRemoteCrewId))
            {
                var existing = FindCrewById(AssignedRemoteCrewId);
                if (existing != null)
                {
                    SendSpawnAndAssign(existing);
                }
                else
                {
                    SendCrewAssignment(AssignedRemoteCrewId);
                }
            }
        }

        /// <summary>
        /// Spawns a new crew member next to the Host's player character and assigns it to Player 2.
        /// </summary>
        public CondOwner SpawnCrewForP2(string crewName = "Player 2")
        {
            if (CrewSim.objInstance == null || CrewSim.coPlayer == null)
            {
                Plugin.Log.LogWarning("Não é possível spawnar P2: CrewSim ou coPlayer nulo.");
                return null;
            }

            var existing = FindCrewById(DefaultP2CrewId);
            if (existing != null)
            {
                AssignRemoteCrew(existing);
                return existing;
            }

            var hostShip = CrewSim.coPlayer.ship;
            if (hostShip == null)
            {
                Plugin.Log.LogWarning("Não é possível spawnar P2: nave do jogador é nula.");
                return null;
            }

            var spawned = SpawnCrewOnShip(hostShip, CrewSim.coPlayer.transform.localPosition, DefaultP2CrewId, crewName);
            if (spawned != null)
            {
                AssignRemoteCrew(spawned);
                SendSpawnAndAssign(spawned);
            }
            return spawned;
        }

        private CondOwner SpawnCrewOnShip(Ship ship, Vector3 localPos, string crewId, string crewName, string bodyType = null, string[] faceParts = null)
        {
            InventorySyncManager.SuppressBroadcast = true;
            try
            {
                Vector3 worldPos = ship.ShipCO != null
                    ? ship.ShipCO.transform.TransformPoint(localPos)
                    : (CrewSim.coPlayer != null ? CrewSim.coPlayer.transform.position : localPos);
                Tile tile = ship.GetTileAtWorldCoords1(worldPos.x, worldPos.y, true, false);
                if (tile == null && CrewSim.coPlayer != null)
                {
                    var pPos = CrewSim.coPlayer.tfVector2Position;
                    tile = ship.GetTileAtWorldCoords1(pPos.x, pPos.y, true, false);
                }

                if (tile == null)
                {
                    Plugin.Log.LogWarning($"Tile nulo ao tentar spawnar {crewId} na nave {ship.strRegID}.");
                    return null;
                }

                CondOwner newCrew = CrewSim.objInstance.GetRandomCrew(tile);
                if (newCrew == null)
                {
                    Plugin.Log.LogWarning("CrewSim.GetRandomCrew retornou nulo.");
                    return null;
                }

                // CondOwner.strID setter already updates Ship.ChangeCOID, DataHandler.mapCOs, WorkManager, and Company!
                newCrew.strID = crewId;
                newCrew.IsPlayerOrCrew = true;
                // Mark P2 as a real player-controlled character with manual AI so NPC/AutoTask AI never takes over
                ConfigureAsPlayerControlled(newCrew);

                if (!string.IsNullOrEmpty(crewName))
                {
                    newCrew.strNameFriendly = crewName;
                    if (newCrew.Crew != null)
                        newCrew.Crew.strNameGiven = crewName;
                }

                // Sync body & face appearance from Host so both players see the exact same character
                if (newCrew.Crew != null && !string.IsNullOrEmpty(bodyType) && faceParts != null && faceParts.Length > 0)
                {
                    newCrew.Crew.SetBodyFaceSkin(bodyType, faceParts, true);
                }

                // Register P2 in the player's company so CycleCrew, Roster, and Airlock permissions work natively!
                var company = CrewSim.coPlayer != null ? CrewSim.coPlayer.Company : null;
                if (company != null)
                {
                    newCrew.Company = company;
                    company.AddNewMember(newCrew.strID);
                    company.SetPermissionAirlock(newCrew.strID, true);
                    company.SetPermissionShore(newCrew.strID, true);
                }

                newCrew.transform.localPosition = localPos;
                newCrew.AICancelAll(null);
                InvalidateCrewCache();

                Plugin.Log.LogInfo($"Tripulante '{crewName}' (ID: {crewId}) spawnado na nave {ship.strRegID}.");
                return newCrew;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Erro ao spawnar tripulante {crewId}: {ex}");
                return null;
            }
            finally
            {
                InventorySyncManager.SuppressBroadcast = false;
            }
        }

        public void AssignRemoteCrew(CondOwner crewMember)
        {
            if (crewMember == null) return;

            if (!string.IsNullOrEmpty(AssignedRemoteCrewId))
                _remoteControlledIds.Remove(AssignedRemoteCrewId);

            AssignedRemoteCrewId = crewMember.strID;
            _remoteControlledIds.Add(crewMember.strID);
            crewMember.AICancelAll(null);

            SendSpawnAndAssign(crewMember);
        }

        private void SendSpawnAndAssign(CondOwner crewMember)
        {
            var net = Plugin.Instance.Network;
            if (net.Role != NetworkRole.Host || !net.IsConnected || crewMember == null) return;

            var pos = crewMember.transform.localPosition;
            string bodyType = Crew.GetBodyType(crewMember);
            string[] faceParts = crewMember.Crew != null && CrewFacePartsField != null
                ? CrewFacePartsField.GetValue(crewMember.Crew) as string[]
                : null;

            net.Send(PacketType.SpawnCrew, new SpawnCrewPacket
            {
                CrewId = crewMember.strID,
                CrewName = !string.IsNullOrEmpty(crewMember.FriendlyName) ? crewMember.FriendlyName : crewMember.strName,
                BodyType = bodyType,
                FaceParts = faceParts,
                ShipRegId = crewMember.ship != null ? crewMember.ship.strRegID : string.Empty,
                LocalX = pos.x,
                LocalY = pos.y,
                LocalZ = pos.z,
                AssignToClient = true
            });
        }

        private void SendCrewAssignment(string crewId, string crewName = "")
        {
            var net = Plugin.Instance.Network;
            if (net.Role != NetworkRole.Host || !net.IsConnected) return;

            net.Send(PacketType.AssignCrew, new AssignCrewPacket
            {
                CrewId = crewId,
                CrewName = crewName
            });
        }

        private void HandlePacket(NetEnvelope env)
        {
            switch (env.Type)
            {
                case PacketType.SpawnCrew:
                    HandleSpawnCrew(JsonConvert.DeserializeObject<SpawnCrewPacket>(env.Payload));
                    break;

                case PacketType.AssignCrew:
                    var assign = JsonConvert.DeserializeObject<AssignCrewPacket>(env.Payload);
                    if (assign != null && !string.IsNullOrEmpty(assign.CrewId))
                    {
                        AssignedLocalCrewId = assign.CrewId;
                        TrySwitchLocalControl(assign.CrewId);
                    }
                    break;

                case PacketType.CrewTransformState:
                    var state = JsonConvert.DeserializeObject<CrewTransformStatePacket>(env.Payload);
                    if (state != null && !string.IsNullOrEmpty(state.CrewId))
                    {
                        var localCrew = GetLocalControlledCrew();
                        if (localCrew == null || localCrew.strID != state.CrewId)
                        {
                            _remoteControlledIds.Add(state.CrewId);
                            _remoteTargets[state.CrewId] = state;
                        }
                    }
                    break;
            }
        }

        private void HandleSpawnCrew(SpawnCrewPacket pkt)
        {
            if (pkt == null || string.IsNullOrEmpty(pkt.CrewId)) return;

            if (pkt.AssignToClient)
            {
                AssignedLocalCrewId = pkt.CrewId;
            }

            if (CrewSim.objInstance == null || !CrewSim.objInstance.FinishedLoading)
            {
                // Save is still loading; Update() will switch to AssignedLocalCrewId once FinishedLoading is true
                return;
            }

            var co = FindCrewById(pkt.CrewId);
            if (co == null)
            {
                Ship targetShip = !string.IsNullOrEmpty(pkt.ShipRegId)
                    ? CrewSim.GetLoadedShipByRegId(pkt.ShipRegId)
                    : (CrewSim.coPlayer != null ? CrewSim.coPlayer.ship : null);

                if (targetShip != null)
                {
                    co = SpawnCrewOnShip(targetShip, new Vector3(pkt.LocalX, pkt.LocalY, pkt.LocalZ), pkt.CrewId, pkt.CrewName, pkt.BodyType, pkt.FaceParts);
                }
            }
            else
            {
                // Ensure existing P2 matches Host's name and appearance too
                if (!string.IsNullOrEmpty(pkt.CrewName))
                {
                    co.strNameFriendly = pkt.CrewName;
                    if (co.Crew != null) co.Crew.strNameGiven = pkt.CrewName;
                }
                if (co.Crew != null && !string.IsNullOrEmpty(pkt.BodyType) && pkt.FaceParts != null && pkt.FaceParts.Length > 0)
                {
                    InventorySyncManager.SuppressBroadcast = true;
                    try
                    {
                        co.Crew.SetBodyFaceSkin(pkt.BodyType, pkt.FaceParts, true);
                    }
                    finally
                    {
                        InventorySyncManager.SuppressBroadcast = false;
                    }
                }
            }

            if (pkt.AssignToClient && co != null)
            {
                AssignedLocalCrewId = co.strID;
                _remoteControlledIds.Remove(co.strID);
                TrySwitchLocalControl(co.strID);
            }
        }

        private void TrySwitchLocalControl(string crewId)
        {
            if (CrewSim.objInstance == null || !CrewSim.objInstance.FinishedLoading) return;
            if (CrewSim.coPlayer == null) return;

            var target = FindCrewById(crewId);
            var currentLocal = GetLocalControlledCrew();
            if (target != null && currentLocal != target)
            {
                // Mark the previous local player (Host's character) as remote-controlled on the Client.
                if (currentLocal != null && !string.IsNullOrEmpty(currentLocal.strID))
                {
                    _remoteControlledIds.Add(currentLocal.strID);
                    currentLocal.AICancelAll(null);
                }

                _remoteControlledIds.Remove(target.strID);
                ConfigureAsPlayerControlled(target);
                target.AICancelAll(null);
                Plugin.Log.LogInfo($"Trocando controle local para tripulante {target.FriendlyName} ({crewId})");
                try
                {
                    IsModSwitchingCrew = true;
                    CrewSim.objInstance.CycleCrew(target);
                    CrewSim.AIManual(true);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"CycleCrew adiado (cena ainda inicializando): {ex.Message}");
                }
                finally
                {
                    IsModSwitchingCrew = false;
                }
            }
        }

        public void ForceFocusAssignedLocalCrew()
        {
            if (!string.IsNullOrEmpty(AssignedLocalCrewId))
            {
                TrySwitchLocalControl(AssignedLocalCrewId);
            }
        }

        private void Update()
        {
            if (!Application.runInBackground)
                Application.runInBackground = true;

            var net = Plugin.Instance.Network;
            if (net == null || !net.IsConnected || CrewSim.objInstance == null || !CrewSim.objInstance.FinishedLoading) return;

            // If an in-game event/dialogue switched the Client away from its assigned P2 crew, switch back cleanly.
            if (net.Role == NetworkRole.Client && !string.IsNullOrEmpty(AssignedLocalCrewId))
            {
                var currentLocal = GetLocalControlledCrew();
                if (currentLocal == null || currentLocal.strID != AssignedLocalCrewId)
                {
                    _reacquireTimer += Time.unscaledDeltaTime;
                    if (_reacquireTimer >= 0.5f)
                    {
                        _reacquireTimer = 0f;
                        TrySwitchLocalControl(AssignedLocalCrewId);
                    }
                    return; // Don't broadcast Host's character state while switching back!
                }
                else
                {
                    _reacquireTimer = 0f;
                }
            }
            else if (net.Role == NetworkRole.Host && !string.IsNullOrEmpty(AssignedRemoteCrewId))
            {
                var currentLocal = GetLocalControlledCrew();
                if (currentLocal != null && currentLocal.strID == AssignedRemoteCrewId && CrewSim.coPlayer != null && CrewSim.coPlayer.strID != AssignedRemoteCrewId)
                {
                    TrySwitchLocalControl(CrewSim.coPlayer.strID);
                    return;
                }
            }

            _syncTimer += Time.unscaledDeltaTime;
            if (_syncTimer >= SyncIntervalSeconds)
            {
                _syncTimer = 0f;
                SendLocalCrewState();
            }
        }

        private void LateUpdate()
        {
            var net = Plugin.Instance.Network;
            if (net == null || !net.IsConnected || CrewSim.objInstance == null || !CrewSim.objInstance.FinishedLoading) return;

            ApplyRemoteCrewStates();
        }

        private void SendLocalCrewState()
        {
            var localCrew = GetLocalControlledCrew();
            if (localCrew == null) return;

            var t = localCrew.transform;
            var packet = new CrewTransformStatePacket
            {
                CrewId = localCrew.strID,
                ShipRegId = localCrew.ship != null ? localCrew.ship.strRegID : string.Empty,
                LocalX = t.localPosition.x,
                LocalY = t.localPosition.y,
                LocalZ = t.localPosition.z,
                RotZ = t.localEulerAngles.z,
                AnimStateId = localCrew.GetAnimState()
            };

            Plugin.Instance.Network.Send(PacketType.CrewTransformState, packet);
        }

        private void ApplyRemoteCrewStates()
        {
            var localCrew = GetLocalControlledCrew();
            foreach (var kvp in _remoteTargets)
            {
                var state = kvp.Value;
                if (localCrew != null && localCrew.strID == state.CrewId)
                    continue;

                var co = FindCrewById(state.CrewId);
                if (co == null) continue;

                // Handle ship transitions (e.g., walking through an airlock from OKLG to your ship)
                if (!string.IsNullOrEmpty(state.ShipRegId))
                {
                    string currentShipId = co.ship != null ? co.ship.strRegID : string.Empty;
                    if (currentShipId != state.ShipRegId)
                    {
                        var targetShip = CrewSim.GetLoadedShipByRegId(state.ShipRegId);
                        if (targetShip != null)
                        {
                            targetShip.AddCO(co, false);
                            co.transform.localPosition = new Vector3(state.LocalX, state.LocalY, state.LocalZ);
                        }
                    }
                }

                var targetPos = new Vector3(state.LocalX, state.LocalY, state.LocalZ);
                var currentPos = co.transform.localPosition;
                if (Vector3.Distance(currentPos, targetPos) > 4f)
                {
                    co.transform.localPosition = targetPos;
                }
                else
                {
                    co.transform.localPosition = Vector3.Lerp(currentPos, targetPos, Time.unscaledDeltaTime * LerpSpeed);
                }

                var euler = co.transform.localEulerAngles;
                euler.z = Mathf.LerpAngle(euler.z, state.RotZ, Time.unscaledDeltaTime * LerpSpeed);
                co.transform.localEulerAngles = euler;

                if (co.GetAnimState() != state.AnimStateId)
                {
                    co.SetAnimState(state.AnimStateId);
                }
            }
        }

        public static List<CondOwner> GetControllableCrew()
        {
            EnsureCrewCacheFresh();
            return _cachedCrewList;
        }

        public static CondOwner FindCrewById(string crewId)
        {
            if (string.IsNullOrEmpty(crewId)) return null;
            if (CrewSim.coPlayer != null && CrewSim.coPlayer.strID == crewId)
                return CrewSim.coPlayer;

            var selected = CrewSim.GetSelectedCrew();
            if (selected != null && selected.strID == crewId)
                return selected;

            EnsureCrewCacheFresh();
            if (_cachedCrewById.TryGetValue(crewId, out var cached) && cached != null)
                return cached;

            return null;
        }
    }
}
