using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Mono.Cecil;
using Newtonsoft.Json;
using OstranautsMultiplayer.Network;
using OstranautsMultiplayer.Sync;

namespace OstranautsMultiplayer.Tests
{
    internal static class Program
    {
        private static readonly string GameDir = Environment.GetEnvironmentVariable("OSTRANAUTS_DIR")
            ?? @"D:\SteamLibrary\steamapps\common\Ostranauts";
        private static int _passed;
        private static int _failed;

        private static int Main()
        {
            // Ensure Unity/Game managed assemblies resolve cleanly during reflection tests
            string managedDir = Path.Combine(GameDir, "Ostranauts_Data", "Managed");
            string bepCoreDir = Path.Combine(GameDir, "BepInEx", "core");
            AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
            {
                string dllName = new AssemblyName(args.Name).Name + ".dll";
                string p1 = Path.Combine(managedDir, dllName);
                if (File.Exists(p1)) return Assembly.LoadFrom(p1);
                string p2 = Path.Combine(bepCoreDir, dllName);
                if (File.Exists(p2)) return Assembly.LoadFrom(p2);
                return null;
            };

            Console.WriteLine("=== OstranautsMultiplayer Automated Verification Suite ===");

            RunTest("Deploy: ScriptEngine.dll installed", TestScriptEngineInstalled);
            RunTest("Deploy: OstranautsMultiInstance.dll installed in plugins", TestMultiInstancePluginInstalled);
            RunTest("Deploy: boot.config allows multiple instances", TestBootConfigMultiInstance);
            RunTest("Deploy: ScriptEngine LoadOnStart=true", TestScriptEngineConfig);
            RunTest("Deploy: DLL + PDB present in BepInEx\\scripts", TestScriptsFilesPresent);
            RunTest("Deploy: No duplicate plugin in BepInEx\\plugins", TestNoDuplicateInPlugins);
            RunTest("ScriptEngine: Mono.Cecil ReadModule with ReadSymbols=true", TestMonoCecilReadsSymbols);
            RunTest("Harmony: All [HarmonyPatch] targets exist in Assembly-CSharp", TestHarmonyPatchTargets);
            RunTest("Plugin: OnDestroy cleans up runtime & Harmony", TestPluginOnDestroyExists);
            RunTest("SaveSync: LoadManager reflection targets exist in Assembly-CSharp", TestSaveSyncTargets);
            RunTest("InteractionSync: Filters internal/encounter/system interactions", TestInteractionFiltering);
            RunTest("InventorySync: Filters body parts/wounds but allows real items", TestInventoryFilters);
            RunTest("ConstructionSync: WorkManager, Placeholder, and Ship APIs exist", TestConstructionTargets);
            RunTest("VitalsAndNpcSync: KO, Kill, Ship.GetPeople, and GameOver APIs exist", TestVitalsAndNpcTargets);
            RunTest("Localization: Defaults to EN and switches cleanly to PT", TestLocalization);
            RunTest("Network: TCP length-prefixed packet round-trip for all PacketTypes", TestTcpPacketRoundTrip);

            Console.WriteLine();
            Console.WriteLine($"RESULT: {_passed} passed, {_failed} failed.");
            return _failed == 0 ? 0 : 1;
        }

        private static void RunTest(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"  [PASS] {name}");
                Console.ResetColor();
            }
            catch (Exception ex)
            {
                _failed++;
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"  [FAIL] {name}");
                Console.WriteLine($"         {ex.Message}");
                Console.ResetColor();
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static void TestScriptEngineInstalled()
        {
            string sePath = Path.Combine(GameDir, "BepInEx", "plugins", "ScriptEngine.dll");
            Assert(File.Exists(sePath), $"Missing {sePath}");
        }

        private static void TestMultiInstancePluginInstalled()
        {
            string miPath = Path.Combine(GameDir, "BepInEx", "plugins", "OstranautsMultiInstance.dll");
            Assert(File.Exists(miPath), $"Missing {miPath} (required to patch MainMenu.EnsureSingleInstance before scene load)");
        }

        private static void TestBootConfigMultiInstance()
        {
            string cfgPath = Path.Combine(GameDir, "Ostranauts_Data", "boot.config");
            Assert(File.Exists(cfgPath), $"Missing {cfgPath}");
            string text = File.ReadAllText(cfgPath);
            Assert(!text.Contains("single-instance="), "boot.config still contains 'single-instance=' which blocks 2nd instance");
        }

