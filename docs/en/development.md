# Development

[Русская версия](../ru/development.md)

For those who want to build the mod or change the code. Commit and version rules are in [CONTRIBUTING.md](../../CONTRIBUTING.md).

## What you need

- Windows, the .NET SDK, DREDGE 1.5.3 with [Winch 0.6.2](https://github.com/DREDGE-Mods/Winch/releases/tag/v0.6.2).
- The game path in the `DREDGE_DIR` variable (see CONTRIBUTING.md).

## Build

| Build | Command | What for |
|---|---|---|
| Test | `tools/build.sh` | puts the mod straight into the game; includes the test mode and the F7–F11 debug keys |
| For players | `tools/release.sh` | `local/release/ZoZeck.DredgeSplitScreenCoop.zip` and the setup program; no test code inside |

## Tests

- `tools/run-unit-tests.sh` — co-op rules and checks on the game DLL, without starting the game, in seconds.
- `tools/run-all-tests.sh` — everything: unit tests and the in-game scenarios from `tests/regression.yaml`. Needs the test build. In test mode the mod drives two virtual gamepads itself and does not touch your saves. About half an hour on one copy of the game, twice as fast on two.

Scenario commands are described in [tests/README.md](../../tests/README.md).

## How the mod works

DREDGE has one player, and all of the game's code assumes it is about that player. The mod adds a second one:

- **Player seats** (`CoopContext`): every piece of game code runs as P1 or P2. How the mod knows which — in [ownership.md](ownership.md).
- **Personal fields** (`CoopFields`): UI, input, the selection frame and boat data are swapped to the fields of the player the code runs as.
- **Events** (`CoopEvents`): a player event is heard only by that player, shared events by both.
- **Texts** (`CoopTexts`): everything players see, in the 12 game languages; the mod follows the game language and updates its labels when it changes.
- **Rules** (`CoopRules`): "who gets what" decisions are pure functions checked by unit tests.

Sources are in `src/DredgeSplitScreen/`, one file per subsystem (`CoopSleep`, `CoopWeather`, `CoopSaves`…), the entry point is `Loader.cs`.

## Second boat file

`saves-coop/dredge-saveN-p2.bin` is an array of fields with a version number (`CoopRules.P2FormatVersion`). New fields are only appended at the end and the meaning of old ones never changes, so any mod version reads what it knows. How it looks for players — in [saves.md](saves.md).
