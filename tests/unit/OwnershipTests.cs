using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil.Cil;
using Route = DredgeSplitScreen.CoopRules.Route;

namespace DredgeSplitScreen
{
    /// <summary>
    /// "Whose code" rules and scenarios on their model — without the game.
    /// Seats: 0 = P1, 1 = P2, null — nobody's / outside any scope.
    /// </summary>
    internal static partial class Program
    {
        // ------------------------------------------------ event delivery

        [Test]
        private static void Own_PlayerEventOfP1_NotHeardByP2()
        {
            Eq(Route.Skip, CoopRules.EventRoute(owner: 1, local: true, ctx: 0), "P1's player event at a P2 subscriber");
            Eq(Route.AsIs, CoopRules.EventRoute(owner: 0, local: true, ctx: 0), "P1's player event at a P1 subscriber");
        }

        [Test]
        private static void Own_SharedEvent_HeardByBoth_AsOwner()
        {
            // the day change is raised by the unowned TimeController: P2's bar handles it as P2
            Eq(Route.AsOwner, CoopRules.EventRoute(owner: 1, local: false, ctx: null), "shared event at P2");
            Eq(Route.AsOwner, CoopRules.EventRoute(owner: 1, local: false, ctx: 0), "shared event raised by P1, at P2");
            Eq(Route.AsIs, CoopRules.EventRoute(owner: null, local: true, ctx: 1), "an ownerless subscriber (the world) hears everyone");
        }

        [Test]
        private static void Own_ImplicitPlayerEvent_HeardByBoth()
        {
            // an unowned player event is heard by both — so raise sites must run as the owner (Static_PlayerEventRaiseSitesReviewed)
            Eq(Route.AsOwner, CoopRules.EventRoute(owner: 1, local: true, ctx: null), "ownerless player event at P2");
        }

        [Test]
        private static void Own_CoroutineSeat()
        {
            Eq((int?)1, CoopRules.CoroutineSeat(1, 0, 0), "the this field wins over the starter");
            Eq((int?)1, CoopRules.CoroutineSeat(null, 1, 0), "no this — owner of the starting component");
            Eq((int?)0, CoopRules.CoroutineSeat(null, null, 0), "started by nobody's — scope at start time");
            Eq((int?)null, CoopRules.CoroutineSeat(null, null, null), "otherwise nobody's");
        }

        // ------------------------------------------------ model: UI windows

        /// <summary>
        /// Model of two UIs: each has its own list of open windows (UIController.showingWindowTypes).
        /// The "window shown/hidden" event is a player event; delivery is CoopRules.EventRoute.
        /// A player's boat can move only if the list is empty (PlayerController.OnGameWindowToggled).
        /// </summary>
        private sealed class UiModel
        {
            public readonly List<string>[] Open = { new List<string>(), new List<string>() };
            public void Toggle(string window, bool show, int? ctx)
            {
                for (int seat = 0; seat < 2; seat++)
                {
                    if (CoopRules.EventRoute(seat, local: true, ctx: ctx) == Route.Skip) continue;
                    if (show) { if (!Open[seat].Contains(window)) Open[seat].Add(window); }
                    else Open[seat].Remove(window);
                }
            }
            public bool CanMove(int seat) => Open[seat].Count == 0;
        }

        [Test]
        private static void Model_WindowOfP1_OpenAndCloseAsP1_P2KeepsMoving()
        {
            var ui = new UiModel();
            ui.Toggle("HARVEST", true, ctx: 0);
            True(ui.CanMove(1), "P2 moves while P1 has a window open");
            ui.Toggle("HARVEST", false, ctx: 0);
            True(ui.CanMove(0) && ui.CanMove(1), "after closing both move");
        }

        [Test]
        private static void Model_ImplicitOpen_ExplicitClose_StucksP2()
        {
            // The original bug: opening was unowned (both hear it), closing came from P1.
            // The model shows why the raise site must run as the owner.
            var ui = new UiModel();
            ui.Toggle("HARVEST", true, ctx: null);
            ui.Toggle("HARVEST", false, ctx: 0);
            False(ui.CanMove(1), "P1's window stuck at P2 — P2's boat stops");
        }