        private static void TestScriptEngineConfig()
        {
            string cfgPath = Path.Combine(GameDir, "BepInEx", "config", "com.bepis.bepinex.scriptengine.cfg");
            Assert(File.Exists(cfgPath), $"Missing {cfgPath}");
            string text = File.ReadAllText(cfgPath);
            Assert(text.Contains("LoadOnStart = true"), "ScriptEngine config must have 'LoadOnStart = true'");
        }

        private static void TestScriptsFilesPresent()
        {
            string scriptsDir = Path.Combine(GameDir, "BepInEx", "scripts");
            string dll = Path.Combine(scriptsDir, "OstranautsMultiplayer.dll");
            string pdb = Path.Combine(scriptsDir, "OstranautsMultiplayer.pdb");
            Assert(File.Exists(dll), $"Missing deployed DLL: {dll}");
            Assert(File.Exists(pdb), $"Missing deployed PDB: {pdb}");
            Assert(new FileInfo(dll).Length > 0, "Deployed DLL is empty");
            Assert(new FileInfo(pdb).Length > 0, "Deployed PDB is empty");
        }

        private static void TestNoDuplicateInPlugins()
        {
            string pluginsDir = Path.Combine(GameDir, "BepInEx", "plugins");
            var dupes = Directory.GetFiles(pluginsDir, "OstranautsMultiplayer.dll", SearchOption.AllDirectories);
            Assert(dupes.Length == 0, $"Duplicate DLL found in plugins: {string.Join(", ", dupes)}");
        }

        private static void TestMonoCecilReadsSymbols()
        {
            string dll = Path.Combine(GameDir, "BepInEx", "scripts", "OstranautsMultiplayer.dll");
            var readerParams = new ReaderParameters { ReadSymbols = true };
            using var module = ModuleDefinition.ReadModule(dll, readerParams);
            Assert(module.HasSymbols, "Mono.Cecil loaded module but HasSymbols is false");
            Assert(module.Types.Any(t => t.Name == "Plugin"), "Plugin type not found in deployed DLL");
        }

        private static void TestHarmonyPatchTargets()
        {
            var modAsm = typeof(Plugin).Assembly;
            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            int patchClassesChecked = 0;

            foreach (var type in modAsm.GetTypes())
            {
                var attrs = type.GetCustomAttributes<HarmonyPatch>(false).ToArray();
                if (attrs.Length == 0) continue;

                patchClassesChecked++;
                foreach (var attr in attrs)
                {
                    var targetType = attr.info.declaringType;
                    var methodName = attr.info.methodName;
                    Assert(targetType != null, $"{type.Name}: HarmonyPatch declaringType is null");
                    Assert(!string.IsNullOrEmpty(methodName), $"{type.Name}: HarmonyPatch methodName is empty");

                    var methods = targetType.GetMethods(flags).Where(m => m.Name == methodName).ToArray();
                    Assert(methods.Length > 0, $"{type.Name}: Target method {targetType.FullName}.{methodName} NOT FOUND in Assembly-CSharp!");

                    // Verify Prefix/Postfix methods exist and parameters match target method or Harmony special names
                    var patchMethods = type.GetMethods(flags)
                        .Where(m => m.Name == "Prefix" || m.Name == "Postfix")
                        .ToArray();
                    Assert(patchMethods.Length > 0, $"{type.Name}: No Prefix or Postfix method defined");

                    var targetParamNames = new HashSet<string>(methods.SelectMany(m => m.GetParameters().Select(p => p.Name)));
                    foreach (var pm in patchMethods)
                    {
                        foreach (var p in pm.GetParameters())
                        {
                            bool isSpecial = p.Name.StartsWith("__");
                            Assert(isSpecial || targetParamNames.Contains(p.Name),
                                $"{type.Name}.{pm.Name}: Parameter '{p.Name}' does not match any parameter of {targetType.Name}.{methodName}");
                        }
                    }
                }
            }

            Assert(patchClassesChecked >= 3, $"Expected at least 3 Harmony patch classes, found {patchClassesChecked}");
        }

