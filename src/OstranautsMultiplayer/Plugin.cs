using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using OstranautsMultiplayer.Network;
using OstranautsMultiplayer.Sync;
using OstranautsMultiplayer.UI;
using UnityEngine;

namespace OstranautsMultiplayer
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.ostranauts.multiplayer";
        public const string PluginName = "Ostranauts Multiplayer";
        public const string PluginVersion = "0.7.3";

        public static Plugin Instance { get; private set; }
        public static ManualLogSource Log { get; private set; }

        public NetworkManager Network { get; private set; }
        public CrewSyncManager CrewSync { get; private set; }
        public TimeSyncManager TimeSync { get; private set; }
        public InteractionSyncManager InteractionSync { get; private set; }
        public InventorySyncManager InventorySync { get; private set; }
        public ConstructionSyncManager ConstructionSync { get; private set; }
        public VitalsAndNpcSyncManager VitalsAndNpcSync { get; private set; }
        public SaveSyncManager SaveSync { get; private set; }

        private Harmony _harmony;
        private GameObject _runtimeHost;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            ModText.Init(Config);

            // Keep the game running when the window is unfocused (essential for 2-window local testing & alt-tabbing in MP)
            Application.runInBackground = true;

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll();

            _runtimeHost = new GameObject("OstranautsMultiplayerRuntime");
            DontDestroyOnLoad(_runtimeHost);
            _runtimeHost.hideFlags = HideFlags.HideAndDontSave;

            Network = _runtimeHost.AddComponent<NetworkManager>();
            CrewSync = _runtimeHost.AddComponent<CrewSyncManager>();
            TimeSync = _runtimeHost.AddComponent<TimeSyncManager>();
            InteractionSync = _runtimeHost.AddComponent<InteractionSyncManager>();
            InventorySync = _runtimeHost.AddComponent<InventorySyncManager>();
            ConstructionSync = _runtimeHost.AddComponent<ConstructionSyncManager>();
            VitalsAndNpcSync = _runtimeHost.AddComponent<VitalsAndNpcSyncManager>();
            SaveSync = _runtimeHost.AddComponent<SaveSyncManager>();
            _runtimeHost.AddComponent<MultiplayerOverlay>();

            Log.LogInfo($"{PluginName} v{PluginVersion} initialized! Press F9 in-game to open the Multiplayer menu.");
        }

        private void OnDestroy()
        {
            Network?.Shutdown();
            _harmony?.UnpatchSelf();
            if (_runtimeHost != null)
            {
                Destroy(_runtimeHost);
                _runtimeHost = null;
            }
            if (Instance == this)
                Instance = null;
        }
    }
}
