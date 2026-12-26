using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using HarmonyLib;
using Newtonsoft.Json;
using Ostranauts.Core;
using Ostranauts.Core.Models;
using OstranautsMultiplayer.Network;
using OstranautsMultiplayer.UI;
using UnityEngine;

namespace OstranautsMultiplayer.Sync
{
    /// <summary>
    /// Phase 4 (v0.6.0): Automatic Save / Join-in-Progress sync over chunked TCP.
    /// Host saves a live snapshot and streams the .zip in 64 KB chunks; Client writes to disk and auto-loads it.
    /// </summary>
    public class SaveSyncManager : MonoBehaviour
    {
        public const string HostSyncSaveName = "OstranautsMP_HostSync";
        public const string ClientSyncSaveName = "OstranautsMP_ClientSync";
        private const int ChunkSizeBytes = 64 * 1024; // 64 KB raw (~85 KB base64, well under 1 MB packet limit)

        private static readonly MethodInfo SaveGameMethod = AccessTools.Method(typeof(LoadManager), "SaveGame", new[] { typeof(string), typeof(int), typeof(bool) });
        private static readonly MethodInfo LoadSaveInfosMethod = AccessTools.Method(typeof(LoadManager), "LoadSaveInfos");
        private static readonly MethodInfo OnLoadSelectedSaveMethod = AccessTools.Method(typeof(LoadManager), "OnLoadSelectedSave", new[] { typeof(SaveInfo) });

        public bool AutoSendSaveOnConnect { get; set; } = false;
        public bool IsTransferring { get; private set; }
        public float Progress { get; private set; }
        public string StatusText { get; private set; } = string.Empty;

        private FileStream _incomingFile;
        private string _incomingFolder;
        private string _incomingSaveInfoJson;
        private long _incomingTotalBytes;
        private long _incomingBytesReceived;
        private bool _waitingForLoadComplete;

        private void Start()
        {
            var net = Plugin.Instance.Network;
            net.OnPacketReceived += HandlePacket;
            net.OnPeerConnected += HandlePeerConnected;
            net.OnDisconnected += _ => CleanupIncomingStream();

            CrewSim.OnGameFinishedLoading.AddListener(HandleGameFinishedLoading);
        }

        private void OnDestroy()
        {
            CleanupIncomingStream();
            CrewSim.OnGameFinishedLoading.RemoveListener(HandleGameFinishedLoading);
        }

        private void HandlePeerConnected()
        {
            var net = Plugin.Instance.Network;
            if (net.Role == NetworkRole.Host && AutoSendSaveOnConnect && CrewSim.objInstance != null)
            {
                SendCurrentSaveToClient();
            }
        }

        private void HandleGameFinishedLoading()
        {
            if (!_waitingForLoadComplete) return;
            _waitingForLoadComplete = false;

            var net = Plugin.Instance.Network;
            if (net != null && net.Role == NetworkRole.Client && net.IsConnected)
            {
                StatusText = ModText.T("Save loaded! Requesting P2 from Host...", "Save carregado! Solicitando P2 ao Host...");
                Plugin.Log.LogInfo("[SaveSync] Save carregado no Cliente! Avisando o Host.");
                net.Send(PacketType.SaveLoadedReady, new SaveLoadedReadyPacket
                {
                    PlayerName = net.LocalPlayerName
                });
            }
        }

        /// <summary>
        /// Host: saves the current game into OstranautsMP_HostSync and streams the ZIP to the Client.
        /// </summary>
        public void SendCurrentSaveToClient()
        {
            var net = Plugin.Instance.Network;
            if (net == null || net.Role != NetworkRole.Host || !net.IsConnected)
            {
                StatusText = ModText.T("Connect a Client before sending the save.", "Conecte um Cliente antes de enviar o save.");
                return;
            }
            if (IsTransferring) return;
            if (CrewSim.objInstance == null || LoadManager.Instance == null)
            {
                StatusText = ModText.T("Load a game before sending the save.", "Carregue um jogo antes de enviar o save.");
                return;
            }

            try
            {
                IsTransferring = true;
                Progress = 0f;
                StatusText = ModText.T("Saving Host snapshot...", "Salvando snapshot do Host...");
                Plugin.Log.LogInfo("[SaveSync] Criando snapshot do Host...");

                // Synchronous save ensures the .zip is completely written & flushed before streaming
                SaveGameMethod.Invoke(LoadManager.Instance, new object[] { HostSyncSaveName, 0, false });

                string savesPath = GetSavesPath();
                string saveFolder = Path.Combine(savesPath, HostSyncSaveName);
                string zipPath = Path.Combine(saveFolder, HostSyncSaveName + ".zip");
                string infoPath = Path.Combine(saveFolder, "saveInfo.json");

                if (!File.Exists(zipPath))
                {
                    throw new FileNotFoundException($"Arquivo zip do save não encontrado: {zipPath}");
                }

                string saveInfoJson = File.Exists(infoPath) ? File.ReadAllText(infoPath) : string.Empty;
                long totalBytes = new FileInfo(zipPath).Length;
                int totalChunks = (int)Math.Ceiling((double)totalBytes / ChunkSizeBytes);

                StatusText = ModText.T($"Sending save ({totalBytes / (1024f * 1024f):0.0} MB)...", $"Enviando save ({totalBytes / (1024f * 1024f):0.0} MB)...");
                net.Send(PacketType.SaveTransferStart, new SaveTransferStartPacket
                {
                    SaveName = ClientSyncSaveName,
                    TotalBytes = totalBytes,
                    TotalChunks = totalChunks,
                    SaveInfoJson = saveInfoJson
                });

                var sendThread = new Thread(() => StreamZipFile(zipPath, totalBytes, totalChunks))
                {
                    IsBackground = true,
                    Name = "OstranautsMP-SaveSend"
                };
                sendThread.Start();
            }
            catch (Exception ex)
            {
                IsTransferring = false;
                StatusText = ModText.T($"Error saving/sending: {ex.Message}", $"Erro ao salvar/enviar: {ex.Message}");
                Plugin.Log.LogError($"[SaveSync] {ex}");
            }
        }

