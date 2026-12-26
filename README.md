# OstranautsMP

An open-source **co-op multiplayer mod** for **Ostranauts** (Unity 6 Mono / BepInEx 5 + Harmony).

> **Status:** Early playable prototype (`v0.6.0`). Two players can connect over LAN/IP (or locally via two game instances), automatically sync the Host's save to the Client, control separate crew members in real time on the same ship or across loaded ships, chat, open doors, and drop/pick up/exchange items.
>
> **Open to everyone:** Fork, open issues, submit PRs, and help push Ostranauts multiplayer forward!

---

## What Works Today

- **Host / Client Networking (TCP):** Length-prefixed JSON packet transport (`NetworkManager`) with thread-safe main-thread dispatch, handshake, and clean reconnect/disconnect handling.
- **Independent 2-Player Crew Control:**
  - Host can spawn a second player-controlled crew member (`MP_Player2`) next to them and automatically register them in the player's `Company` (with airlock and shore leave permissions).
  - Client automatically switches camera & control to `MP_Player2` via `CrewSim.CycleCrew` and syncs the exact name, body type, and face parts from the Host.
  - Local autonomous NPC/AutoTask AI (`GetMove2`, `ProcessAutoTasks`, non-player `AIIssueOrder`) and `Pathfinder.UpdateManual` are blocked on remote-controlled characters so players have full manual control without AI interference.
- **Real-Time Movement & Cross-Ship Transitions:**
  - 20 Hz position, rotation, and animation-state synchronization with smooth `LateUpdate` interpolation.
  - Supports walking across airlocks between loaded ships (e.g., OKLG station ↔ docked player ship).
- **Pause & Time Scale Sync:** Host's pause state and time acceleration (`1x`, `4x`, etc.) mirror to the Client.
- **Basic World Interaction Sync:** Replicates player-initiated world interactions (`QueueInteraction`) such as opening/closing doors (`MSPortalOpenStart`), while filtering out internal system/encounter/tutorial/social-combat triggers (`Sys*`, `ENC*`, `Tut*`, `STK*`, `Social*`).
- **Item & Inventory Sync:**
  - Synchronizes floor drops (`GUIInventoryItem.MoveToGround`, `PlaceOnGround`, `CondOwner.DropCO`), equipment slotting (`Slot.AddCO`), and container/pocket placement (`Container.AddCOSimple`).
  - Automatically spawns missing starter items on the remote peer with matching IDs using `DataHandler.GetCondOwner(strCODef, id)`.
