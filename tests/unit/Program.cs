using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Fast tests of the co-op rules (CoopRules) — no game, no packages.
    /// Each [Test] method checks one rule decided by the
    /// project owner. Run: tools/run-unit-tests.sh (exit code 1 on failure).
    /// </summary>
    internal static partial class Program
    {
        [AttributeUsage(AttributeTargets.Method)] private sealed class Test : Attribute { }

        private static void Eq<T>(T expected, T actual, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception($"{what}: ожидалось {expected}, получено {actual}");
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
            Console.WriteLine($"ИТОГ: {tests.Count - fail}/{tests.Count} прошло");
            return fail == 0 ? 0 : 1;
        }

        // ------------------------------------------------ threats

        [Test] static void Threats_GhostBoatsAreOneFamily()
        {
            Eq("GhostBoat", CoopRules.ThreatFamily("GhostBoat_Pirate"), "пират");
            Eq("GhostBoat", CoopRules.ThreatFamily("GhostBoat_Player3"), "игрок 3");
            Eq("Waterspout", CoopRules.ThreatFamily("Waterspout_Corrupt"), "смерч");
            Eq("Leviathan", CoopRules.ThreatFamily("LeviathanAttack"), "левиафан");
            Eq("Whale", CoopRules.ThreatFamily("SpermWhale"), "кашалот");
            Eq("Whale", CoopRules.ThreatFamily("WhaleSighting"), "кит");
            Eq("GreatWhite", CoopRules.ThreatFamily("GreatWhite"), "акула — сама по себе");
        }

        [Test] static void Threats_SameFamilyNeverAtBothAtOnce()
        {
            False(CoopRules.RandomEventAllowed(0, "GhostBoat", "GhostBoat", false), "корабль-призрак у P2 — P1 не получает");
            True(CoopRules.RandomEventAllowed(0, "GreatWhite", "GhostBoat", false), "другая угроза — можно");
            True(CoopRules.RandomEventAllowed(1, "Ravens", null, false), "у напарника ничего — можно");
        }

        [Test] static void Threats_EyesOnlyForP1()
        {
            False(CoopRules.RandomEventAllowed(1, "Eyes", null, true), "«Глаза» привязаны к лодке P1");
            True(CoopRules.RandomEventAllowed(0, "Eyes", null, true), "у P1 — можно");
        }

        [Test] static void Threats_NearbyBoatsShareOneEvent()
        {
            False(CoopRules.MayRollEvent(1, true, true, false), "рядом, у P1 событие — P2 не пробует");
            False(CoopRules.MayRollEvent(1, true, false, true), "рядом, оба свободны — пробует P1 за двоих");
            True(CoopRules.MayRollEvent(1, true, false, false), "рядом, P1 у причала — пробует P2");
            True(CoopRules.MayRollEvent(0, true, false, true), "P1 пробует");
            True(CoopRules.MayRollEvent(1, false, true, true), "порознь — у каждого своё");
        }

        [Test] static void Threats_LeviathanAtEdge_NearOneApartTwo()
        {
            False(CoopRules.DirectEventAllowed(true, "Leviathan", "Leviathan"), "рядом — один Левиафан");
            True(CoopRules.DirectEventAllowed(false, "Leviathan", "Leviathan"), "порознь — два Левиафана");
            True(CoopRules.DirectEventAllowed(true, "Leviathan", null), "рядом, у напарника нет — появляется");
        }

        [Test] static void Monsters_HuntNearestWithHysteresis()
        {
            Eq(1, CoopRules.NearestSeat(null, 100, 20, 15), "первый выбор — ближайший");
            Eq(1, CoopRules.NearestSeat(1, 30, 40, 15), "P1 ближе всего на 10 м — цель не меняется");
            Eq(0, CoopRules.NearestSeat(1, 20, 40, 15), "P1 ближе на 20 м — цель меняется");
            Eq(0, CoopRules.NearestSeat(0, 50, 40, 15), "P2 ближе на 10 м — остаётся P1");
        }

        // ------------------------------------------------ rocks

        [Test] static void GhostRocks_NeededByOneVisibleToBoth()
        {
            Eq(CoopRules.RockAction.Show, CoopRules.GhostRock(false, true, 1f, 0f, 0.3f, 500, 18, 10, 25, false), "паника у P2 — камень появляется");
            Eq(CoopRules.RockAction.Keep, CoopRules.GhostRock(true, true, 1f, 0f, 0.3f, 3, 18, 10, 25, true), "P1 спокоен рядом — камень остаётся");
        }

        [Test] static void GhostRocks_NeverPopIntoView()
        {
            Eq(CoopRules.RockAction.Keep, CoopRules.GhostRock(false, true, 0f, 0f, 0.3f, 5, 18, 10, 25, false), "P1 ближе 10 м — не появляется");
            Eq(CoopRules.RockAction.Keep, CoopRules.GhostRock(true, true, 1f, 1f, 0.3f, 50, 50, 10, 25, true), "не нужен, но виден камере — не исчезает");
            Eq(CoopRules.RockAction.Hide, CoopRules.GhostRock(true, true, 1f, 1f, 0.3f, 50, 50, 10, 25, false), "не нужен и не виден — исчезает");
            Eq(CoopRules.RockAction.Keep, CoopRules.GhostRock(false, false, 0f, 0f, 0.3f, 18, 18, 10, 25, false), "днём не появляется");
        }

        [Test] static void LoreRocks_NearBothApartOwn()
        {
            Eq((true, true), CoopRules.LoreGlow(true, false, true), "рядом — у обоих");
            Eq((true, false), CoopRules.LoreGlow(true, false, false), "порознь — у своего");
            Eq((false, false), CoopRules.LoreGlow(false, false, true), "никому не нужно");
        }

        // ------------------------------------------------ weather

        [Test] static void Weather_WorldWeatherStaysWhileSomeoneHasIt()
        {
            True(CoopRules.WorldWeatherMayStay(true, false), "снег у P1, у P2 невозможен — мировой снег остаётся");
            False(CoopRules.WorldWeatherMayStay(false, false), "невозможна ни у кого — меняется");
        }

        // ------------------------------------------------ dock

        private static readonly List<(float x, float z)> GreaterMarrow = new List<(float, float)> { (2f, 1f), (2f, 6f), (5.5f, 3.5f) };

        [Test] static void Dock_TakenSlotGoesToNearestFree()
        {
            var occ = new List<bool> { false, false, true };
            Eq(0, CoopRules.DockSlot(2, GreaterMarrow, occ, 4f, 0f), "место P1 занято — ближайшее свободное");
            Eq(1, CoopRules.DockSlot(1, GreaterMarrow, occ, 4f, 0f), "выбранное свободно — оно и остаётся");
            Eq(-1, CoopRules.DockSlot(2, GreaterMarrow, new List<bool> { true, true, true }, 4f, 0f), "всё занято — причаливания нет");
        }

        [Test] static void Dock_SlotsAreOccupiedOnlyByDockedOrDockingMate()
        {
            True(CoopRules.SlotOccupied(5.5f, 3.5f, true, 5.5f, 3.4f, false, false, 1.5f), "напарник стоит на месте");
            False(CoopRules.SlotOccupied(2f, 1f, true, 5.5f, 3.5f, false, false, 1.5f), "соседнее место в 4,3 м — свободно");
            False(CoopRules.SlotOccupied(5.5f, 3.5f, false, 5.5f, 3.5f, false, false, 1.5f), "напарник проплывает мимо — не занято");
            True(CoopRules.SlotOccupied(2f, 6f, false, 30f, 30f, true, true, 1.5f), "напарник причаливает сюда");
        }

        [Test] static void Dock_StartP2NextToP1()
        {
            Eq((2, 0), CoopRules.StartDockSlots(GreaterMarrow, 5.5f, 3.5f), "P1 на месте 2 — P2 на ближайшее (0)");
            Eq((0, 2), CoopRules.StartDockSlots(GreaterMarrow, 2f, 1.2f), "P1 на месте 0 — P2 на ближайшее (2, в 4,3 м)");
            Eq((0, -1), CoopRules.StartDockSlots(new List<(float, float)> { (0f, 0f) }, 0f, 0f), "одно место — P2 в воде");
        }

        // ------------------------------------------------ sleep

        [Test] static void Sleep_OnlyWhenBothDockedAndBothChose()
        {
            var wants = new bool[2];
            False(CoopRules.SleepRequest(0, wants, true, true), "P1 выбрал — ждёт P2");
            True(wants[0], "P1 в ожидании");
            True(CoopRules.SleepRequest(1, wants, true, true), "P2 выбрал — ночь идёт");
            False(wants[0] || wants[1], "ожидание снято");
        }

        [Test] static void Sleep_PartnerAtSeaMeansWait()
        {
            var wants = new bool[2];
            False(CoopRules.SleepRequest(0, wants, true, false), "напарник в море — сна нет");
            wants[1] = true;
            False(CoopRules.SleepRequest(0, wants, true, false), "даже если напарник «ждёт», но не у причала");
        }

        [Test] static void Sleep_LeavingDockCancelsWaiting()
        {
            var wants = new[] { true, false };
            CoopRules.SleepTick(wants, false, true);
            False(wants[0], "P1 ушёл от причала — не ждёт");
        }

        // ------------------------------------------------ UI

        [Test] static void Tooltip_SideByHalfCenter()
        {
            // P1's half: 0..960, hold on the right (cursor x = 700)
            False(CoopRules.TooltipGoesRight(700, 0, 960), "курсор правее середины половины — подсказка слева");
            True(CoopRules.TooltipGoesRight(300, 0, 960), "левее — справа");
            // P2's half: 960..1920
            False(CoopRules.TooltipGoesRight(1660, 960, 1920), "у P2 трюм справа — подсказка слева");
            Eq(1920f, CoopRules.TooltipSplitWidth(0, 960) * 2, "удвоенная середина половины P1");
        }

        [Test] static void Teleport_ArrivalNextToPartnerIsShifted()
        {
            True(CoopRules.TeleportNeedsShift(80f, -100f, 81f, -99f, 12f), "напарник уже на острове — лодку ставим рядом");
            False(CoopRules.TeleportNeedsShift(80f, -100f, 6f, 3f, 12f), "напарник далеко — прибытие как в игре");
            False(CoopRules.TeleportNeedsShift(95f, -100f, 81f, -99f, 12f), "в 14 м от напарника — свободно");
        }

        [Test] static void Saves_CoopFolderIsSeparate()
        {
            const string root = "C:/Users/u/AppData/LocalLow/Black Salt Games/DREDGE";
            Eq(root + "/saves/", CoopRules.SaveDir(root, false), "одиночные — папка игры");
            Eq(root + "/saves-coop/", CoopRules.SaveDir(root, true), "кооп — своя папка");
            Eq(root + "/backup-saves/", CoopRules.BackupDir(CoopRules.SaveDir(root, false)), "копии одиночных — как в игре");
            Eq(root + "/backup-saves-coop/", CoopRules.BackupDir(CoopRules.SaveDir(root, true)), "копии кооп — своя папка");
            Eq("dredge-save2-p2.bin", CoopRules.P2FileName(2), "вторая лодка рядом со слотом");
        }

        [Test] static void Saves_P2FileVersions()
        {
            Eq(CoopRules.P2File.Ok, CoopRules.P2FileStatus(1, 5), "версия 1 (без причала) — читается");
            False(CoopRules.P2FileHasDock(1, 5), "в версии 1 причала нет");
            Eq(CoopRules.P2File.Ok, CoopRules.P2FileStatus(2, 7), "версия 2 — читается");
            True(CoopRules.P2FileHasDock(2, 7), "в версии 2 есть причал");
            Eq(CoopRules.P2File.Newer, CoopRules.P2FileStatus(3, 9), "файл новее мода — читается, лишние поля пропускаются");
            True(CoopRules.P2FileHasDock(3, 9), "у новее — причал на старом месте");
            Eq(CoopRules.P2File.Unreadable, CoopRules.P2FileStatus("2", 7), "версия не число — нечитаем");
            Eq(CoopRules.P2File.Unreadable, CoopRules.P2FileStatus(0, 7), "версия 0 — нечитаем");
            Eq(CoopRules.P2File.Unreadable, CoopRules.P2FileStatus(1, 3), "меньше пяти полей — нечитаем");
            Eq(CoopRules.P2File.Unreadable, CoopRules.P2FileStatus(2, 5), "версия 2 без причала — нечитаем");
            Eq("dredge-save1-p2.unreadable-20261208-013000.bin", CoopRules.P2KeptCopyName("dredge-save1-p2.bin", "unreadable", "20261208-013000"), "копия нечитаемого файла рядом");
            Eq("dredge-save3-p2.newer-20261208-013000.bin", CoopRules.P2KeptCopyName("dredge-save3-p2.bin", "newer", "20261208-013000"), "копия файла от новой версии");
        }

        [Test] static void Version_OnlyTestedGameVersions()
        {
            True(CoopRules.GameVersionSupported("1.5.3"), "проверенная версия — кооп есть");
            True(CoopRules.GameVersionSupported(" 1.5.3 "), "пробелы не мешают");
            False(CoopRules.GameVersionSupported("1.5.4"), "новая версия игры — кооп выключен");
            False(CoopRules.GameVersionSupported("1.6.0"), "новая версия игры — кооп выключен");
            False(CoopRules.GameVersionSupported(null), "версия неизвестна — кооп выключен");
        }

        [Test] static void Saves_OnlyWhenBothDocked()
        {
            True(CoopRules.CoopSaveAllowed(true, true, true), "оба у причала — пишем");
            False(CoopRules.CoopSaveAllowed(true, true, false), "лодка 2 в море — нет");
            False(CoopRules.CoopSaveAllowed(true, false, true), "лодка 1 в море — нет");
            True(CoopRules.CoopSaveAllowed(false, true, false), "одна лодка (игра одному) — своя у причала");
            Eq(CoopTexts.AtSeaP2, CoopRules.BoatsAtSeaKey(true, false), "окно выхода");
            Eq(CoopTexts.AtSeaBoth, CoopRules.BoatsAtSeaKey(false, false), "окно выхода — обе");
            Eq("Лодка 2 в море", CoopTexts.Get(CoopRules.BoatsAtSeaKey(true, false), "ru"), "окно выхода по-русски");
        }

        [Test] static void Texts_EveryLanguageComplete()
        {
            Eq(12, CoopTexts.Languages.Length, "все языки игры");
            foreach (var key in CoopTexts.Keys)
            {
                var row = CoopTexts.Row(key);
                Eq(CoopTexts.Languages.Length, row.Length, "переводов столько же, сколько языков: " + key);
                var holes = System.Text.RegularExpressions.Regex.Matches(row[0], @"\{\d\}").Select(m => m.Value).OrderBy(x => x).ToArray();
                for (int i = 0; i < row.Length; i++)
                {
                    True(!string.IsNullOrWhiteSpace(row[i]), $"есть текст: {key} / {CoopTexts.Languages[i]}");
                    var mine = System.Text.RegularExpressions.Regex.Matches(row[i], @"\{\d\}").Select(m => m.Value).OrderBy(x => x).ToArray();
                    True(holes.SequenceEqual(mine), $"те же {{0}}/{{1}}: {key} / {CoopTexts.Languages[i]}");
                    True(i < 2 || row[i] != row[0] || row[0].Length <= 3, $"переведено, а не скопировано с английского: {key} / {CoopTexts.Languages[i]}");
                }
            }
        }

        [Test] static void Texts_LanguageFromGameLocale()
        {
            Eq("en", CoopTexts.LanguageOf("en"), "английский");
            Eq("ru", CoopTexts.LanguageOf("ru"), "русский");
            Eq("pt", CoopTexts.LanguageOf("pt-BR"), "португальский (Бразилия)");
            Eq("ja", CoopTexts.LanguageOf("ja-JP"), "японский");
            Eq("ko", CoopTexts.LanguageOf("ko-KR"), "корейский");
            Eq("zh-Hans", CoopTexts.LanguageOf("zh-Hans"), "китайский упрощённый");
            Eq("zh-Hant", CoopTexts.LanguageOf("zh-Hant"), "китайский традиционный");
            Eq("en", CoopTexts.LanguageOf("tr"), "неизвестный язык — английский");
            Eq("en", CoopTexts.LanguageOf(null), "нет языка — английский");
            Eq("Report a bug", CoopTexts.Get(CoopTexts.ReportBug, "tr"), "неизвестный язык — английский текст");
            Eq("unknown.key", CoopTexts.Get("unknown.key", "de"), "неизвестный ключ — сам ключ");
        }

        [Test] static void Colour_Boat2DiffersFromBoat1()
        {
            var pal = new List<(float, float, float)> { (0.5f, 0.1f, 0.1f), (0.55f, 0.12f, 0.1f), (0.1f, 0.3f, 0.6f), (0.9f, 0.9f, 0.9f) };
            Eq(3, CoopRules.DistinctColour(pal, 0), "тёмно-красный -> самый далёкий (белый)");
            True(CoopRules.DistinctColour(pal, 3) != 3, "не тот же цвет");
        }

        [Test] static void Fields_SameValueSkipsOnlyEqualValues()
        {
            True(CoopRules.SameValue(1.5f, 1.5f), "одинаковые float");
            False(CoopRules.SameValue(1, 1L), "разные типы");
            True(CoopRules.SameValue("a", "a"), "строки по значению");
            False(CoopRules.SameValue(new object(), new object()), "объекты — только тот же");
            False(CoopRules.SameValue(null, 0), "null и значение");
        }

        [Test] static void Notifications_QueueKeepsOrderAndDropsStale()
        {
            var q = new ExpiringQueue<int>(10f);
            q.Enqueue(1, 0f); q.Enqueue(2, 5f);
            True(q.TryDequeue(6f, out var a) && a == 1, "первым — первый запрос");
            True(q.TryDequeue(20f, out _) == false, "запрос старше 10 с выброшен");
            q.Enqueue(3, 30f);
            True(q.TryDequeue(31f, out var c) && c == 3, "после сбоя очередь не съехала");
        }
    }
}
