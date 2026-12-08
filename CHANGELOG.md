# Changelog

[Русская версия](CHANGELOG_RU.md)

Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), versions: [SemVer](https://semver.org/).

## [Unreleased]

## [0.2.1] — 2026-12-08

### Fixed

- The co-op slot window could not be closed with Back (B / Esc) after a dialog over it was cancelled ("Who is playing today?", "From single").
- Cancelling the "From single" save or boat choice with Back caused an error.
- In the pause and settings menu "Save and quit" stuck out past the panel edge after the "Report a bug" button was added; the bottom row fits again.

## [0.2.0] — 2026-12-08

Public beta.

### Added

- All mod texts are in the 12 languages of the game: English, Russian, German, French, Italian, Spanish, Portuguese (Brazil), Polish, Japanese, Korean, Simplified and Traditional Chinese. They follow the game language and change at once when it is switched in the settings.
- Game version check: co-op works only on DREDGE versions the mod was tested on (now 1.5.3). After a game update to an unknown version the "Co-op (2 players)" button explains that co-op is off until the mod is updated, and co-op does not start, so co-op saves are safe; single-player works as usual. The first log line says whether the game version is supported.
- A "Report a bug" button in the bottom row of the pause and settings menu opens the bug report form on GitHub in the game's language (a free GitHub account is needed).
- Setup program for regular players `DREDGE-SplitScreen-Coop-Setup.exe` (`installer/`): finds DREDGE (Steam, GOG), installs exactly Winch 0.6.2, the version the mod is tested with, from a direct link and checks its SHA-256 (a new Winch release or a replaced file cannot break the mod); a Winch that is already 0.6.2 is left as it is, an older one is replaced, a newer one gets a warning and an offer to go back to 0.6.2; downloads the mod from the latest GitHub release, can remove the mod; a clear message when GitHub has no release yet or there is no internet. The README describes two ways to install: the setup program and manual.
- Random world events are per player — by their own panic, location and time. The same threat never runs for both at once; boats close together share one event.
- Location monsters (the night fish, the Gale Cliffs serpent, Devil's Spine and Twisted Strand monsters, crocodiles, the ice monster) appear in the same numbers as in single-player and follow the nearest boat.
- Ocean, fog, water colour and the panic effect follow the boat of each half.
- Ghost rocks are shared: they appear if at least one player needs them by panic, are visible to both and never pop up in front of anyone.
- Sleep: only when both are docked and both chose to rest; whoever chose first waits, the partner gets an invitation.
- F10 at a dock: P2's boat appears moored in a free slot of the same dock.
- Boats collide with each other (not at a dock); a collision damages both.
- One pause for both: anyone can pause; only the one who paused navigates the menu and resumes.
- Small side notifications (damage, sales, etc.) appear only in the half of the player they happened to.
- A dock slot taken by one player is not given to the other — they moor in another slot of the port; if none is free, docking is cancelled.
- One weather for the world: close together both see the same; in a zone where the world weather is impossible a player has none. Rain and snow are visible to each player at their own boat.
- Glowing rocks: apart — by each player's panic; close together — they glow for both if at least one needs it.
- The world edge holds both boats: the warning in your own half, the Leviathan for whoever sailed out; close together — one for both, far apart — one each.
- Separate co-op saves: a "Co-op (2 players)" button in the main menu, own slots in the `saves-coop` folder (single-player saves are never touched), "From single" — continue a single-player game together on a copy (boat 2 is a copy of boat 1 or a new one, as at the start of the game), "Who is playing today?" — together or alone with either boat. A co-op save is written only when both boats are docked; a message under the clock says so; on quitting — a warning which boat is at sea. Boat 2 keeps its own dock and has a different colour by default. Details: `docs/en/saves.md`.
- Teleport (the island ability and the teleport anchor) moves only the boat of whoever used it; the partner's camera stays with their boat. If the partner is already at the arrival point, the boat lands next to them in open water, not inside them.

### Changed

- Two builds: test (`tools/build.sh`, `-c Test`) and player (`tools/release.sh`, `-c Release`). The player build has no test mode, no UI and scene dumps (`scene-dump.txt` used to be written on every load) and no F7–F11 debug keys. MIT license.
- Logging: the Winch log keeps events only; frequent data (sticks, P2's input path, boat positions and speeds, world culling, the radial menu, context summary) goes to a separate record in `Logs/coop-trace/` without loss: a sample every 0.25 s, changed fields only, repeats collapsed, gzip on exit, last 5 kept (`tools/trace.py` expands it). The mod's first log line has the mod, game and Winch versions and the system; the main menu adds the game language and DLCs. The mod is in beta.
- Mod name: "DREDGE Split-Screen Co-op", author ZoZeck, ModGUID `ZoZeck.DredgeSplitScreenCoop` (was `local.DredgeSplitScreen`): the mod folder is `DREDGE/Mods/ZoZeck.DredgeSplitScreenCoop/`, the release archive is `ZoZeck.DredgeSplitScreenCoop.zip`.
- Code tests without the game (seconds): decision rules and checks on the game and mod DLLs — names, events, every place that raises a player event (`tests/README.md`).
- F10 no longer enables co-op in a single-player game: co-op lives in co-op saves only.
- Side notifications moved lower, below the save message.
- Autotests write saves to their own folder (`-dssaves`), not to the player's.

### Fixed

- Sleep notifications and the "connect a second gamepad" hint were shown in Russian in every game language.
- Vibration goes only to the gamepad of the player it happened to; the players' vibrations no longer stack (issue 45).
- A second-boat file that could not be read (broken or from a newer mod version) is no longer lost: a file from a newer version is read (unknown fields are skipped), and a copy is kept next to it before it is overwritten or the boat is recreated. In solo play the partner's boat at a distant dock is now found (issue 44).
- Changing the resolution or window size during co-op lays out the halves, tooltips and control prompts again. Before, on ultrawide screens the UI stood as a column in the middle of each half and P1's prompts spilled into P2's half (issue 43).
- P2's research or upgrade node tooltip spilled into P1's half.
- Game banners ("Research complete", upgrade, ability, trophy, book) were placed across the seam; now they appear in the half of the player the event belongs to.
- The marker above an interaction point (dock anchor, fish) was shared and visible to both; now each player has their own.
- The partner's dock screen did not refresh after a conversation unlocked new places, and the debt bar differed between players.
- After a boat sank, "Load last save" loaded the game without the second boat; "boost" errors flooded the death screen.
- The player waiting for the partner to sleep did not know how to cancel: the notification now says "hold B".
- Sleeping together: "Wake up" (B) works for either player.
- The pause menu and settings show one tooltip and one selection frame; only whoever opened them navigates.
- Notifications about a monster hitting P2 no longer show at P1.
- "Who is playing today?" window: "Together" on top, the two "Solo" buttons below, cancel with "Back".
- Inspecting a buoy moved the second player's camera to the buoy.
- After F10, P2's boat sometimes appeared inside a rock.
- P1's selection frame jumped onto P2's dock buttons.
- P2's notifications overlapped the shared clock.
- P2 got stuck at the dock after undocking ("half left the berth"): the undock event went to P1.
- A pause set by P2 with a window open was attributed to P1.
- The item tooltip covered hold cells.
- A seam on the water in the middle of each half: the reflection camera drew only into half of its texture.
- At night P2's boat and its surroundings drowned in fog: the night fog centre followed P1's boat. Now each half has its own.
- Hits from monsters, waterspouts and hazards go to the boat that was hit; before, everything went into P1's hold.
- The dimming around the map, journal, messages and encyclopedia covers the player's whole half, as in the original.
- P2's cabin windows were treated as ownerless after owners were set.
- P2's upgrade ("Floating Dock") or research window stopped closing if P1 opened and closed their own window meanwhile.
- P2's upgrade or research node tooltip appeared in P1's half.
- The second gamepad's D-pad did not open the map, journal and other windows via quick actions.
- In a new co-op game co-op started in the middle of the intro: P2 had no compass and panic eye, the dock camera did not turn on (dock buttons overlapped), the intro played in both halves. Now co-op starts after the intro.
- The story did not count P2's conversations: dialogue nodes visited by P2 were not recorded.
- The tutorial hint ("Rotate the camera…") drifted to the seam and got cut.
- A stamp placed by one player did not appear on the other's already open map.
- Game code called by "nobody" (disabled buttons, callbacks, lambdas, async methods) ran as P1: P2's selection frame got stuck on the map, P1's window "stayed open" for P2 and P2's boat could not move, both players saw the notifications. Now all such code runs as its owner (`docs/en/ownership.md`).
- Pause: only the player who paused navigates the menu; the second gamepad no longer scrolls the menu or opens the map for them.
- The small Devil's Spine fire fish did not see P2's boat.
- When the boats were far apart, the world went dark around both (pieces of islands, fishing spots).

## [0.1.0] — 2026-12-06

The first version in git: everything done before the move.

### Added

- Split screen: each player has their own camera, boat and controls on their own gamepad.
- Own abilities, lights, radial menu, spyglass; the radial menu slow-down applies to both.
- Own UI for each player: hold, dock windows, control prompts, conversations with NPCs (P2 has their own dialogue engine with shared story variables).
- Fishing is per player: fishing window, minigames, catch tray.
- P2's boat, upgrades and hold are saved in a separate file next to the save.
- Time runs while at least one player is sailing or fishing, without adding up.
- Half-screen UI layout from the mockup (scale 0.74): hold on the right, shop and storage on the left, dialogue line at the bottom left, fishing window with the tray in the left column, a shared clock in the centre, a compass for each player.
- The item tooltip and the button selection frame are per player.
- Map, journal, messages, encyclopedia open in your own half without pausing; both boats are on the map.
- Gamepad-only control prompts in co-op.
- Test mode: two virtual gamepads, scenarios, screenshots, UI export; save writing is blocked in tests.
