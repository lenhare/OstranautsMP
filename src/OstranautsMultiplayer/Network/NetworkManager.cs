using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using OstranautsMultiplayer.UI;
using UnityEngine;

namespace OstranautsMultiplayer.Network
{
    public enum NetworkRole
    {
        Offline,
        Host,
        Client
    }

    /// <summary>
    /// Simple length-prefixed TCP transport for Phase 1 prototyping.
    /// Drains incoming packets on Unity's main thread inside Update().
    /// </summary>
    public class NetworkManager : MonoBehaviour
    {
        public const int DefaultPort = 7777;

        public NetworkRole Role { get; private set; } = NetworkRole.Offline;
        public bool IsConnected => _peerClient != null && _peerClient.Connected;
        public string StatusText { get; private set; } = "Offline";
        public string LocalPlayerName { get; set; } = Environment.UserName;
        public string RemotePlayerName { get; private set; } = string.Empty;

        public event Action<NetEnvelope> OnPacketReceived;
        public event Action OnPeerConnected;
        public event Action<string> OnDisconnected;

        private TcpListener _listener;
        private TcpClient _peerClient;
        private NetworkStream _stream;
        private Thread _acceptThread;
        private Thread _readThread;
        private volatile bool _running;
        private readonly object _sendLock = new object();

        private readonly ConcurrentQueue<NetEnvelope> _incomingQueue = new ConcurrentQueue<NetEnvelope>();
        private readonly ConcurrentQueue<Action> _mainThreadActions = new ConcurrentQueue<Action>();

        public void StartHost(int port = DefaultPort)
        {
            Shutdown();

            try
            {
                _running = true;
                Role = NetworkRole.Host;
                _listener = new TcpListener(IPAddress.Any, port);
                _listener.Start();
                StatusText = ModText.T($"Host waiting for connection on port {port}...", $"Host aguardando conexão na porta {port}...");

                _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "OstranautsMP-Accept" };
                _acceptThread.Start();
                Plugin.Log.LogInfo(StatusText);
            }
            catch (Exception ex)
            {
                StatusText = ModText.T($"Error starting Host: {ex.Message}", $"Erro ao iniciar Host: {ex.Message}");
                Plugin.Log.LogError(ex);
                Shutdown();
            }
        }

        public void ConnectToHost(string host, int port = DefaultPort)
        {
            Shutdown();

            _running = true;
            Role = NetworkRole.Client;
            StatusText = ModText.T($"Connecting to {host}:{port}...", $"Conectando a {host}:{port}...");

            var connectThread = new Thread(() =>
            {
                try
                {
                    var client = new TcpClient();
                    client.NoDelay = true;
                    client.Connect(host, port);

                    AttachPeer(client);
                    Send(PacketType.Handshake, new HandshakePacket
                    {
                        PlayerName = LocalPlayerName,
                        ModVersion = Plugin.PluginVersion
                    });

                    _mainThreadActions.Enqueue(() =>
                    {
                        StatusText = ModText.T($"Connected to Host {host}:{port}", $"Conectado ao Host {host}:{port}");
                        OnPeerConnected?.Invoke();
                    });
                }
                catch (Exception ex)
                {
                    _mainThreadActions.Enqueue(() =>
                    {
                        StatusText = ModText.T($"Connection failed: {ex.Message}", $"Falha ao conectar: {ex.Message}");
                        Plugin.Log.LogWarning(StatusText);
                        Shutdown();
                    });
                }
            })
            {
                IsBackground = true,
                Name = "OstranautsMP-Connect"
            };
            connectThread.Start();
        }