        private void StreamZipFile(string zipPath, long totalBytes, int totalChunks)
        {
            var net = Plugin.Instance.Network;
            try
            {
                byte[] buffer = new byte[ChunkSizeBytes];
                long sentBytes = 0;
                int chunkIndex = 0;

                using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    int read;
                    while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (!net.IsConnected)
                        {
                            StatusText = ModText.T("Transfer canceled (disconnected).", "Envio cancelado (desconectado).");
                            return;
                        }

                        string b64 = Convert.ToBase64String(buffer, 0, read);
                        net.Send(PacketType.SaveTransferChunk, new SaveTransferChunkPacket
                        {
                            ChunkIndex = chunkIndex++,
                            DataBase64 = b64
                        });

                        sentBytes += read;
                        Progress = totalBytes > 0 ? (float)sentBytes / totalBytes : 1f;
                        StatusText = ModText.T(
                            $"Sending save: {(int)(Progress * 100)}% ({sentBytes / (1024f * 1024f):0.0}/{totalBytes / (1024f * 1024f):0.0} MB)",
                            $"Enviando save: {(int)(Progress * 100)}% ({sentBytes / (1024f * 1024f):0.0}/{totalBytes / (1024f * 1024f):0.0} MB)"
                        );
                    }
                }

                net.Send(PacketType.SaveTransferEnd, new SaveTransferEndPacket
                {
                    SaveName = ClientSyncSaveName,
                    TotalBytes = totalBytes
                });

