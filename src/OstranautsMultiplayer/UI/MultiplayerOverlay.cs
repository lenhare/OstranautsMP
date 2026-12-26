using System.Collections.Generic;
using Newtonsoft.Json;
using OstranautsMultiplayer.Network;
using OstranautsMultiplayer.Sync;
using UnityEngine;

namespace OstranautsMultiplayer.UI
{
    public class MultiplayerOverlay : MonoBehaviour
    {
        private bool _visible = true;
        private bool _wasTypingInOverlay;
        private Rect _windowRect = new Rect(20, 20, 415, 700);
        private string _hostIp = "127.0.0.1";
        private string _portText = NetworkManager.DefaultPort.ToString();
        private string _chatInput = string.Empty;
        private Vector2 _crewScroll;
        private Vector2 _chatScroll;
        private readonly List<string> _chatLog = new List<string>();
        private string _cachedQueueText = "(empty)";
        private float _uiRefreshTimer;

        private void Start()
        {
            Plugin.Instance.Network.OnPacketReceived += HandlePacket;
        }

        private void HandlePacket(NetEnvelope env)
        {
            if (env.Type != PacketType.ChatMessage) return;
            var msg = JsonConvert.DeserializeObject<ChatMessagePacket>(env.Payload);
            if (msg != null)
            {
                AddChatLine($"{msg.Sender}: {msg.Text}");
            }
        }

        private void AddChatLine(string line)
        {
            _chatLog.Add(line);
            if (_chatLog.Count > 30) _chatLog.RemoveAt(0);
            _chatScroll.y = float.MaxValue;
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F9))
            {
                _visible = !_visible;
            }