        public void Send<T>(PacketType type, T payload)
        {
            if (!IsConnected || _stream == null) return;

            try
            {
                var envelope = new NetEnvelope
                {
                    Type = type,
                    Payload = JsonConvert.SerializeObject(payload)
                };
                var json = JsonConvert.SerializeObject(envelope);
                var body = Encoding.UTF8.GetBytes(json);
                var lengthPrefix = BitConverter.GetBytes(body.Length);

                lock (_sendLock)
                {
                    _stream.Write(lengthPrefix, 0, lengthPrefix.Length);
                    _stream.Write(body, 0, body.Length);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Erro ao enviar pacote {type}: {ex.Message}");
                _mainThreadActions.Enqueue(() => HandleDisconnect(ModText.T("Connection lost while sending data.", "Conexão perdida ao enviar dados.")));
            }
        }

        public void Shutdown()
        {
            _running = false;
            try { _stream?.Close(); } catch { }
            try { _peerClient?.Close(); } catch { }
            try { _listener?.Stop(); } catch { }

            _stream = null;
            _peerClient = null;
            _listener = null;
            Role = NetworkRole.Offline;
            RemotePlayerName = string.Empty;
            StatusText = "Offline";
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    var client = _listener.AcceptTcpClient();
                    client.NoDelay = true;

                    if (_peerClient != null && _peerClient.Connected)
                    {
                        // Phase 1 supports 1 Host + 1 Client; close extra connections cleanly.
                        client.Close();
                        continue;
                    }

                    AttachPeer(client);
                    _mainThreadActions.Enqueue(() =>
                    {
                        StatusText = ModText.T($"Client connected ({client.Client.RemoteEndPoint})", $"Cliente conectado ({client.Client.RemoteEndPoint})");
                        Plugin.Log.LogInfo(StatusText);
                        OnPeerConnected?.Invoke();
                    });
                }
                catch (SocketException) when (!_running)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (_running) Plugin.Log.LogWarning($"AcceptLoop error: {ex.Message}");
                }
            }
        }

        private void AttachPeer(TcpClient client)
        {
            _peerClient = client;
            _stream = client.GetStream();
            _readThread = new Thread(ReadLoop) { IsBackground = true, Name = "OstranautsMP-Read" };
            _readThread.Start();
        }

        private void ReadLoop()
        {
            var lenBuf = new byte[4];
            try
            {
                while (_running && _stream != null)
                {
                    if (!ReadExact(_stream, lenBuf, 4)) break;
                    int length = BitConverter.ToInt32(lenBuf, 0);
                    if (length <= 0 || length > 1024 * 1024)
                        throw new InvalidDataException($"Invalid packet length: {length}");

                    var body = new byte[length];
                    if (!ReadExact(_stream, body, length)) break;

                    var json = Encoding.UTF8.GetString(body);
                    var env = JsonConvert.DeserializeObject<NetEnvelope>(json);
                    if (env != null)
                    {
                        _incomingQueue.Enqueue(env);
                    }
                }
            }
            catch (Exception ex)
            {
                if (_running) Plugin.Log.LogWarning($"ReadLoop encerrado: {ex.Message}");
            }

            if (_running)
            {
                _mainThreadActions.Enqueue(() => HandleDisconnect(ModText.T("Peer disconnected.", "Peer desconectado.")));
            }
        }

        private static bool ReadExact(NetworkStream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read == 0) return false;
                offset += read;
            }
            return true;
        }

        private void HandleDisconnect(string reason)
        {
            if (Role == NetworkRole.Host)
            {
                try { _stream?.Close(); } catch { }
                try { _peerClient?.Close(); } catch { }
                _stream = null;
                _peerClient = null;
                RemotePlayerName = string.Empty;
                StatusText = ModText.T($"Host waiting for reconnect ({reason})", $"Host aguardando reconexão ({reason})");
            }
            else
            {
                Shutdown();
                StatusText = ModText.T($"Disconnected: {reason}", $"Desconectado: {reason}");
            }

            OnDisconnected?.Invoke(reason);
        }

        private void Update()
        {
            while (_mainThreadActions.TryDequeue(out var action))
            {
                try { action(); }
                catch (Exception ex) { Plugin.Log.LogError(ex); }
            }

            while (_incomingQueue.TryDequeue(out var env))
            {
                try
                {
                    if (env.Type == PacketType.Handshake)
                    {
                        var hs = JsonConvert.DeserializeObject<HandshakePacket>(env.Payload);
                        RemotePlayerName = hs?.PlayerName ?? "Player 2";
                        Plugin.Log.LogInfo($"Handshake recebido de {RemotePlayerName} (v{hs?.ModVersion})");

                        if (Role == NetworkRole.Host)
                        {
                            Send(PacketType.Handshake, new HandshakePacket
                            {
                                PlayerName = LocalPlayerName,
                                ModVersion = Plugin.PluginVersion
                            });
                        }
                    }

                    OnPacketReceived?.Invoke(env);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError($"Erro processando pacote {env.Type}: {ex}");
                }
            }
        }
    }
}
