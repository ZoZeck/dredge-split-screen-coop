using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Fast tests of the co-op rules (CoopRules) — no game, no packages.
    /// Each [Test] method checks one rule. Run: tools/run-unit-tests.sh (exit code 1 on failure).
    /// </summary>
    internal static partial class Program
    {
        [AttributeUsage(AttributeTargets.Method)] private sealed class Test : Attribute { }

        private static void Eq<T>(T expected, T actual, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception($"{what}: expected {expected}, got {actual}");
        }

        private static void True(bool v, string what) => Eq(true, v, what);
        private static void False(bool v, string what) => Eq(false, v, what);

        private static int Main()
        {
            var tests = typeof(Program).GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
                .Where(m => m.GetCustomAttribute<Test>() != null).OrderBy(m => m.Name).ToList();
            int fail = 0;
            foreach (var t in tests)
            {
                try { t.Invoke(null, null); Console.WriteLine($"PASS {t.Name}"); }
                catch (TargetInvocationException e) { fail++; Console.WriteLine($"FAIL {t.Name}: {e.InnerException?.Message}"); }
            }
            Console.WriteLine($"TOTAL: {tests.Count - fail}/{tests.Count} passed");
            return fail == 0 ? 0 : 1;
        }

        // ------------------------------------------------ threats

        [Test] static void Threats_GhostBoatsAreOneFamily()
        {
            Eq("GhostBoat", CoopRules.ThreatFamily("GhostBoat_Pirate"), "pirate");
            Eq("GhostBoat", CoopRules.ThreatFamily("GhostBoat_Player3"), "player 3");
            Eq("Waterspout", CoopRules.ThreatFamily("Waterspout_Corrupt"), "waterspout");
            Eq("Leviathan", CoopRules.ThreatFamily("LeviathanAttack"), "leviathan");
            Eq("Whale", CoopRules.ThreatFamily("SpermWhale"), "sperm whale");
            Eq("Whale", CoopRules.ThreatFamily("WhaleSighting"), "whale");
            Eq("GreatWhite", CoopRules.ThreatFamily("GreatWhite"), "shark — on its own");
        }

        [Test] static void Threats_SameFamilyNeverAtBothAtOnce()
        {
            False(CoopRules.RandomEventAllowed(0, "GhostBoat", "GhostBoat", false), "ghost ship at P2 — P1 does not get one");
            True(CoopRules.RandomEventAllowed(0, "GreatWhite", "GhostBoat", false), "another threat — allowed");
            True(CoopRules.RandomEventAllowed(1, "Ravens", null, false), "partner has nothing — allowed");
        }

        [Test] static void Threats_EyesOnlyForP1()
        {
            False(CoopRules.RandomEventAllowed(1, "Eyes", null, true), "\"Eyes\" are tied to P1's boat");
            True(CoopRules.RandomEventAllowed(0, "Eyes", null, true), "at P1 — allowed");
        }

        [Test] static void Threats_NearbyBoatsShareOneEvent()
        {
            False(CoopRules.MayRollEvent(1, true, true, false), "close, P1 has an event — P2 does not roll");
            False(CoopRules.MayRollEvent(1, true, false, true), "close, both free — P1 rolls for both");
            True(CoopRules.MayRollEvent(1, true, false, false), "close, P1 docked — P2 rolls");
            True(CoopRules.MayRollEvent(0, true, false, true), "P1 rolls");
            True(CoopRules.MayRollEvent(1, false, true, true), "apart — each their own");
        }

        [Test] static void Threats_LeviathanAtEdge_NearOneApartTwo()
        {
            False(CoopRules.DirectEventAllowed(true, "Leviathan", "Leviathan"), "close — one Leviathan");
            True(CoopRules.DirectEventAllowed(false, "Leviathan", "Leviathan"), "apart — two Leviathans");
            True(CoopRules.DirectEventAllowed(true, "Leviathan", null), "close, partner has none — it appears");
        }

        [Test] static void Monsters_HuntNearestWithHysteresis()
        {
            Eq(1, CoopRules.NearestSeat(null, 100, 20, 15), "first choice — the nearest");
            Eq(1, CoopRules.NearestSeat(1, 30, 40, 15), "P1 closer by only 10 m — target does not change");
            Eq(0, CoopRules.NearestSeat(1, 20, 40, 15), "P1 closer by 20 m — target changes");
            Eq(0, CoopRules.NearestSeat(0, 50, 40, 15), "P2 closer by 10 m — stays on P1");
        }

        // ------------------------------------------------ rocks

        [Test] static void GhostRocks_NeededByOneVisibleToBoth()
        {
            Eq(CoopRules.RockAction.Show, CoopRules.GhostRock(false, true, 1f, 0f, 0.3f, 500, 18, 10, 25, false), "P2 panics — the rock appears");
            Eq(CoopRules.RockAction.Keep, CoopRules.GhostRock(true, true, 1f, 0f, 0.3f, 3, 18, 10, 25, true), "P1 calm nearby — the rock stays");
        }

        [Test] static void GhostRocks_NeverPopIntoView()
        {
            Eq(CoopRules.RockAction.Keep, CoopRules.GhostRock(false, true, 0f, 0f, 0.3f, 5, 18, 10, 25, false), "P1 within 10 m — does not appear");
            Eq(CoopRules.RockAction.Keep, CoopRules.GhostRock(true, true, 1f, 1f, 0.3f, 50, 50, 10, 25, true), "not needed but seen by a camera — does not vanish");
            Eq(CoopRules.RockAction.Hide, CoopRules.GhostRock(true, true, 1f, 1f, 0.3f, 50, 50, 10, 25, false), "not needed and not seen — vanishes");
            Eq(CoopRules.RockAction.Keep, CoopRules.GhostRock(false, false, 0f, 0f, 0.3f, 18, 18, 10, 25, false), "does not appear by day");
        }

        [Test] static void LoreRocks_NearBothApartOwn()
        {
            Eq((true, true), CoopRules.LoreGlow(true, false, true), "close — for both");
            Eq((true, false), CoopRules.LoreGlow(true, false, false), "apart — for its own player");
            Eq((false, false), CoopRules.LoreGlow(false, false, true), "nobody needs it");
        }

        // ------------------------------------------------ weather

        [Test] static void Weather_WorldWeatherStaysWhileSomeoneHasIt()
        {
            True(CoopRules.WorldWeatherMayStay(true, false), "snow at P1, impossible at P2 — world snow stays");
            False(CoopRules.WorldWeatherMayStay(false, false), "impossible for both — changes");
        }

        // ------------------------------------------------ dock

        private static readonly List<(float x, float z)> GreaterMarrow = new List<(float, float)> { (2f, 1f), (2f, 6f), (5.5f, 3.5f) };

        [Test] static void Dock_TakenSlotGoesToNearestFree()
        {
            var occ = new List<bool> { false, false, true };
            Eq(0, CoopRules.DockSlot(2, GreaterMarrow, occ, 4f, 0f), "P1's slot taken — nearest free one");
            Eq(1, CoopRules.DockSlot(1, GreaterMarrow, occ, 4f, 0f), "the chosen one is free — it stays");
            Eq(-1, CoopRules.DockSlot(2, GreaterMarrow, new List<bool> { true, true, true }, 4f, 0f), "all taken — no docking");
        }

        [Test] static void Dock_SlotsAreOccupiedOnlyByDockedOrDockingMate()
        {
            True(CoopRules.SlotOccupied(5.5f, 3.5f, true, 5.5f, 3.4f, false, false, 1.5f), "partner is in the slot");
            False(CoopRules.SlotOccupied(2f, 1f, true, 5.5f, 3.5f, false, false, 1.5f), "neighbouring slot 4.3 m away — free");
            False(CoopRules.SlotOccupied(5.5f, 3.5f, false, 5.5f, 3.5f, false, false, 1.5f), "partner sails past — not taken");
            True(CoopRules.SlotOccupied(2f, 6f, false, 30f, 30f, true, true, 1.5f), "partner is docking here");
        }

        [Test] static void Dock_StartP2NextToP1()
        {
            Eq((2, 0), CoopRules.StartDockSlots(GreaterMarrow, 5.5f, 3.5f), "P1 in slot 2 — P2 in the nearest (0)");
            Eq((0, 2), CoopRules.StartDockSlots(GreaterMarrow, 2f, 1.2f), "P1 in slot 0 — P2 in the nearest (2, 4.3 m away)");
            Eq((0, -1), CoopRules.StartDockSlots(new List<(float, float)> { (0f, 0f) }, 0f, 0f), "one slot — P2 in the water");
        }

        // ------------------------------------------------ sleep

        [Test] static void Sleep_OnlyWhenBothDockedAndBothChose()
        {
            var wants = new bool[2];
            False(CoopRules.SleepRequest(0, wants, true, true), "P1 chose — waits for P2");
            True(wants[0], "P1 is waiting");
            True(CoopRules.SleepRequest(1, wants, true, true), "P2 chose — the night passes");
            False(wants[0] || wants[1], "waiting cleared");
        }

        [Test] static void Sleep_PartnerAtSeaMeansWait()
        {
            var wants = new bool[2];
            False(CoopRules.SleepRequest(0, wants, true, false), "partner at sea — no sleep");
            wants[1] = true;
            False(CoopRules.SleepRequest(0, wants, true, false), "even if the partner is \"waiting\" but not docked");
        }

        [Test] static void Sleep_LeavingDockCancelsWaiting()
        {
            var wants = new[] { true, false };
            CoopRules.SleepTick(wants, false, true);
            False(wants[0], "P1 left the dock — not waiting");
        }

        // ------------------------------------------------ UI

        [Test] static void Tooltip_SideByHalfCenter()
        {
            // P1's half: 0..960, hold on the right (cursor x = 700)
            False(CoopRules.TooltipGoesRight(700, 0, 960), "cursor right of the half's middle — tooltip on the left");
            True(CoopRules.TooltipGoesRight(300, 0, 960), "left of it — on the right");
            // P2's half: 960..1920
            False(CoopRules.TooltipGoesRight(1660, 960, 1920), "P2's hold on the right — tooltip on the left");
            Eq(1920f, CoopRules.TooltipSplitWidth(0, 960) * 2, "twice the middle of P1's half");
        }

        [Test] static void Teleport_ArrivalNextToPartnerIsShifted()
        {
            True(CoopRules.TeleportNeedsShift(80f, -100f, 81f, -99f, 12f), "partner already at the island — place the boat next to it");
            False(CoopRules.TeleportNeedsShift(80f, -100f, 6f, 3f, 12f), "partner far away — arrival as in the game");
            False(CoopRules.TeleportNeedsShift(95f, -100f, 81f, -99f, 12f), "14 m from the partner — free");
        }

        [Test] static void Saves_CoopFolderIsSeparate()
        {
            const string root = "C:/Users/u/AppData/LocalLow/Black Salt Games/DREDGE";
            Eq(root + "/saves/", CoopRules.SaveDir(root, false), "single-player — the game's folder");
            Eq(root + "/saves-coop/", CoopRules.SaveDir(root, true), "co-op — its own folder");
            Eq(root + "/backup-saves/", CoopRules.BackupDir(CoopRules.SaveDir(root, false)), "single-player backups — as in the game");
            Eq(root + "/backup-saves-coop/", CoopRules.BackupDir(CoopRules.SaveDir(root, true)), "co-op backups — their own folder");
            Eq("dredge-save2-p2.bin", CoopRules.P2FileName(2), "second boat next to the slot");
        }

        [Test] static void Saves_P2FileVersions()
        {
            Eq(CoopRules.P2File.Ok, CoopRules.P2FileStatus(1, 5), "version 1 (no dock) — readable");
            False(CoopRules.P2FileHasDock(1, 5), "version 1 has no dock");
            Eq(CoopRules.P2File.Ok, CoopRules.P2FileStatus(2, 7), "version 2 — readable");
            True(CoopRules.P2FileHasDock(2, 7), "version 2 has a dock");
            Eq(CoopRules.P2File.Newer, CoopRules.P2FileStatus(3, 9), "file newer than the mod — readable, extra fields skipped");
            True(CoopRules.P2FileHasDock(3, 9), "newer — the dock is in the old place");
            Eq(CoopRules.P2File.Unreadable, CoopRules.P2FileStatus("2", 7), "version not a number — unreadable");
            Eq(CoopRules.P2File.Unreadable, CoopRules.P2FileStatus(0, 7), "version 0 — unreadable");
            Eq(CoopRules.P2File.Unreadable, CoopRules.P2FileStatus(1, 3), "fewer than five fields — unreadable");
            Eq(CoopRules.P2File.Unreadable, CoopRules.P2FileStatus(2, 5), "version 2 without a dock — unreadable");
            Eq("dredge-save1-p2.unreadable-20261208-013000.bin", CoopRules.P2KeptCopyName("dredge-save1-p2.bin", "unreadable", "20261208-013000"), "copy of the unreadable file next to it");
            Eq("dredge-save3-p2.newer-20261208-013000.bin", CoopRules.P2KeptCopyName("dredge-save3-p2.bin", "newer", "20261208-013000"), "copy of a file from a newer version");
        }

        [Test] static void Version_OnlyTestedGameVersions()
        {
            True(CoopRules.GameVersionSupported("1.5.3"), "tested version — co-op on");
            True(CoopRules.GameVersionSupported(" 1.5.3 "), "spaces do not matter");
            False(CoopRules.GameVersionSupported("1.5.4"), "newer game version — co-op off");
            False(CoopRules.GameVersionSupported("1.6.0"), "newer game version — co-op off");
            False(CoopRules.GameVersionSupported(null), "unknown version — co-op off");
        }

        [Test] static void Saves_OnlyWhenBothDocked()
        {
            True(CoopRules.CoopSaveAllowed(true, true, true), "both docked — save");
            False(CoopRules.CoopSaveAllowed(true, true, false), "boat 2 at sea — no");
            False(CoopRules.CoopSaveAllowed(true, false, true), "boat 1 at sea — no");
            True(CoopRules.CoopSaveAllowed(false, true, false), "one boat (solo) — own boat docked");
            Eq(CoopTexts.AtSeaP2, CoopRules.BoatsAtSeaKey(true, false), "quit dialog");
            Eq(CoopTexts.AtSeaBoth, CoopRules.BoatsAtSeaKey(false, false), "quit dialog — both");
            Eq("Лодка 2 в море", CoopTexts.Get(CoopRules.BoatsAtSeaKey(true, false), "ru"), "quit dialog in Russian");
        }

        [Test] static void Texts_EveryLanguageComplete()
        {
            Eq(12, CoopTexts.Languages.Length, "all game languages");
            foreach (var key in CoopTexts.Keys)
            {
                var row = CoopTexts.Row(key);
                Eq(CoopTexts.Languages.Length, row.Length, "as many translations as languages: " + key);
                var holes = System.Text.RegularExpressions.Regex.Matches(row[0], @"\{\d\}").Select(m => m.Value).OrderBy(x => x).ToArray();
                for (int i = 0; i < row.Length; i++)
                {
                    True(!string.IsNullOrWhiteSpace(row[i]), $"has text: {key} / {CoopTexts.Languages[i]}");
                    var mine = System.Text.RegularExpressions.Regex.Matches(row[i], @"\{\d\}").Select(m => m.Value).OrderBy(x => x).ToArray();
                    True(holes.SequenceEqual(mine), $"same {{0}}/{{1}}: {key} / {CoopTexts.Languages[i]}");
                    True(i < 2 || row[i] != row[0] || row[0].Length <= 3, $"translated, not copied from English: {key} / {CoopTexts.Languages[i]}");
                }
            }
        }

        [Test] static void Texts_LanguageFromGameLocale()
        {
            Eq("en", CoopTexts.LanguageOf("en"), "English");
            Eq("ru", CoopTexts.LanguageOf("ru"), "Russian");
            Eq("pt", CoopTexts.LanguageOf("pt-BR"), "Portuguese (Brazil)");
            Eq("ja", CoopTexts.LanguageOf("ja-JP"), "Japanese");
            Eq("ko", CoopTexts.LanguageOf("ko-KR"), "Korean");
            Eq("zh-Hans", CoopTexts.LanguageOf("zh-Hans"), "Chinese Simplified");
            Eq("zh-Hant", CoopTexts.LanguageOf("zh-Hant"), "Chinese Traditional");
            Eq("en", CoopTexts.LanguageOf("tr"), "unknown language — English");
            Eq("en", CoopTexts.LanguageOf(null), "no language — English");
            Eq("Report a bug", CoopTexts.Get(CoopTexts.ReportBug, "tr"), "unknown language — English text");
            Eq("unknown.key", CoopTexts.Get("unknown.key", "de"), "unknown key — the key itself");
        }

        [Test] static void Colour_Boat2DiffersFromBoat1()
        {
            var pal = new List<(float, float, float)> { (0.5f, 0.1f, 0.1f), (0.55f, 0.12f, 0.1f), (0.1f, 0.3f, 0.6f), (0.9f, 0.9f, 0.9f) };
            Eq(3, CoopRules.DistinctColour(pal, 0), "dark red -> the farthest (white)");
            True(CoopRules.DistinctColour(pal, 3) != 3, "not the same colour");
        }

        [Test] static void Fields_SameValueSkipsOnlyEqualValues()
        {
            True(CoopRules.SameValue(1.5f, 1.5f), "equal floats");
            False(CoopRules.SameValue(1, 1L), "different types");
            True(CoopRules.SameValue("a", "a"), "strings by value");
            False(CoopRules.SameValue(new object(), new object()), "objects — only the same one");
            False(CoopRules.SameValue(null, 0), "null and a value");
        }

        [Test] static void Notifications_QueueKeepsOrderAndDropsStale()
        {
            var q = new ExpiringQueue<int>(10f);
            q.Enqueue(1, 0f); q.Enqueue(2, 5f);
            True(q.TryDequeue(6f, out var a) && a == 1, "first out — the first request");
            True(q.TryDequeue(20f, out _) == false, "a request older than 10 s is dropped");
            q.Enqueue(3, 30f);
            True(q.TryDequeue(31f, out var c) && c == 3, "the queue did not shift after a failure");
        }
    }
}