            if (_visible)
            {
                _uiRefreshTimer += Time.unscaledDeltaTime;
                if (_uiRefreshTimer >= 0.25f)
                {
                    _uiRefreshTimer = 0f;
                    var activeLocal = CrewSyncManager.GetLocalControlledCrew();
                    if (activeLocal != null)
                    {
                        string q = activeLocal.GetDebugQueue();
                        if (string.IsNullOrEmpty(q)) q = ModText.T("(empty)", "(vazia)");
                        if (q.Length > 70) q = q.Substring(0, 70) + "...";
                        _cachedQueueText = q;
                    }
                    else
                    {
                        _cachedQueueText = ModText.T("(empty)", "(vazia)");
                    }
                }
            }
        }

        private void OnGUI()
        {
            if (!_visible)
            {
                ReleaseTypingLockIfOwned();
                return;
            }

            _windowRect = GUI.Window(94721, _windowRect, DrawWindow, $"Ostranauts MP v{Plugin.PluginVersion} [F9]");

            string focused = GUI.GetNameOfFocusedControl();
            bool typingHere = !string.IsNullOrEmpty(focused) && focused.StartsWith("MP_Field_");
            if (typingHere)
            {
                CrewSim.Typing = true;
                _wasTypingInOverlay = true;
            }
            else
            {
                ReleaseTypingLockIfOwned();
            }
        }

        private void ReleaseTypingLockIfOwned()
        {
            if (_wasTypingInOverlay)
            {
                _wasTypingInOverlay = false;
                CrewSim.Typing = false;
            }
        }

        private void DrawWindow(int id)
        {
            var net = Plugin.Instance.Network;
            var sync = Plugin.Instance.CrewSync;

            GUILayout.BeginVertical();

            // Header row: Status + Language Switcher [EN | PT]
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Status: {net.StatusText}", GUILayout.ExpandWidth(true));
            if (GUILayout.Button(ModText.Current == ModLanguage.EN ? "[EN]" : "EN", GUILayout.Width(38)))
                ModText.SetLanguage(ModLanguage.EN);
            if (GUILayout.Button(ModText.Current == ModLanguage.PT ? "[PT]" : "PT", GUILayout.Width(38)))
                ModText.SetLanguage(ModLanguage.PT);
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(net.RemotePlayerName))
            {
                GUILayout.Label($"{ModText.T("Remote player", "Outro jogador")}: {net.RemotePlayerName}");
            }

            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            GUILayout.Label(ModText.T("Name:", "Nome:"), GUILayout.Width(50));
            GUI.SetNextControlName("MP_Field_Name");
            net.LocalPlayerName = GUILayout.TextField(net.LocalPlayerName);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("IP:", GUILayout.Width(50));
            GUI.SetNextControlName("MP_Field_IP");
            _hostIp = GUILayout.TextField(_hostIp, GUILayout.Width(175));
            GUILayout.Label(ModText.T("Port:", "Porta:"), GUILayout.Width(45));
            GUI.SetNextControlName("MP_Field_Port");
            _portText = GUILayout.TextField(_portText, GUILayout.Width(65));
            GUILayout.EndHorizontal();

            int.TryParse(_portText, out int port);
            if (port <= 0) port = NetworkManager.DefaultPort;

            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            if (net.Role == NetworkRole.Offline)
            {
                if (GUILayout.Button(ModText.T("Host Game", "Criar Host")))
                    net.StartHost(port);

                if (GUILayout.Button(ModText.T("Connect", "Conectar")))
                    net.ConnectToHost(_hostIp.Trim(), port);
            }
            else
            {
                if (GUILayout.Button(ModText.T("Disconnect / Stop", "Desconectar / Fechar")))
                    net.Shutdown();
            }
            GUILayout.EndHorizontal();

            // Save Sync (v0.6.0)
            var saveSync = Plugin.Instance.SaveSync;
            if (saveSync != null)
            {
                GUILayout.Space(6);
                if (net.Role == NetworkRole.Host)
                {
                    saveSync.AutoSendSaveOnConnect = GUILayout.Toggle(
                        saveSync.AutoSendSaveOnConnect,
                        ModText.T("Auto-send save when Client connects", "Auto-enviar Save quando Cliente conectar")
                    );
                    GUI.enabled = net.IsConnected && !saveSync.IsTransferring && CrewSim.objInstance != null;
                    if (GUILayout.Button(ModText.T("Send Current Save to Client", "Enviar Save Atual para o Cliente")))
                    {
                        saveSync.SendCurrentSaveToClient();
                    }
                    GUI.enabled = true;
                }
                if (!string.IsNullOrEmpty(saveSync.StatusText))
                {
                    GUILayout.Label($"Save Sync: {saveSync.StatusText}");
                }
            }

            GUILayout.Space(8);
            var crewList = CrewSyncManager.GetControllableCrew();
            var loadedShipsList = CrewSim.objInstance != null ? CrewSim.GetAllLoadedShips() : null;
            int loadedShips = loadedShipsList != null ? loadedShipsList.Count : 0;
            string pauseText = CrewSim.objInstance != null
                ? (CrewSim.Paused ? ModText.T("PAUSED", "PAUSADO") : $"{Time.timeScale:0.#}x")
                : "-";
            GUILayout.Label($"--- {ModText.T("Crew", "Tripulação")} ({crewList.Count}) | {ModText.T("Ships", "Naves")}: {loadedShips} | {ModText.T("Time", "Tempo")}: {pauseText} ---");

            if (CrewSim.objInstance == null)
            {
                GUILayout.Label(ModText.T("Load a save (or connect to Host) to manage crew.", "Carregue um save (ou conecte ao Host) para gerenciar a tripulação."));
            }
            else
            {
                if (net.Role == NetworkRole.Host || net.Role == NetworkRole.Offline)
                {
                    if (GUILayout.Button(ModText.T("Spawn P2 Crew (next to me)", "Criar Tripulante P2 (ao meu lado)")))
                    {
                        string p2Name = !string.IsNullOrEmpty(net.RemotePlayerName) ? net.RemotePlayerName : "Player 2";
                        sync.SpawnCrewForP2(p2Name);
                    }
                }
                else if (net.Role == NetworkRole.Client && !string.IsNullOrEmpty(sync.AssignedLocalCrewId))
                {
                    if (GUILayout.Button(ModText.T("Focus My Crew (P2)", "Focar meu Tripulante (P2)")))
                    {
                        sync.ForceFocusAssignedLocalCrew();
                    }
                }

                _crewScroll = GUILayout.BeginScrollView(_crewScroll, GUILayout.Height(130));
                var localCrew = CrewSyncManager.GetLocalControlledCrew();
                foreach (var crew in crewList)
                {
                    if (crew == null) continue;
                    bool isLocal = localCrew == crew;
                    bool isAssignedP2 = sync.AssignedRemoteCrewId == crew.strID;
                    string shipId = crew.ship != null ? crew.ship.strRegID : ModText.T("No ship", "Sem nave");
                    string displayName = !string.IsNullOrEmpty(crew.FriendlyName)
                        ? crew.FriendlyName
                        : (!string.IsNullOrEmpty(crew.strNameFriendly) ? crew.strNameFriendly : crew.strName);
                    string tag = isLocal ? ModText.T(" [YOU]", " [VOCÊ]") : (isAssignedP2 ? " [P2]" : "");

                    GUILayout.BeginHorizontal("box");
                    GUILayout.Label($"{displayName}{tag}\nID: {crew.strID} | {ModText.T("Ship", "Nave")}: {shipId}", GUILayout.ExpandWidth(true));

                    if (net.Role == NetworkRole.Host && !isLocal)
                    {
                        if (GUILayout.Button(ModText.T("Assign P2", "Dar ao P2"), GUILayout.Width(80)))
                        {
                            sync.AssignRemoteCrew(crew);
                        }
                    }
                    GUILayout.EndHorizontal();
                }
                GUILayout.EndScrollView();
            }

            // Interaction & Inventory sync toggles + live debug
            if (Plugin.Instance.InteractionSync != null)
            {
                GUILayout.Space(4);
                Plugin.Instance.InteractionSync.Enabled = GUILayout.Toggle(
                    Plugin.Instance.InteractionSync.Enabled,
                    ModText.T("Sync Interactions (doors/switches)", "Sincronizar Interações (portas/interruptores)")
                );
                GUILayout.Label($"{ModText.T("Last action", "Última ação")}: {Plugin.Instance.InteractionSync.LastSyncedInteraction}");
            }

            if (Plugin.Instance.InventorySync != null)
            {
                Plugin.Instance.InventorySync.Enabled = GUILayout.Toggle(
                    Plugin.Instance.InventorySync.Enabled,
                    ModText.T("Sync Items / Inventory", "Sincronizar Itens / Inventário")
                );
                GUILayout.Label($"{ModText.T("Last item", "Último item")}: {Plugin.Instance.InventorySync.LastSyncedTransfer}");
            }

            if (Plugin.Instance.ConstructionSync != null)
            {
                Plugin.Instance.ConstructionSync.Enabled = GUILayout.Toggle(
                    Plugin.Instance.ConstructionSync.Enabled,
                    ModText.T("Sync Construction / Salvage", "Sincronizar Construção / Desmontagem")
                );
                GUILayout.Label($"{ModText.T("Last build", "Última obra")}: {Plugin.Instance.ConstructionSync.LastSyncedEvent}");
            }

            if (Plugin.Instance.VitalsAndNpcSync != null)
            {
                GUILayout.BeginHorizontal();
                Plugin.Instance.VitalsAndNpcSync.SyncVitalsEnabled = GUILayout.Toggle(
                    Plugin.Instance.VitalsAndNpcSync.SyncVitalsEnabled,
                    ModText.T("Sync Vitals/Death", "Sincronizar Saúde/Morte")
                );
                Plugin.Instance.VitalsAndNpcSync.SyncNpcsEnabled = GUILayout.Toggle(
                    Plugin.Instance.VitalsAndNpcSync.SyncNpcsEnabled,
                    $"{ModText.T("Sync NPCs", "Sincronizar NPCs")} ({Plugin.Instance.VitalsAndNpcSync.SyncedNpcCount})"
                );
                GUILayout.EndHorizontal();
            }

            var activeLocal = CrewSyncManager.GetLocalControlledCrew();
            if (activeLocal != null)
            {
                GUILayout.Label($"{ModText.T("Local queue", "Fila local")} ({activeLocal.strID}): {_cachedQueueText}");
                GUILayout.BeginHorizontal();
                GUILayout.Label($"UILock: {CrewSim.bUILock} | Paused: {CrewSim.Paused}");
                if (GUILayout.Button(ModText.T("Clear Queue", "Destravar Fila"), GUILayout.Width(105)))
                {
                    activeLocal.AICancelAll(null);
                    CrewSim.bUILock = false;
                }
                GUILayout.EndHorizontal();
            }

            // Quick chat section
            GUILayout.Space(6);
            GUILayout.Label("--- Chat ---");
            _chatScroll = GUILayout.BeginScrollView(_chatScroll, "box", GUILayout.Height(80));
            for (int i = 0; i < _chatLog.Count; i++)
            {
                GUILayout.Label(_chatLog[i]);
            }
            GUILayout.EndScrollView();

            GUILayout.BeginHorizontal();
            GUI.SetNextControlName("MP_Field_Chat");
            _chatInput = GUILayout.TextField(_chatInput);
            bool pressedEnter = Event.current.isKey && Event.current.keyCode == KeyCode.Return && GUI.GetNameOfFocusedControl() == "MP_Field_Chat";
            if ((GUILayout.Button(ModText.T("Send", "Enviar"), GUILayout.Width(65)) || pressedEnter) && !string.IsNullOrWhiteSpace(_chatInput) && net.IsConnected)
            {
                var text = _chatInput.Trim();
                _chatInput = string.Empty;
                AddChatLine($"{net.LocalPlayerName}: {text}");
                net.Send(PacketType.ChatMessage, new ChatMessagePacket
                {
                    Sender = net.LocalPlayerName,
                    Text = text
                });
            }
            GUILayout.EndHorizontal();

            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0, 0, 10000, 24));
        }
    }
}