- **In-Game Overlay (`F9`):** Host/Join UI, crew list, P2 spawner, live queue/sync diagnostics, feature toggles, and in-game chat (with `CrewSim.Typing` keyboard lock so typing doesn't trigger game shortcuts).
- **Automatic Save / Join-in-Progress Sync (`v0.6.0`):**
  - Host can snapshot the live game (`OstranautsMP_HostSync`) and stream the `.zip` in 64 KB TCP chunks to the Client (manually or automatically on connect).
  - Client writes the save to disk (`OstranautsMP_ClientSync`), auto-loads it via `LoadManager.OnLoadSelectedSave` (works from the Main Menu or in-game!), notifies the Host when loaded, and automatically receives `MP_Player2`.
- **Developer Workflow:**
  - Multi-instance local testing support (`OstranautsMultiInstance` plugin + `Application.runInBackground = true`).
  - Hot-reload with **BepInEx ScriptEngine (`F6`)** — rebuild and reload without restarting the game.
  - Automated verification suite (`verify.ps1`, 11 tests) validating deployment, `Mono.Cecil` debug symbols, Harmony patch targets against `Assembly-CSharp.dll`, interaction filters, and TCP packet round-trips.

---

## Planned / Roadmap

- [x] **Automatic Save / Join-in-Progress Sync:** Transfer the Host's current save archive to the Client on connect so friends don't need to share the save folder manually. *(Added in v0.6.0!)*
- [ ] **Ship Navigation & Console Sync (`NavStation`):** Synchronize piloting controls, RCS/torch thrust, orbital coordinates, and docking state so one player can pilot while the other repairs/walks inside.
- [ ] **Construction, Deconstruction & Ship Systems:** Synchronize installing/uninstalling walls, floors, conduits, batteries, switches, and ship power/atmosphere state.
- [ ] **Steam P2P / Lobbies Transport:** Leverage the `com.rlabrecque.steamworks.net.dll` already bundled with Ostranauts for seamless Steam friend invites with zero port forwarding.
- [ ] **3+ Players Support:** Extend `NetworkManager` from 1 Host + 1 Client to multiple simultaneous clients, each with their own assigned crew member.
- [ ] **Full Inventory UI Refresh & Equipment Visuals:** Sync live container/suit changes cleanly when both players inspect the same crate or equip EVA gear.
- [ ] **Binary Serialization & Delta Compression:** Move high-frequency packets (`CrewTransformState`, ship physics) from JSON to compact binary framing for lower bandwidth and GC overhead.

---

## Project Structure

```text
OstranautsMP/
├── src/
│   ├── OstranautsMultiplayer/        # Main hot-reloadable mod (deployed to BepInEx/scripts)
│   │   ├── Network/                  # TCP transport & packet definitions
│   │   ├── Patches/                  # Harmony patches (AI, Pathfinder, Interactions, Inventory)
│   │   ├── Sync/                     # Crew, Time, Interaction, and Inventory sync managers
│   │   └── UI/                       # F9 IMGUI overlay & chat
│   └── OstranautsMultiInstance/      # Lightweight startup plugin (deployed to BepInEx/plugins)
│                                     # Patches MainMenu.EnsureSingleInstance before scene load
├── tests/
│   └── OstranautsMultiplayer.Tests/  # Automated verification suite (Mono.Cecil, Harmony, TCP)
├── verify.ps1                        # One-command build + deploy + test script
├── LICENSE                           # MIT License
└── README.md
```

---

## Prerequisites & Setup

**You do NOT need Unity installed.** You only need:

1. **Ostranauts** (Steam / Unity 6 Mono build).
2. **[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)** (`winget install Microsoft.DotNet.SDK.8`).
3. **[BepInEx 5.4.23.x (win_x64)](https://github.com/BepInEx/BepInEx/releases)** extracted into your Ostranauts root directory.
4. *(Optional, for hot-reload with `F6`)* **[BepInEx.Debug ScriptEngine](https://github.com/BepInEx/BepInEx.Debug/releases)** (`ScriptEngine.dll` in `BepInEx/plugins/`, with `LoadOnStart = true` in `BepInEx/config/com.bepis.bepinex.scriptengine.cfg`).
5. *(Optional, for local 2-window testing)* Remove the `single-instance=` line from `Ostranauts_Data/boot.config`.

---

## Building & Running Tests

Set `OSTRANAUTS_DIR` (or pass `-GameDir`) to your Ostranauts install folder and run:

```powershell
.\verify.ps1 -GameDir "D:\SteamLibrary\steamapps\common\Ostranauts"
```

This will:
1. Build and deploy `OstranautsMultiInstance.dll` to `BepInEx/plugins/`.
2. Build and deploy `OstranautsMultiplayer.dll` + `.pdb` to `BepInEx/scripts/`.
3. Run all 11 automated verification tests (deployment, `Mono.Cecil` symbol reading, Harmony target validation against `Assembly-CSharp.dll`, interaction filters, and TCP round-trips).

---

## Quick Test Guide (2 Local Windows)

1. Launch two instances of `Ostranauts.exe` directly (not via Steam's Play button) and load the **same save** in both windows.
2. Press **`F9`** if the overlay isn't visible.
3. On **Window 1 (Host):** click **Criar Host**, then click **Criar Tripulante P2 (ao meu lado)**.
4. On **Window 2 (Client):** keep `127.0.0.1:7777` and click **Conectar**.
5. After making code changes and running `.\verify.ps1`, press **`F6`** in both open windows to hot-reload without restarting the game.

---

## Contributing

Contributions of all kinds are welcome — bug fixes, new sync managers (NavStation, power/gas, save transfer, Steam P2P), refactoring, or testing!

1. Fork the repository and create a feature branch.
2. Make your changes and run `.\verify.ps1` to ensure all checks pass.
3. Open a Pull Request describing what you changed and how you tested it.

## License

Released under the [MIT License](LICENSE).
