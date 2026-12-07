using System;
using System.IO;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Где лежат сохранения (решения владельца 2026-12-07).
    ///
    ///   одиночная игра — saves/       (как в игре; мод эти файлы не трогает)
    ///   кооп           — saves-coop/  (свои слоты, свои резервные копии
    ///                                  backup-saves-coop/, данные второй лодки
    ///                                  dredge-save{N}-p2.bin рядом со слотом)
    ///
    /// Игра строит пути из статических полей WindowsSaveStrategy: dataPath
    /// (папка слотов) и metaDataPath (папка файла настроек dredge-settings.bin).
    /// Резервные копии — тот же dataPath, где «saves» заменено на
    /// «backup-saves». Переключение режима — подмена dataPath и перечитывание
    /// слотов в память (окно слотов читает их оттуда).
    ///
    /// Тестовая копия игры (параметр запуска -dssaves &lt;папка&gt;) пишет всё —
    /// и слоты, и настройки — в свою папку: автотесты не трогают сохранения
    /// игрока. Обе копии игры иначе делят одну папку LocalLow.
    ///
    /// Настройки общие для обоих режимов, но «последний слот» (lastSaveSlot,
    /// по нему работает «Продолжить» в главном меню) — только одиночный: кооп
    /// его не сбивает.
    /// </summary>
    internal static class CoopSaves
    {
        public enum SaveMode { Single, Coop }

        public static SaveMode Mode { get; private set; } = SaveMode.Single;
        public static bool IsCoop => Mode == SaveMode.Coop;

        /// <summary>Папка тестовых сохранений (-dssaves) или null.</summary>
        public static string TestRoot { get; private set; }

        private static readonly AccessTools.FieldRef<string> DataPath =
            AccessTools.StaticFieldRefAccess<string>(AccessTools.Field(typeof(WindowsSaveStrategy), "dataPath"));
        private static readonly AccessTools.FieldRef<string> MetaDataPath =
            AccessTools.StaticFieldRefAccess<string>(AccessTools.Field(typeof(WindowsSaveStrategy), "metaDataPath"));

        public static string Root => TestRoot ?? Application.persistentDataPath;
        public static string SingleDir => CoopRules.SaveDir(Root, false);
        public static string CoopDir => CoopRules.SaveDir(Root, true);

        /// <summary>Файл данных второй лодки для кооп-слота.</summary>
        public static string P2Path(int slot) => Path.Combine(CoopDir, CoopRules.P2FileName(slot));

        /// <summary>
        /// Метка «лодка 2 — новая» («Из одиночной» → «Новая лодка»): пока файла лодки 2
        /// нет, при первой загрузке лодка 2 создаётся как в начале игры, а не копией лодки 1.
        /// </summary>
        public static string P2NewBoatMark(int slot) => Path.ChangeExtension(P2Path(slot), ".newboat");

        private static int _singleLastSlot = -1;

        public static void Init()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == "-dssaves") TestRoot = Path.GetFullPath(args[i + 1]).Replace('\\', '/').TrimEnd('/');
            if (TestRoot == null) return;
            WinchCore.Log.Info($"[SplitScreen] saves: test folder {TestRoot}");
            // Исходное состояние тестовой папки — для отката между сценариями.
            try { CopyDir(TestRoot, TestRoot + ".pristine", fresh: true); }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] saves: pristine copy failed: {e.Message}"); }
            ApplyPaths();
            // Если менеджер сохранений уже поднят (мод грузится после него) —
            // перечитать настройки и слоты из тестовой папки.
            var sm = GameManager.Instance != null ? GameManager.Instance.SaveManager : null;
            if (sm != null && sm.SaveStrategy != null) ReloadAll(sm, settingsToo: true);
        }

        /// <summary>Переключить папку слотов. Окно слотов после этого видит слоты режима.</summary>
        public static void SetMode(SaveMode mode)
        {
            if (mode == Mode) return;
            var settings = Settings();
            if (mode == SaveMode.Coop && settings != null) _singleLastSlot = settings.lastSaveSlot;
            Mode = mode;
            ApplyPaths();
            if (mode == SaveMode.Single && settings != null && _singleLastSlot >= 0) settings.lastSaveSlot = _singleLastSlot;
            var sm = GameManager.Instance != null ? GameManager.Instance.SaveManager : null;
            if (sm != null && sm.SaveStrategy != null) ReloadAll(sm, settingsToo: false);
            WinchCore.Log.Info($"[SplitScreen] saves: mode {mode}, folder {DataPath()}");
        }

        /// <summary>Тест: вернуть тестовую папку к состоянию на старте игры.</summary>
        public static void RestoreTestFolder()
        {
            if (TestRoot == null || !Directory.Exists(TestRoot + ".pristine")) return;
            try
            {
                CopyDir(TestRoot + ".pristine", TestRoot, fresh: true);
                WinchCore.Log.Info("[SplitScreen] saves: test folder restored");
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] saves: test folder restore failed: {e.Message}"); }
        }

        private static void CopyDir(string from, string to, bool fresh)
        {
            if (fresh && Directory.Exists(to)) Directory.Delete(to, true);
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
            foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)), false);
        }

        private static void ApplyPaths()
        {
            string dir = IsCoop ? CoopDir : SingleDir;
            DataPath() = dir;
            if (TestRoot != null) MetaDataPath() = TestRoot + "/";
            try
            {
                Directory.CreateDirectory(dir);
                Directory.CreateDirectory(CoopRules.BackupDir(dir));
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] saves: cannot create {dir}: {e.Message}"); }
        }

        private static void ReloadAll(SaveManager sm, bool settingsToo)
        {
            try
            {
                if (settingsToo)
                {
                    var strat = sm.SaveStrategy;
                    string meta = strat.GetMetaFilePath();
                    if (strat.HasFile(meta))
                        AccessTools.Field(typeof(SaveManager), "activeSettingsData").SetValue(sm, strat.GetData<SettingsSaveData>(meta));
                }
                int n = (int)AccessTools.Field(typeof(SaveManager), "numSlots").GetValue(sm);
                for (int i = 0; i < n; i++) sm.RemoveInMemorySaveDataForSlot(i);
                sm.LoadAllIntoMemory();
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] saves: reload failed: {e.Message}"); }
        }

        private static SettingsSaveData Settings() =>
            GameManager.Instance != null && GameManager.Instance.SaveManager != null ? GameManager.Instance.SaveManager.ActiveSettingsData : null;

        /// <summary>Номер активного слота игры (или -1).</summary>
        public static int ActiveSlot()
        {
            var sm = GameManager.Instance != null ? GameManager.Instance.SaveManager : null;
            if (sm == null) return -1;
            return (int)(AccessTools.Field(typeof(SaveManager), "activeSaveSlot")?.GetValue(sm) ?? -1);
        }

        // ------------------------------------------------------------ патчи

        /// <summary>Игра пересоздаёт пути в Init — вернуть свои после него.</summary>
        [HarmonyPatch(typeof(WindowsSaveStrategy), nameof(WindowsSaveStrategy.Init))]
        private static class StrategyInitPatch
        {
            private static void Postfix()
            {
                if (TestRoot != null || IsCoop) ApplyPaths();
            }
        }

        /// <summary>«Последний слот» в файле настроек — всегда одиночный.</summary>
        [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.SaveSettings))]
        private static class SaveSettingsPatch
        {
            private static void Prefix(out int __state)
            {
                __state = -1;
                var s = Settings();
                if (!IsCoop || s == null || _singleLastSlot < 0) return;
                __state = s.lastSaveSlot;
                s.lastSaveSlot = _singleLastSlot;
            }

            private static void Finalizer(int __state)
            {
                var s = Settings();
                if (__state >= 0 && s != null) s.lastSaveSlot = __state;
            }
        }

        /// <summary>Удалили кооп-слот — удалить и данные его второй лодки.</summary>
        [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.DeleteSaveFile))]
        private static class DeletePatch
        {
            private static void Postfix(int __0)
            {
                if (!IsCoop) return;
                try
                {
                    string p = P2Path(__0);
                    if (File.Exists(p)) File.Delete(p);
                    string m = P2NewBoatMark(__0);
                    if (File.Exists(m)) File.Delete(m);
                    WinchCore.Log.Info($"[SplitScreen] saves: coop slot {__0} deleted with its P2 data");
                }
                catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] saves: P2 data delete failed: {e.Message}"); }
            }
        }
    }
}
