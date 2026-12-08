# Who runs the code: how the mod keeps two players apart

[Русская версия](../ru/ownership.md)

## The problem

DREDGE is written for one player: the UI, input, the selection frame and boat data exist once, and all of the game's code assumes it works with them. The mod adds a second set of these "personal" fields and swaps in the right one depending on **which player the game's code is running as** — P1 or P2.

Code that runs as "nobody" sees P1's fields. That is the typical bug: "P2 is controlled by P1's code" — for example, P2's window is closed by P1's selection frame. So the core of the mod is finding the right owner for every piece of code.

## How the owner is found

| What runs | Whose code it is |
|---|---|
| Methods of player objects (`Update`, `Start`, physics, etc.) | the object's owner: P2's boat, UI, windows and tooltips belong to P2 |
| A gamepad button press | the gamepad's player |
| UI navigation and buttons | the player the UI belongs to; in the shared pause menu — whoever paused |
| Deferred code: coroutines, lambdas, async methods, animations | whoever started or created it |
| Place monsters | the player whose boat is closer |
| The world and shared UI | nobody: works as in the original game |

## Events

The game reports a lot through events: "window opened", "fish caught", "boat docked".

- A **player event** (the list is in `CoopEvents`) is heard only by the player it was raised as.
- **Other events** are heard by both, but each handler runs as its owner.
- A player event raised as "nobody" is heard by **both** — and that is almost always a bug. For example, a window opens for both but closes only for P1, so it gets "stuck" at P2.

## How it is checked

- The unit test `Static_PlayerEventRaiseSitesReviewed` reads the game DLL and finds **all** places that raise a player event. If the mod cannot find the owner of a place by itself, the place must be reviewed by hand and listed with a reason in `tests/unit/ReviewedRaiseSites.cs`. After a game update a new place fails the test until it is reviewed.
- During play every player event raised as "nobody" is written to the log (`raised outside any player scope`) with a stack trace. This shows places the static check does not catch.

Code: `CoopContext` (which player the code runs as), `CoopFields` (personal fields), `CoopOwnership` (owners of objects and deferred code), `CoopEvents` (event delivery), rules — `CoopRules`.
