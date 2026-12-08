# Co-op saves

[Русская версия](../ru/saves.md)

## Single-player and co-op saves are separate

Co-op uses its own slots; the mod never touches your single-player saves.

Both folders are here: `%USERPROFILE%\AppData\LocalLow\Black Salt Games\DREDGE\`.

| Folder | What is inside |
|---|---|
| `saves` | the game's single-player saves |
| `saves-coop` | co-op saves: 4 slots, each with an extra second-boat file `…-p2.bin` |
| `backup-saves-coop` | backups of co-op slots made by the game itself |

Co-op saves stay where they are after the mod is removed.

## Getting started

In the main menu click **Co-op (2 players)** and pick a slot.

- **New game** — both boats start from scratch.
- **From single** — continue a single-player game together. The co-op slot gets a **copy** of the chosen save; the single-player save itself does not change. Then choose the second player's boat:
  - **Copy of boat 1** — the same hull, upgrades and equipment; an empty hold, no story items or relics;
  - **New boat** — as at the start of the game; upgrades are bought again.
- **Load** — the mod asks who is playing today:
  - **Together** — split screen;
  - **Solo: boat 1** or **Solo: boat 2** — one boat full screen; the other waits moored at its dock with all its cargo.

Boat 2 gets a different colour by default. You can repaint it at the shipwright.

## When the game saves

- **Together** — only when **both** boats are docked (the docks may differ). A message under the clock shows when the game is waiting for the other boat, and "Game saved" after writing.
- **Solo** — when your boat is docked.
- If you quit to the menu when saving is not possible, the game warns which boat is at sea and when the last save was. Everything since then will be lost.

## If something goes wrong

- If the second-boat file cannot be read, the mod creates the boat again and keeps the old file next to it as `…-p2.unreadable-<time>.bin`.
- If you go back to an older mod version, a file from the newer version is still read, and a copy `…-p2.newer-<time>.bin` is kept before it is overwritten.
- Before experimenting you can simply copy the `saves-coop` folder.
