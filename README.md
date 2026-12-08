<div align="center">

# DREDGE Split-Screen Co-op

**Local co-op for DREDGE: two players, two gamepads, one screen.**

Beta · Windows · Winch mod · [Русская версия](README_RU.md)

![DREDGE Split-Screen Co-op: two boats at sunset by the Greater Marrow lighthouse](docs/images/hero.jpg)

</div>

<p align="center"><img src="docs/images/trailer.webp" alt="Trailer: two players in different parts of the map at the same time" width="960"></p>

## Features

- **Split screen.** Each player has their own half: camera, compass, notifications, tooltips.
- **Your own boat.** Hold, trawl, upgrades, colours, abilities — separate for each player and saved between sessions.
- **Play independently.** Fish, talk to townsfolk, trade, dock and sail wherever you like, even at opposite ends of the map.
- **Shared world.** Money, dock storage, story progress and time of day are shared.
- **Separate co-op saves.** Your single-player saves are never touched.

## Requirements

| | |
|---|---|
| Game | DREDGE 1.5.3 on Steam or GOG (not the Microsoft Store version) |
| Mod loader | [Winch 0.6.2](https://github.com/DREDGE-Mods/Winch/releases/tag/v0.6.2) — the version the mod is tested with; newer ones may work, but are not checked |
| System | Windows |
| Language | All 12 languages of the game: the mod's texts follow the language chosen in the game settings |
| Controllers | **Two gamepads.** Keyboard and mouse are not used in co-op |

## Installation

### Easy: setup program

1. Download `DREDGE-SplitScreen-Coop-Setup.exe` from [Releases](../../releases) and run it.
2. Windows may show "Windows protected your PC" — the setup is not signed. Click **More info → Run anyway**.
3. The setup finds DREDGE by itself (Steam or GOG); check the folder and click **Install**. It downloads the mod and, if needed, the [Winch](https://github.com/DREDGE-Mods/Winch) mod loader: the setup always installs Winch 0.6.2, the version the mod is tested with, and checks the file's checksum. If your Winch is newer, the setup warns that co-op may not work right and offers to go back to 0.6.2.
4. Start the game — the main menu now has a **Co-op (2 players)** button.

To update the mod, run the setup again (**Update**).

### Advanced: manual

1. Install [Winch 0.6.2](https://github.com/DREDGE-Mods/Winch/releases/tag/v0.6.2): unpack `Winch.zip` into the DREDGE folder.
2. Download `ZoZeck.DredgeSplitScreenCoop.zip` from [Releases](../../releases).
3. Create the folder `DREDGE/Mods/ZoZeck.DredgeSplitScreenCoop/` and unpack the archive into it.
4. Start the game — the main menu now has a **Co-op (2 players)** button.

## Uninstalling

**If you installed with the setup program:** run `DREDGE-SplitScreen-Coop-Setup.exe` again and click **Remove the mod**. It deletes the mod folder and takes the mod off Winch's mod list.

**If you installed manually:** delete the folder `DREDGE/Mods/ZoZeck.DredgeSplitScreenCoop/`.

In both cases:

- your single-player saves are not affected, and the game starts as before;
- co-op saves stay in `%USERPROFILE%\AppData\LocalLow\Black Salt Games\DREDGE\` — the `saves-coop` folder and its backups in `backup-saves-coop`. If you no longer need them, delete these two folders;
- Winch stays, because other mods may use it. To turn it off too, delete `winhttp.dll` from the DREDGE folder: without it Winch does not start and the game runs without mods.

## Getting started

1. Connect both gamepads. The first one is **player 1** (left half), the second is **player 2** (right half).
2. Main menu → **Co-op (2 players)** → pick a slot:
   - **New Game** — both players start with a fresh boat;
   - **From single** — continue one of your single-player games together, on a copy. Player 2 gets a copy of boat 1 (equipment, empty hold) or a new boat.
3. When loading a slot, answer **Who is playing today?** — *Together*, *Solo: boat 1* or *Solo: boat 2*.

## Own and shared

| Each player has their own | Shared by both |
|---|---|
| Boat, hold, trawl, upgrades, colours, flag | Money |
| Abilities, camera, map, panic | Storage at the dock |
| Dock screens, tooltips, notifications | Story progress and relics |
| | Time of day |

## Good to know

| | How it works |
|---|---|
| **Time** | Runs while at least one player is sailing or fishing, at normal speed |
| **Saving** | Only when **both** boats are docked (docks may differ). A message under the clock tells you when the game is waiting for the other boat. More: [co-op saves](docs/en/saves.md) |
| **Sleep** | Both boats docked and both players choose to rest. Either player can wake up |
| **Pause** | Either player can pause; only the one who paused controls the menu |
| **Map** | Opens in your half only and does not pause the game |
| **Monsters** | React to the boat they meet; damage goes to the boat that was hit |

## Known limitations

- Two gamepads are required; there is no keyboard + gamepad mode.
- Players are assigned by gamepad connection order; reconnecting a gamepad mid-game is not handled specially.
- Late-game regions and story events have been tested in co-op less than the start of the game.
- The DLCs (The Pale Reach, The Iron Rig) were not tested separately.

## Reporting a bug

In the game: pause menu → **Report a bug**. Or fill in the [bug report form](../../issues/new?template=bug_report.yml) (a free GitHub account is needed) and attach two files from the game folder:

- `DREDGE/Logs/latest.log` — game and mod log;
- the newest file in `DREDGE/Logs/coop-trace/` — the mod's detailed record.

Say what you were doing, which player it happened to (left or right half) and what you expected. A screenshot helps a lot.

## License

[MIT](LICENSE). DREDGE is a trademark of Black Salt Games. This mod is not affiliated with Black Salt Games or Team17.
