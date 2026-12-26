using Newtonsoft.Json;
using OstranautsMultiplayer.Network;
using UnityEngine;

namespace OstranautsMultiplayer.Sync
{
    /// <summary>
    /// Keeps pause state and time scale synchronized from Host to Client.
    /// </summary>
    public class TimeSyncManager : MonoBehaviour
    {
        private bool _lastPaused;
        private float _lastTimeScale = -1f;
        private float _heartbeatTimer;

        private void Start()
        {
            var net = Plugin.Instance.Network;
            net.OnPacketReceived += HandlePacket;
            net.OnPeerConnected += SendCurrentStateIfHost;
        }

        private void SendCurrentStateIfHost()
        {
            var net = Plugin.Instance.Network;
            if (net.Role != NetworkRole.Host || !net.IsConnected || CrewSim.objInstance == null) return;

            _lastPaused = CrewSim.Paused;
            _lastTimeScale = Time.timeScale;
            net.Send(PacketType.TimeState, new TimeStatePacket
            {
                IsPaused = _lastPaused,
                TimeScale = _lastTimeScale
            });
        }

        private void Update()
        {
            var net = Plugin.Instance.Network;
            if (net == null || !net.IsConnected || CrewSim.objInstance == null) return;

            if (net.Role == NetworkRole.Host)
            {
                bool paused = CrewSim.Paused;
                float scale = Time.timeScale;
                _heartbeatTimer += Time.unscaledDeltaTime;

                if (paused != _lastPaused || Mathf.Abs(scale - _lastTimeScale) > 0.01f || _heartbeatTimer >= 2f)
                {
                    _heartbeatTimer = 0f;
                    _lastPaused = paused;
                    _lastTimeScale = scale;
                    net.Send(PacketType.TimeState, new TimeStatePacket
                    {
                        IsPaused = paused,
                        TimeScale = scale
                    });
                }
            }
        }

        private void HandlePacket(NetEnvelope env)
        {
            if (env.Type != PacketType.TimeState) return;
            if (Plugin.Instance.Network.Role != NetworkRole.Client) return;
            if (CrewSim.objInstance == null) return;

            var pkt = JsonConvert.DeserializeObject<TimeStatePacket>(env.Payload);
            if (pkt == null) return;

            if (CrewSim.Paused != pkt.IsPaused)
            {
                CrewSim.QueuePause(pkt.IsPaused, 0f);
            }

            if (!pkt.IsPaused && pkt.TimeScale > 0f && Mathf.Abs(Time.timeScale - pkt.TimeScale) > 0.01f)
            {
                Time.timeScale = pkt.TimeScale;
            }
        }
    }
}
