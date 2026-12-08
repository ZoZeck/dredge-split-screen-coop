# Autotests

[Русская версия](README_RU.md)

Three levels, from fast to slow. New behaviour is covered by code tests where possible: they are fast and do not need the game.

| What | How to run | Time |
|---|---|---|
| **Code tests** (`tests/unit`, no game) — the main level. Co-op rules (`CoopRules`: threats, dock, sleep, event delivery, coroutine owner, pause, tutorial window, co-op start, boat 2) and model scenarios built on them (for example, the windows of two UIs). Checks on the game and mod DLLs (`StaticChecks.cs`, Mono.Cecil): every name the mod takes from the game as a string (patch targets, `AccessTools`) exists; player events exist; every place that raises a player event runs as its owner or has been reviewed ([docs/en/ownership.md](../docs/en/ownership.md)); the mod really calls the tested rules | `tools/run-unit-tests.sh` (builds the mod itself into `local/buildcheck`; the game DLL comes from `DREDGE_DIR` or `DREDGE_MANAGED`) | ~3 s |
| **In-game regression** (`tests/regression.yaml`): all scenarios in one game launch, with `reset` between them (co-op off, the save is re-read from disk); scenarios are split between two copies of the game | `tools/run-all-tests.sh` (`tools/run-all-tests.sh 04 18` — only these; `DREDGE_DIR2=none` — one copy) | ~40 s per scenario; 52 scenarios ≈ 35 min on one copy, twice as fast on two |
| One scenario | `DREDGE_DIR=…/DREDGE tools/run-test.sh <file> <sec>` | ~1 min |

`tools/run-all-tests.sh` runs the code tests first, then the in-game ones; exit code 1 on failure.

In test mode the mod connects two virtual gamepads and runs the scenario line by line. Saves are not written in tests.

**Game copies.** The main one is `DREDGE_DIR`, the second is `DREDGE_DIR2`, for example `…/DREDGE-2` (a copy of the game folder with `steam_appid.txt` next to the exe; both are started straight from the exe, Steam must be running). Each copy has its own mod, `autotest.txt` and `Logs`, and its own lock `local/lock-<folder>` — whoever holds it plays. `tools/build.sh` builds the mod into the main copy and copies it to all others (a copy busy with a running game — later with `tools/sync-mod.sh`).

- `regression.yaml` — regression scenarios with `expect` checks, all in one file: `tools/run-all-tests.sh` runs them all, `tools/run-scenario.sh <name>` runs one.
- `scenarios.yaml` — exploration scenarios without checks (screenshots, state dumps, performance), all in one file: `tools/run-scenario.sh <name>` runs one, `tools/run-scenario.sh` lists the scenarios of both files.
- `fixtures/test-save/` — the test save the game starts from.

## Scenario commands (main ones)