        [Test]
        private static void Model_BothPlayersWindows_Independent()
        {
            var ui = new UiModel();
            ui.Toggle("MAP", true, ctx: 1);
            ui.Toggle("MAP", true, ctx: 0);
            ui.Toggle("MAP", false, ctx: 0);
            True(ui.CanMove(0), "P1 closed their map");
            False(ui.CanMove(1), "P2's map is open");
            ui.Toggle("MAP", false, ctx: 1);
            True(ui.CanMove(1), "P2 closed theirs");
        }

        // ------------------------------------------------ pause

        [Test]
        private static void Pause_OnlyPauserDrivesMenu()
        {
            // P1 paused
            True(CoopRules.PlayerInputRuns(0, paused: true), "P1's vanilla action set works");
            False(CoopRules.PlayerInputRuns(1, paused: true), "P2's actions do not work while paused (the d-pad does not open the map)");
            False(CoopRules.OwnEventSystemRuns(1, paused: true, p2HasFocus: false), "P2's own event system is stopped while paused");
            Eq(0, CoopRules.SharedUiPad(false), "P1's gamepad drives the menu");
            // P2 paused: the shared UI is handed to P2
            Eq(1, CoopRules.SharedUiPad(true), "P2's gamepad drives the menu");
            False(CoopRules.OwnEventSystemRuns(1, paused: true, p2HasFocus: true), "P2's own system does not duplicate the shared one");
            True(CoopRules.PlayerInputRuns(1, paused: false) && CoopRules.OwnEventSystemRuns(1, false, false), "without pause P2 is in control");
        }

        /// <summary>A tooltip of the shared (unowned) menu is shown by one panel only: whoever drives the menu.</summary>
        [Test]
        private static void Pause_MenuTooltipOnlyForDriver()
        {
            var R = CoopRules.Route.Skip;
            Eq(R, CoopRules.EventRoute(1, true, null, sharedUi: true, sharedSeat: 0), "P1 drives the menu — P2's panel does not show the hint");
            Eq(CoopRules.Route.AsOwner, CoopRules.EventRoute(0, true, null, sharedUi: true, sharedSeat: 0), "P1's panel shows it");
            Eq(R, CoopRules.EventRoute(0, true, null, sharedUi: true, sharedSeat: 1), "P2 drives the menu — P1's panel is silent");
            Eq(CoopRules.Route.AsIs, CoopRules.EventRoute(1, true, 1, sharedUi: true, sharedSeat: 0), "P2's own hint (explicitly from P2) — as before");
            Eq(CoopRules.Route.Skip, CoopRules.EventRoute(1, true, 0, sharedUi: true, sharedSeat: 0), "P1's hint is not shown at P2 — as before");
        }

        // ------------------------------------------------ tutorial window

        [Test]
        private static void Tutorial_StepsStayInHalf()
        {
            const float s = 0.75f;                 // scale of the half
            float halfUnits = 960f / s;            // width of the half in its own units
            foreach (var px in new[] { -480f, 480f, 0f })
            {
                var (x, _) = CoopRules.TutorialOffsetInHalf(px, 0f, s);
                // same fraction: px / 1920 == x / (half width in units)
                True(Math.Abs(px / 1920f - x / halfUnits) < 1e-4f, $"shift fraction {px}");
            }
            Eq(46f, CoopRules.ClampShift(-30f, 281f, 0f, 960f, 16f), "shift inwards from the left (was: window −30…281)");
            Eq(-59f, CoopRules.ClampShift(680f, 1003f, 0f, 960f, 16f), "shift inwards from the seam");
            Eq(0f, CoopRules.ClampShift(100f, 400f, 0f, 960f, 16f), "already inside");
            Eq(0f, CoopRules.ClampShift(0f, 1000f, 0f, 960f, 16f), "wider than the half — do not move");
        }

        // ------------------------------------------------ game banners

        [Test]
        private static void Banner_InPlayersHalf()
        {
            // 1920-unit canvas: left half centre −480, right +480; never at the seam (0)
            Eq(-480f, CoopRules.BannerX(0, 1920f), "P1 — centre of the left half");
            Eq(480f, CoopRules.BannerX(1, 1920f), "P2 — centre of the right half");
            True(CoopRules.BannerX(1, 2400f) > 0f && CoopRules.BannerX(0, 2400f) < 0f, "another canvas width — same sides");
        }