        private static void TestPluginOnDestroyExists()
        {
            var m = typeof(Plugin).GetMethod("OnDestroy", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            Assert(m != null, "Plugin.OnDestroy() must exist for clean ScriptEngine hot-reloads");
        }

        private static void TestSaveSyncTargets()
        {
            var lm = typeof(Ostranauts.Core.LoadManager);
            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            Assert(lm.GetMethod("SaveGame", flags, null, new[] { typeof(string), typeof(int), typeof(bool) }, null) != null,
                "LoadManager.SaveGame(string, int, bool) not found");
            Assert(lm.GetMethod("LoadSaveInfos", flags) != null,
                "LoadManager.LoadSaveInfos() not found");
            Assert(lm.GetMethod("OnLoadSelectedSave", flags, null, new[] { typeof(Ostranauts.Core.Models.SaveInfo) }, null) != null,
                "LoadManager.OnLoadSelectedSave(SaveInfo) not found");
        }

        private static void TestInteractionFiltering()
        {
            string[] mustIgnore =
            {
                "SysExtraTimeZero",
                "ENCFirstDockOKLG",
                "ENCFinish",
                "TutStep1",
                "PlotAdvance",
                "DialogGreet",
                "WalkToTile",
                "ActWalk",
                "IdleStand",
                "AIThink",
                "PickupItem",
                "DropItem",
                "Inventory",
                "STKStrangerMeet_Intro"
            };

            foreach (var name in mustIgnore)
            {
                Assert(InteractionSyncManager.ShouldIgnoreInteraction(name),
                    $"Expected '{name}' to be ignored by InteractionSyncManager");
            }

            string[] mustAllow =
            {
                "MSPortalOpenStart",
                "MSPortalCloseStart",
                "TogglePower",
                "UseConsole",
                "ACTRepair"
            };

            foreach (var name in mustAllow)
            {
                Assert(!InteractionSyncManager.ShouldIgnoreInteraction(name),
                    $"Expected '{name}' to be ALLOWED by InteractionSyncManager");
            }

            Assert(InteractionSyncManager.ShouldIgnoreInteraction("ACTInstallWall"),
                "ACTInstallWall must be ignored by InteractionSyncManager (handled authoritatively by ConstructionSyncManager)");
            Assert(InteractionSyncManager.ShouldIgnoreInteraction("ACTUninstallWall"),
                "ACTUninstallWall must be ignored by InteractionSyncManager (handled authoritatively by ConstructionSyncManager)");
        }

        private static void TestInventoryFilters()
        {
            Assert(InventorySyncManager.IsIgnoredNameOrSlot("BodyarmUpperLC02", "Arm: Upper Left", "Arm: Upper Left", "armUpperL"),
                "Body parts must be ignored by InventorySyncManager");
            Assert(InventorySyncManager.IsIgnoredNameOrSlot("WoundArmFractureL", "Left Arm", "Left Arm", "WoundArmFractureL"),
                "Wounds must be ignored by InventorySyncManager");
            Assert(InventorySyncManager.IsIgnoredNameOrSlot("ItmSocialMove", "Social", "Social Moves", "Social"),
                "Social moves must be ignored by InventorySyncManager");
            Assert(!InventorySyncManager.IsIgnoredNameOrSlot("ItmDrinkRiceWine", "Bottle of Rice Wine", "Bottle of Rice Wine", "heldR"),
                "Real held items must NOT be ignored by InventorySyncManager");
            Assert(!InventorySyncManager.IsIgnoredNameOrSlot("ItmHelmetEVA01", "EVA Helmet", "EVA Helmet", "helmet"),
                "Real equipment items must NOT be ignored by InventorySyncManager");

            var slotsCoUs = typeof(Slots).GetField("coUs", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert(slotsCoUs != null && slotsCoUs.FieldType == typeof(CondOwner),
                "Slots.coUs field must exist on Assembly-CSharp Slots type for accurate slot owner resolution");

            var cont = typeof(Container);
            Assert(cont.GetMethod("GetCOs", new[] { typeof(bool), typeof(CondTrigger) }) != null, "Container.GetCOs missing");
            Assert(cont.GetMethod("RemoveCO", new[] { typeof(CondOwner), typeof(bool) }) != null, "Container.RemoveCO missing");
            Assert(cont.GetMethod("Redraw", Type.EmptyTypes) != null, "Container.Redraw missing");
            Assert(typeof(CondOwner).GetField("pairInventoryXY") != null, "CondOwner.pairInventoryXY missing");
        }

        private static void TestConstructionTargets()
        {
            var wm = typeof(WorkManager);
            Assert(wm.GetMethod("AddTask", new[] { typeof(Task2), typeof(int) }) != null, "WorkManager.AddTask(Task2, int) missing");
            Assert(wm.GetMethod("RemoveTask", new[] { typeof(Task2) }) != null, "WorkManager.RemoveTask(Task2) missing");
            Assert(wm.GetMethod("RemoveTask", new[] { typeof(string) }) != null, "WorkManager.RemoveTask(string) missing");
            Assert(wm.GetMethod("GetTask", new[] { typeof(string), typeof(string) }) != null, "WorkManager.GetTask missing");

            var ph = typeof(Placeholder);
            Assert(ph.GetField("strInstalledCO") != null, "Placeholder.strInstalledCO missing");
            Assert(ph.GetField("strActionCO") != null, "Placeholder.strActionCO missing");
            Assert(ph.GetField("strInstallIA") != null, "Placeholder.strInstallIA missing");
            Assert(ph.GetMethod("Cancel", new[] { typeof(CondOwner) }) != null, "Placeholder.Cancel missing");

            var dh = typeof(DataHandler);
            Assert(dh.GetMethod("GetCOPlaceholder", new[] { typeof(CondOwner), typeof(CondOwner), typeof(string) }) != null,
                "DataHandler.GetCOPlaceholder missing");

            var ship = typeof(Ship);
            Assert(ship.GetMethod("AddCO", new[] { typeof(CondOwner), typeof(bool) }) != null, "Ship.AddCO(CondOwner, bool) missing");
            Assert(ship.GetMethod("RemoveCO", new[] { typeof(CondOwner), typeof(bool) }) != null, "Ship.RemoveCO missing");
            Assert(ship.GetMethod("UpdatePower", Type.EmptyTypes) != null, "Ship.UpdatePower missing");

            var itemType = typeof(Item);
            Assert(itemType.GetProperty("fLastRotation") != null, "Item.fLastRotation property missing");
        }

        private static void TestVitalsAndNpcTargets()
        {
            var co = typeof(CondOwner);
            Assert(co.GetField("bAlive") != null, "CondOwner.bAlive missing");
            Assert(co.GetProperty("Kill") != null, "CondOwner.Kill property missing");
            Assert(co.GetMethod("KO", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null, "CondOwner.KO missing");
            Assert(co.GetMethod("SetCondAmount", new[] { typeof(string), typeof(double), typeof(double) }) != null, "CondOwner.SetCondAmount missing");
            Assert(co.GetMethod("GetCondAmount", new[] { typeof(string) }) != null, "CondOwner.GetCondAmount missing");
            Assert(typeof(Ship).GetMethod("GetPeople", new[] { typeof(bool) }) != null, "Ship.GetPeople(bool) missing");
            Assert(typeof(CanvasManager).GetMethod("GameOver", new[] { typeof(CondOwner) }) != null, "CanvasManager.GameOver(CondOwner) missing");
        }

        private static void TestLocalization()
        {
            Assert(UI.ModText.Current == UI.ModLanguage.EN, "Default language must be EN");
            Assert(UI.ModText.T("Host Game", "Criar Host") == "Host Game", "EN translation mismatch");
            UI.ModText.SetLanguage(UI.ModLanguage.PT, save: false);
            Assert(UI.ModText.T("Host Game", "Criar Host") == "Criar Host", "PT translation mismatch");
            UI.ModText.SetLanguage(UI.ModLanguage.EN, save: false);
        }

        private static void TestTcpPacketRoundTrip()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                using var client = new TcpClient();
                client.Connect(IPAddress.Loopback, port);
                using var server = listener.AcceptTcpClient();

                var testEnvelopes = new[]
                {
                    MakeEnv(PacketType.Handshake, new HandshakePacket { PlayerName = "P1", ModVersion = Plugin.PluginVersion }),
                    MakeEnv(PacketType.SpawnCrew, new SpawnCrewPacket { CrewId = "MP_Player2", CrewName = "P2", ShipRegId = "OKLG", LocalX = 1.5f, LocalY = -2.25f, AssignToClient = true }),
                    MakeEnv(PacketType.CrewTransformState, new CrewTransformStatePacket { CrewId = "Hao Wu", ShipRegId = "OKLG", LocalX = 3.1f, LocalY = 4.2f, RotZ = 90f, AnimStateId = 2 }),
                    MakeEnv(PacketType.TimeState, new TimeStatePacket { IsPaused = true, TimeScale = 4f }),
                    MakeEnv(PacketType.InteractionOrder, new InteractionOrderPacket { ActorCrewId = "Hao Wu", TargetId = "door-1", InteractionName = "MSPortalOpenStart", IsInsert = true }),
                    MakeEnv(PacketType.ItemTransfer, new ItemTransferPacket
                    {
                        Action = ItemTransferAction.DropToFloor,
                        ItemId = "crate-1",
                        ItemName = "Smart Crate",
                        TargetOwnerId = "MP_Player2",
                        ShipRegId = "OKLG",
                        LocalX = 4f,
                        LocalY = 5f,
                        RotZ = 90f,
                        ContainedItems = new System.Collections.Generic.List<ContainedItemData>
                        {
                            new ContainedItemData { ItemId = "wrench-1", ItemTemplateName = "ItmWrench01", ItemName = "Wrench", GridX = 0, GridY = 0 }
                        }
                    }),
                    MakeEnv(PacketType.WorkTaskSync, new WorkTaskSyncPacket { IsRemove = false, Duty = "Construct", Interaction = "ACTInstallWall", TaskName = "Install Wall", TargetCoId = "ph-1", TileShipRegId = "OKLG", TileIndex = 42, IsManual = true }),
                    MakeEnv(PacketType.WorldPartSync, new WorldPartSyncPacket { Action = WorldPartAction.SpawnPart, PartId = "wall-1", TemplateName = "ItmWall01", ShipRegId = "OKLG", LocalX = 2f, LocalY = 3f, RotZ = 180f, UpdateTiles = true }),
                    MakeEnv(PacketType.CrewVitalsSync, new CrewVitalsPacket { CrewId = "MP_Player2", IsAlive = false, IsUnconscious = true, AnimStateId = 5, Conditions = new System.Collections.Generic.Dictionary<string, double> { { "StatBlood", 0.5 } } }),
                    MakeEnv(PacketType.NpcBatchState, new NpcBatchStatePacket { Npcs = new System.Collections.Generic.List<NpcStateData> { new NpcStateData { NpcId = "cop-1", ShipRegId = "OKLG", LocalX = 10f, LocalY = 12f, RotZ = 45f, AnimStateId = 1, IsAlive = true, IsUnconscious = false } } }),
                    MakeEnv(PacketType.SaveTransferStart, new SaveTransferStartPacket { SaveName = "OstranautsMP_ClientSync", TotalBytes = 1024, TotalChunks = 1, SaveInfoJson = "[]" }),
                    MakeEnv(PacketType.SaveTransferChunk, new SaveTransferChunkPacket { ChunkIndex = 0, DataBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3, 4 }) }),
                    MakeEnv(PacketType.SaveTransferEnd, new SaveTransferEndPacket { SaveName = "OstranautsMP_ClientSync", TotalBytes = 1024 }),
                    MakeEnv(PacketType.SaveLoadedReady, new SaveLoadedReadyPacket { PlayerName = "P2" }),
                    MakeEnv(PacketType.ChatMessage, new ChatMessagePacket { Sender = "P1", Text = "olá mundo!" })
                };

                var cStream = client.GetStream();
                var sStream = server.GetStream();

                foreach (var sent in testEnvelopes)
                {
                    byte[] body = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(sent));
                    byte[] len = BitConverter.GetBytes(body.Length);
                    cStream.Write(len, 0, 4);
                    cStream.Write(body, 0, body.Length);

                    byte[] rLen = new byte[4];
                    ReadExact(sStream, rLen, 4);
                    int length = BitConverter.ToInt32(rLen, 0);
                    Assert(length == body.Length, $"Length mismatch: expected {body.Length}, got {length}");

                    byte[] rBody = new byte[length];
                    ReadExact(sStream, rBody, length);
                    var received = JsonConvert.DeserializeObject<NetEnvelope>(Encoding.UTF8.GetString(rBody));
                    Assert(received != null && received.Type == sent.Type && received.Payload == sent.Payload,
                        $"Round-trip mismatch for {sent.Type}");
                }
            }
            finally
            {
                listener.Stop();
            }
        }

        private static NetEnvelope MakeEnv<T>(PacketType type, T payload) => new NetEnvelope
        {
            Type = type,
            Payload = JsonConvert.SerializeObject(payload)
        };

        private static void ReadExact(NetworkStream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                Assert(read > 0, "Unexpected EOF during TCP round-trip test");
                offset += read;
            }
        }
    }
}