| Command | What it does |
|---|---|
| `continue`, `waitfor game 120`, `coop` | load the save and turn co-op on |
| `press p1 A [sec]`, `hold`/`release`, `stick p1 left x y` | input from a player's gamepad |
| `drive p2 <x> 0 <z> <sec>`, `drive p1 poi 60` | boat autopilot |
| `click <part of button path>` | press a UI button (in co-op the path contains `CoopHalf_P1` / `GameCanvas_P2`) |
| `minigame <type>`, `teleport <point>` | replace the minigame, move the boat to a fishing spot |
| `call <Type> <Method> [part of path]` | call a game method (for example, show the catch tray) |
| `terminal p2 <command>` | a game console command as a player (`world.event GreatWhite`, `damage`) |
| `shot <name>`, `state`, `hull`, `near` | screenshot, state, hull damage, distances to world events. The screenshot is taken at the end of the frame: commands after `shot` up to the next `wait`/`expect` end up in the frame — add a `wait` |
| `ability p1\|p2 <name>` | use an ability as a player (manifest — island teleport, lights, etc.) |
| `savewrites on\|off` | allow the game to write saves — only into the `-dssaves` test folder; `reset` restores it |
| `lang <code>`, `modnote <text key> [p1\|p2]`, `gameversion <version>\|off` | switch the game language (`de`, `ja-JP`, `zh-Hant`…); show a mod notification in the current language; pretend another game version |
| `clicktext <label>`, `objinfo <part of path>` | press a button by its label; object components and their event subscribers |
| `layoutof <object name>`, `slotinfo`, `expect slotwindow / noslotwindow / settingsrowfits` | rectangles and layout settings of an object's parent and siblings; the slot windows; the co-op slot window is open / closed; the pause menu bottom row fits in the panel |
| `waitfor title`, `expect coopsaves / coopon / coopoff / bannerdock / bannersaved / bannernone / parked / soloboat2 / p2savedock` | co-op saves: see [docs/en/saves.md](../docs/en/saves.md) |
| `hitprobe <p1\|p2>` | a real monster hit (the player's sensor and damage) on a player's boat |
| `threats` | dump world event and monster data |
| `edge <p1\|p2> <soft\|hard\|home>`, `together <p1\|p2>`, `tomodifier <p> Fog`, `toghostrock <p>` | put the boat past the world edge / next to the partner / into a fog zone / at ghost rocks |
| `sanity <p> <0..1>`, `spawnmarrow <p>`, `eventsof`, `env`, `ghostrocks`, `lights` | player panic, a night fish nearby, current events, environment per camera, rocks, lights |
| `givefish <p> N`, `sellall <p>`, `repairall <p>`, `notes`, `nearmate <p> M`, `perf <label> <sec>` | fish into the hold, "sell all" at an open shop, "repair all", notification counter mark, move the boat to the partner, FPS measurement |
| `section <name>`, `reset` | scenario mark in a full run; reset between scenarios without restarting the game |
| `waitfor <condition> [sec]` | wait for a condition |
| `expect <condition> [sec]` | check: writes `TEST EXPECT <condition>: PASS/FAIL` |

## `expect` conditions

`gamepad` (gamepad-only icons for both), `clockcenter`, `running` (the game is not paused), `p1focus`/`p2focus` (the selection frame is on a button of the player's own UI), `p1map`/`p2map`/`p1nomap`/`p2nomap` (the map is open in the player's half), `p1tooltip`/`p2tooltip` (the tooltip is visible in the player's half), `p1window-<TYPE>`/`p2window-<TYPE>` (a game window is open for the player, the type from `UIWindowType`), `p1fishwindow` (the fishing window is in the player's half left of the hold), `p1tray` (the catch tray is visible left of the hold), `hitonlytarget` (after `hitprobe` only the hit boat took damage), `p1mapscrim`/`p2mapscrim` (the map dimming covers the whole half), `p1event-<name|none>`/`p2event-…`, `p1warning`/`p2warning` (world edge), `near`, `marrowtarget-p1|p2`, `oceanunderboats`, `fogclearunderboats`, `fogdiffers`, `p1panicvisual`/`p2panicvisual`, `ghostrocks`, `ghostrocksappearfar`, `p1fish-N`/`p2hull-N`, `p1notified`/`p2quiet`, `paused`, `pausedbyp1`/`pausedbyp2`, `dockedapart`, `p1research`/`p2research`, `seamclosed` (seam pixels), `oneleviathan`, `sleeping`/`p1waitssleep`, `p2startdocked`, `p2spawnclear`, `p2notesclear`, and also `p1docked`, `p2docked`, `p1undocked`, `p1harvest`, …

A new condition is a method in `src/DredgeSplitScreen/CoopTestExpect.cs` and a line in `CoopTest.StartWaitFor`.

More: `interactsplit` (the icon above an interaction point is per player, seen only by their camera), `bannerp2` (the game's last banner is in P2's half), `p1nowindows`/`p2nowindows`, `p1noframestale`/`p2noframestale`, `p1nearvisible`/`p2nearvisible`, `p1poiparticles`/`p2poiparticles`, `mapstampsync`, `tutorialinhalf`, `p1topui`/`p2topui`, `p2dockcam`, `p2freshboat`.

## Live mode (playing "by hand" with commands)

For a long in-game check: the game starts and waits for commands until it is closed.

```
KEEP=1 tools/live-start.sh local/live-resume.txt   # KEEP=1 — continue from the previous test saves
tools/live.sh 10 "status" "go p2 poi 60"          # send commands, show new log lines after 10 s
```

The start scenario must end with the `live` command; after that commands are read from `live.txt` in the mod folder (written by `tools/live.sh`) until `end`. The copy is `DREDGE_DIR2`, or `DREDGE_DIR` if there is no second copy, the saves are test ones (`local/testdata/<copy>`).

| Command | What it does |
|---|---|
| `status` | day, time, money; for each player the place, dock, input layer, open windows, conversation, hold; quests |
| `go p2 <x> <z> [sec]`, `go p2 poi [sec]`, `go p2 dock`, `stop p2` | autopilot, does not wait: the scenario goes on; steers around obstacles, reverses when stuck |
| `pois p2` | fishing spots the player can fish with their equipment, by distance |
| `talk p2 [sec]` | press A while the player is in a conversation |
| `autofish p2 [off]` | fishing minigame: press X in time |
| `tooltipdiag`, `interactdiag` | where each player's tooltip and interaction icon are |
| `monsters` | night fish: where they are, whom they target, what their sensor sees |
| `settings p1\|p2 on\|off` | the settings screen as a player, without pausing |

In test mode the log records who asks to show a notification and as which player (`TEST NOTESRC`, the first 30), and the delivery stack (`TEST NOTE stack`, the first 12).

## Test saves

`run-test.sh` starts the game with `-dssaves local/testdata/<copy>` and before that fills the folder from the fixture `tests/fixtures/test-save` (test slot 1 and settings; `tools/env.sh` gives the files the names the game expects). Autotests never touch the player's saves in LocalLow — otherwise both game copies would share one folder.