                Progress = 1f;
                StatusText = ModText.T("Save sent! Waiting for Client to load...", "Save enviado! Aguardando Cliente carregar...");
                Plugin.Log.LogInfo($"[SaveSync] Envio concluído ({totalChunks} chunks, {totalBytes} bytes).");
            }
            catch (Exception ex)
            {
                StatusText = $"Erro durante envio: {ex.Message}";
                Plugin.Log.LogError($"[SaveSync] StreamZipFile error: {ex}");
            }
            finally
            {
                IsTransferring = false;
            }
        }

        private void HandlePacket(NetEnvelope env)
        {
            switch (env.Type)
            {
                case PacketType.SaveTransferStart:
                    HandleTransferStart(JsonConvert.DeserializeObject<SaveTransferStartPacket>(env.Payload));
                    break;

                case PacketType.SaveTransferChunk:
                    HandleTransferChunk(JsonConvert.DeserializeObject<SaveTransferChunkPacket>(env.Payload));
                    break;

                case PacketType.SaveTransferEnd:
                    HandleTransferEnd(JsonConvert.DeserializeObject<SaveTransferEndPacket>(env.Payload));
                    break;

                case PacketType.SaveLoadedReady:
                    HandleClientSaveReady(JsonConvert.DeserializeObject<SaveLoadedReadyPacket>(env.Payload));
                    break;
            }
        }

        private void HandleTransferStart(SaveTransferStartPacket pkt)
        {
            if (pkt == null) return;
            CleanupIncomingStream();

            try
            {
                string savesPath = GetSavesPath();
                _incomingFolder = Path.Combine(savesPath, ClientSyncSaveName);
                if (Directory.Exists(_incomingFolder))
                {
                    Directory.Delete(_incomingFolder, true);
                }
                Directory.CreateDirectory(_incomingFolder);

                string zipPath = Path.Combine(_incomingFolder, ClientSyncSaveName + ".zip");
                _incomingFile = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
                _incomingSaveInfoJson = pkt.SaveInfoJson;
                _incomingTotalBytes = pkt.TotalBytes;
                _incomingBytesReceived = 0;
                IsTransferring = true;
                Progress = 0f;
                StatusText = ModText.T($"Receiving save from Host ({pkt.TotalBytes / (1024f * 1024f):0.0} MB)...", $"Recebendo save do Host ({pkt.TotalBytes / (1024f * 1024f):0.0} MB)...");
                Plugin.Log.LogInfo($"[SaveSync] {StatusText}");
            }
            catch (Exception ex)
            {
                CleanupIncomingStream();
                StatusText = $"Erro ao iniciar recepção: {ex.Message}";
                Plugin.Log.LogError($"[SaveSync] {ex}");
            }
        }

        private void HandleTransferChunk(SaveTransferChunkPacket pkt)
        {
            if (pkt == null || _incomingFile == null || string.IsNullOrEmpty(pkt.DataBase64)) return;

            try
            {
                byte[] bytes = Convert.FromBase64String(pkt.DataBase64);
                _incomingFile.Write(bytes, 0, bytes.Length);
                _incomingBytesReceived += bytes.Length;
                Progress = _incomingTotalBytes > 0 ? (float)_incomingBytesReceived / _incomingTotalBytes : 1f;
                StatusText = ModText.T(
                    $"Receiving save: {(int)(Progress * 100)}% ({_incomingBytesReceived / (1024f * 1024f):0.0}/{_incomingTotalBytes / (1024f * 1024f):0.0} MB)",
                    $"Recebendo save: {(int)(Progress * 100)}% ({_incomingBytesReceived / (1024f * 1024f):0.0}/{_incomingTotalBytes / (1024f * 1024f):0.0} MB)"
                );
            }
            catch (Exception ex)
            {
                CleanupIncomingStream();
                StatusText = $"Erro ao gravar chunk: {ex.Message}";
                Plugin.Log.LogError($"[SaveSync] {ex}");
            }
        }

        private void HandleTransferEnd(SaveTransferEndPacket pkt)
        {
            try
            {
                _incomingFile?.Flush();
                _incomingFile?.Dispose();
                _incomingFile = null;
                IsTransferring = false;
                Progress = 1f;

                if (!string.IsNullOrEmpty(_incomingFolder))
                {
                    // Rewrite strName in saveInfo.json so LoadManager matches OstranautsMP_ClientSync.zip
                    string infoJson = !string.IsNullOrEmpty(_incomingSaveInfoJson)
                        ? Regex.Replace(_incomingSaveInfoJson, "\"strName\"\\s*:\\s*\"[^\"]+\"", $"\"strName\" : \"{ClientSyncSaveName}\"")
                        : $"[{{\"strName\":\"{ClientSyncSaveName}\"}}]";
                    File.WriteAllText(Path.Combine(_incomingFolder, "saveInfo.json"), infoJson);
                }

                StatusText = ModText.T("Save received! Loading Host's world...", "Save recebido! Carregando mundo do Host...");
                Plugin.Log.LogInfo($"[SaveSync] Save salvo em {_incomingFolder}. Carregando automaticamente...");
                LoadReceivedSave();
            }
            catch (Exception ex)
            {
                CleanupIncomingStream();
                StatusText = $"Erro ao finalizar save: {ex.Message}";
                Plugin.Log.LogError($"[SaveSync] {ex}");
            }
        }

        private void LoadReceivedSave()
        {
            if (LoadManager.Instance == null)
            {
                StatusText = "LoadManager indisponível. Carregue 'OstranautsMP_ClientSync' manualmente.";
                return;
            }

            LoadSaveInfosMethod?.Invoke(LoadManager.Instance, null);
            if (LoadManager.Instance.DoesSaveExist(ClientSyncSaveName, out SaveInfo saveInfo) && saveInfo != null)
            {
                _waitingForLoadComplete = true;
                OnLoadSelectedSaveMethod?.Invoke(LoadManager.Instance, new object[] { saveInfo });
            }
            else
            {
                StatusText = "Save recebido, mas não listado. Carregue 'OstranautsMP_ClientSync' no menu Load.";
                Plugin.Log.LogWarning("[SaveSync] DoesSaveExist retornou false após LoadSaveInfos.");
            }
        }

        private void HandleClientSaveReady(SaveLoadedReadyPacket pkt)
        {
            var net = Plugin.Instance.Network;
            if (net == null || net.Role != NetworkRole.Host) return;

            StatusText = ModText.T($"Client ({pkt?.PlayerName}) loaded save! Assigning P2...", $"Cliente ({pkt?.PlayerName}) carregou o save! Atribuindo P2...");
            Plugin.Log.LogInfo($"[SaveSync] {StatusText}");

            string p2Name = !string.IsNullOrEmpty(pkt?.PlayerName) ? pkt.PlayerName : "Player 2";
            Plugin.Instance.CrewSync?.SpawnCrewForP2(p2Name);
        }

        private void CleanupIncomingStream()
        {
            try { _incomingFile?.Dispose(); } catch { }
            _incomingFile = null;
            IsTransferring = false;
        }

        private static string GetSavesPath()
        {
            if (LoadManager.Instance != null && !string.IsNullOrEmpty(LoadManager.Instance.SavesPath))
                return LoadManager.Instance.SavesPath;

            return Path.Combine(Application.persistentDataPath, "Saves");
        }
    }
}