        // ------------------------------------------------ partner's dock screen

        [Test]
        private static void Dock_RebuildOnlyWhenIdleAtDock()
        {
            True(CoopRules.DockRebuildAllowed(true, true, true, false, false), "docked with no windows — rebuild");
            False(CoopRules.DockRebuildAllowed(false, true, true, false, false), "at sea — no");
            False(CoopRules.DockRebuildAllowed(true, true, false, false, false), "a window is open (shop, hold) — do not disturb");
            False(CoopRules.DockRebuildAllowed(true, true, true, true, false), "own dialogue running — no");
            False(CoopRules.DockRebuildAllowed(true, true, true, false, true), "screen still showing — no");
            False(CoopRules.DockRebuildAllowed(true, false, true, false, false), "dock unknown — no");
        }

        // ------------------------------------------------ co-op start

        [Test]
        private static void Start_WaitsForIntro()
        {
            False(CoopRules.CoopStartReady(false, false, false, false, true, false, 3, 1f), "cutscene not watched");
            False(CoopRules.CoopStartReady(true, true, false, false, true, false, 3, 1f), "cutscene playing");
            False(CoopRules.CoopStartReady(true, false, true, false, true, false, 3, 1f), "cameras in transition");
            False(CoopRules.CoopStartReady(true, false, false, true, true, false, 3, 1f), "intro dialogue running");
            False(CoopRules.CoopStartReady(true, false, false, false, true, true, 0, 1f), "dock buttons have not appeared yet");
            True(CoopRules.CoopStartReady(true, false, false, false, true, false, 4, 1f), "all done, buttons are there");
            True(CoopRules.CoopStartReady(true, false, false, false, true, false, 0, 9f), "dock without buttons — no longer than 8 s");
            True(CoopRules.CoopStartReady(true, false, false, false, false, false, 0, 0f), "at sea — at once");
        }

        [Test]
        private static void Start_TopPanelSync()
        {
            True(CoopRules.TopPanelNeedsShow(true, false, false), "visible at P1, not at P2 — show");
            False(CoopRules.TopPanelNeedsShow(true, false, true), "P2 has a window open — leave it");
            False(CoopRules.TopPanelNeedsShow(false, false, false), "hidden at P1 too (intro) — leave it");
        }

        // ------------------------------------------------ boat 2

        [Test]
        private static void Boat2_Source()
        {
            Eq(CoopRules.Boat2Source.Saved, CoopRules.Boat2From(true, true), "the boat 2 file wins over the choice");
            Eq(CoopRules.Boat2Source.NewBoat, CoopRules.Boat2From(false, true), "\"New boat\"");
            Eq(CoopRules.Boat2Source.CopyOfBoat1, CoopRules.Boat2From(false, false), "by default — a copy of boat 1");
        }

        // ------------------------------------------------ the mod really calls the rules

        /// <summary>Every CoopRules rule checked by the tests above is called by mod code (not left only in tests).</summary>
        [Test]
        private static void Static_ModUsesRules()
        {
            var rules = new[] { "EventRoute", "CoroutineSeat", "PlayerInputRuns", "OwnEventSystemRuns", "SharedUiPad",
                                "TutorialOffsetInHalf", "ClampShift", "CoopStartReady", "TopPanelNeedsShow", "Boat2From",
                                "CoopSaveAllowed", "NearestSeat", "TooltipSplitWidth", "TeleportNeedsShift", "CullBand", "BannerX", "DockRebuildAllowed" };
            var called = new HashSet<string>();
            foreach (var t in AllModTypes())
                foreach (var m in t.Methods.Where(x => x.HasBody && x.DeclaringType.Name != "CoopRules"))
                    foreach (var i in m.Body.Instructions)
                        if ((i.OpCode.Code == Code.Call || i.OpCode.Code == Code.Callvirt) && i.Operand is Mono.Cecil.MethodReference r && r.DeclaringType.Name == "CoopRules")
                            called.Add(r.Name);
            var unused = rules.Where(r => !called.Contains(r)).ToList();
            if (unused.Count > 0) throw new Exception("the mod does not call: " + string.Join(", ", unused));
        }
    }
}
