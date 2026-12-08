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
            Eq(Route.Skip, CoopRules.EventRoute(owner: 1, local: true, ctx: 0), "событие игрока P1 у подписчика P2");
            Eq(Route.AsIs, CoopRules.EventRoute(owner: 0, local: true, ctx: 0), "событие игрока P1 у подписчика P1");
        }

        [Test]
        private static void Own_SharedEvent_HeardByBoth_AsOwner()
        {
            // the day change is raised by the unowned TimeController: P2's bar handles it as P2
            Eq(Route.AsOwner, CoopRules.EventRoute(owner: 1, local: false, ctx: null), "общее событие у P2");
            Eq(Route.AsOwner, CoopRules.EventRoute(owner: 1, local: false, ctx: 0), "общее событие, поднятое P1, у P2");
            Eq(Route.AsIs, CoopRules.EventRoute(owner: null, local: true, ctx: 1), "ничей подписчик (мир) слышит всех");
        }

        [Test]
        private static void Own_ImplicitPlayerEvent_HeardByBoth()
        {
            // an unowned player event is heard by both — so raise sites must run as the owner (Static_PlayerEventRaiseSitesReviewed)
            Eq(Route.AsOwner, CoopRules.EventRoute(owner: 1, local: true, ctx: null), "ничье событие игрока у P2");
        }

        [Test]
        private static void Own_CoroutineSeat()
        {
            Eq((int?)1, CoopRules.CoroutineSeat(1, 0, 0), "поле this важнее запустившего");
            Eq((int?)1, CoopRules.CoroutineSeat(null, 1, 0), "без this — владелец запустившего компонента");
            Eq((int?)0, CoopRules.CoroutineSeat(null, null, 0), "запустил ничей — область в момент запуска");
            Eq((int?)null, CoopRules.CoroutineSeat(null, null, null), "иначе ничья");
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
            True(ui.CanMove(1), "P2 ходит, пока у P1 окно");
            ui.Toggle("HARVEST", false, ctx: 0);
            True(ui.CanMove(0) && ui.CanMove(1), "после закрытия ходят оба");
        }

        [Test]
        private static void Model_ImplicitOpen_ExplicitClose_StucksP2()
        {
            // The original bug: opening was unowned (both hear it), closing came from P1.
            // The model shows why the raise site must run as the owner.
            var ui = new UiModel();
            ui.Toggle("HARVEST", true, ctx: null);
            ui.Toggle("HARVEST", false, ctx: 0);
            False(ui.CanMove(1), "окно P1 застряло у P2 — лодка P2 стоит");
        }

        [Test]
        private static void Model_BothPlayersWindows_Independent()
        {
            var ui = new UiModel();
            ui.Toggle("MAP", true, ctx: 1);
            ui.Toggle("MAP", true, ctx: 0);
            ui.Toggle("MAP", false, ctx: 0);
            True(ui.CanMove(0), "P1 закрыл свою карту");
            False(ui.CanMove(1), "карта P2 открыта");
            ui.Toggle("MAP", false, ctx: 1);
            True(ui.CanMove(1), "P2 закрыл свою");
        }

        // ------------------------------------------------ pause

        [Test]
        private static void Pause_OnlyPauserDrivesMenu()
        {
            // P1 paused
            True(CoopRules.PlayerInputRuns(0, paused: true), "ванильный набор P1 работает");
            False(CoopRules.PlayerInputRuns(1, paused: true), "действия P2 на паузе не работают (крестовина не открывает карту)");
            False(CoopRules.OwnEventSystemRuns(1, paused: true, p2HasFocus: false), "своя система выбора P2 на паузе стоит");
            Eq(0, CoopRules.SharedUiPad(false), "меню ведёт геймпад P1");
            // P2 paused: the shared UI is handed to P2
            Eq(1, CoopRules.SharedUiPad(true), "меню ведёт геймпад P2");
            False(CoopRules.OwnEventSystemRuns(1, paused: true, p2HasFocus: true), "своя система P2 не дублирует общую");
            True(CoopRules.PlayerInputRuns(1, paused: false) && CoopRules.OwnEventSystemRuns(1, false, false), "без паузы P2 управляет");
        }

        /// <summary>A tooltip of the shared (unowned) menu is shown by one panel only: whoever drives the menu.</summary>
        [Test]
        private static void Pause_MenuTooltipOnlyForDriver()
        {
            var R = CoopRules.Route.Skip;
            Eq(R, CoopRules.EventRoute(1, true, null, sharedUi: true, sharedSeat: 0), "меню ведёт P1 — панель P2 подсказку не показывает");
            Eq(CoopRules.Route.AsOwner, CoopRules.EventRoute(0, true, null, sharedUi: true, sharedSeat: 0), "панель P1 — показывает");
            Eq(R, CoopRules.EventRoute(0, true, null, sharedUi: true, sharedSeat: 1), "меню ведёт P2 — панель P1 молчит");
            Eq(CoopRules.Route.AsIs, CoopRules.EventRoute(1, true, 1, sharedUi: true, sharedSeat: 0), "своя подсказка P2 (явно от него) — как раньше");
            Eq(CoopRules.Route.Skip, CoopRules.EventRoute(1, true, 0, sharedUi: true, sharedSeat: 0), "подсказка P1 у P2 не показывается — как раньше");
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
                True(Math.Abs(px / 1920f - x / halfUnits) < 1e-4f, $"доля сдвига {px}");
            }
            Eq(46f, CoopRules.ClampShift(-30f, 281f, 0f, 960f, 16f), "сдвиг внутрь слева (как было: окно −30…281)");
            Eq(-59f, CoopRules.ClampShift(680f, 1003f, 0f, 960f, 16f), "сдвиг внутрь от стыка");
            Eq(0f, CoopRules.ClampShift(100f, 400f, 0f, 960f, 16f), "уже внутри");
            Eq(0f, CoopRules.ClampShift(0f, 1000f, 0f, 960f, 16f), "шире половины — не двигать");
        }

        // ------------------------------------------------ game banners

        [Test]
        private static void Banner_InPlayersHalf()
        {
            // 1920-unit canvas: left half centre −480, right +480; never at the seam (0)
            Eq(-480f, CoopRules.BannerX(0, 1920f), "P1 — центр левой половины");
            Eq(480f, CoopRules.BannerX(1, 1920f), "P2 — центр правой половины");
            True(CoopRules.BannerX(1, 2400f) > 0f && CoopRules.BannerX(0, 2400f) < 0f, "другая ширина холста — те же стороны");
        }

        // ------------------------------------------------ partner's dock screen

        [Test]
        private static void Dock_RebuildOnlyWhenIdleAtDock()
        {
            True(CoopRules.DockRebuildAllowed(true, true, true, false, false), "стоит у причала без окон — перестроить");
            False(CoopRules.DockRebuildAllowed(false, true, true, false, false), "в море — нет");
            False(CoopRules.DockRebuildAllowed(true, true, false, false, false), "открыто окно (магазин, трюм) — не сбивать");
            False(CoopRules.DockRebuildAllowed(true, true, true, true, false), "идёт свой разговор — нет");
            False(CoopRules.DockRebuildAllowed(true, true, true, false, true), "экран ещё показывается — нет");
            False(CoopRules.DockRebuildAllowed(true, false, true, false, false), "причал не известен — нет");
        }

        // ------------------------------------------------ co-op start

        [Test]
        private static void Start_WaitsForIntro()
        {
            False(CoopRules.CoopStartReady(false, false, false, false, true, false, 3, 1f), "ролик не просмотрен");
            False(CoopRules.CoopStartReady(true, true, false, false, true, false, 3, 1f), "ролик идёт");
            False(CoopRules.CoopStartReady(true, false, true, false, true, false, 3, 1f), "камеры в переходе");
            False(CoopRules.CoopStartReady(true, false, false, true, true, false, 3, 1f), "идёт вступительный разговор");
            False(CoopRules.CoopStartReady(true, false, false, false, true, true, 0, 1f), "кнопки причала ещё не появились");
            True(CoopRules.CoopStartReady(true, false, false, false, true, false, 4, 1f), "всё позади, кнопки есть");
            True(CoopRules.CoopStartReady(true, false, false, false, true, false, 0, 9f), "причал без кнопок — не дольше 8 с");
            True(CoopRules.CoopStartReady(true, false, false, false, false, false, 0, 0f), "в море — сразу");
        }

        [Test]
        private static void Start_TopPanelSync()
        {
            True(CoopRules.TopPanelNeedsShow(true, false, false), "у P1 видна, у P2 нет — показать");
            False(CoopRules.TopPanelNeedsShow(true, false, true), "у P2 открыто окно — не трогать");
            False(CoopRules.TopPanelNeedsShow(false, false, false), "у P1 тоже скрыта (вступление) — не трогать");
        }

        // ------------------------------------------------ boat 2

        [Test]
        private static void Boat2_Source()
        {
            Eq(CoopRules.Boat2Source.Saved, CoopRules.Boat2From(true, true), "файл лодки 2 важнее выбора");
            Eq(CoopRules.Boat2Source.NewBoat, CoopRules.Boat2From(false, true), "«Новая лодка»");
            Eq(CoopRules.Boat2Source.CopyOfBoat1, CoopRules.Boat2From(false, false), "по умолчанию — копия лодки 1");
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
            if (unused.Count > 0) throw new Exception("мод не зовёт: " + string.Join(", ", unused));
        }
    }
}
