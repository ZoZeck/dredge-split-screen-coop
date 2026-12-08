using System;
using System.IO;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Where saves are stored (project owner's decisions, 2026-12-07).
    ///
    ///   single player — saves/       (as in the game; the mod does not touch these files)
    ///   co-op         — saves-coop/  (own slots, own backups
    ///                                  backup-saves-coop/, second boat data
    ///                                  dredge-save{N}-p2.bin next to the slot)
    ///
    /// The game builds paths from static WindowsSaveStrategy fields: dataPath
    /// (slot folder) and metaDataPath (folder of the dredge-settings.bin settings file).
    /// Backups use the same dataPath with "saves" replaced by
    /// "backup-saves". Switching mode means swapping dataPath and re-reading
    /// the slots into memory (the slot window reads them from there).
    ///
    /// A test copy of the game (launch option -dssaves &lt;folder&gt;) writes everything —
    /// both slots and settings — to its own folder: autotests do not touch the player's
    /// saves. Otherwise both copies of the game share one LocalLow folder.
    ///
    /// Settings are shared by both modes, but the "last slot" (lastSaveSlot,
    /// which "Continue" in the main menu uses) is single-player only: co-op
    /// does not overwrite it.
    /// </summary>
    internal static class CoopSaves
    {
        public enum SaveMode { Single, Coop }

        public static SaveMode Mode { get; private set; } = SaveMode.Single;
        public static bool IsCoop => Mode == SaveMode.Coop;

        /// <summary>Test saves folder (-dssaves) or null.</summary>
        public static string TestRoot { get; private set; }

        private static readonly AccessTools.FieldRef<string> DataPath =
            AccessTools.StaticFieldRefAccess<string>(AccessTools.Field(typeof(WindowsSaveStrategy), "dataPath"));
        private static readonly AccessTools.FieldRef<string> MetaDataPath =
            AccessTools.StaticFieldRefAccess<string>(AccessTools.Field(typeof(WindowsSaveStrategy), "metaDataPath"));

        public static string Root => TestRoot ?? Application.persistentDataPath;
        public static string SingleDir => CoopRules.SaveDir(Root, false);
        public static string CoopDir => CoopRules.SaveDir(Root, true);

        /// <summary>Second boat data file for a co-op slot.</summary>
        public static string P2Path(int slot) => Path.Combine(CoopDir, CoopRules.P2FileName(slot));

        /// <summary>
        /// "Boat 2 is new" marker ("From single player" → "New boat"): while there is no boat 2 file,
        /// on first load boat 2 is created as at the start of the game, not as a copy of boat 1.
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
            // Initial state of the test folder — for rolling back between scenarios.
            try { CopyDir(TestRoot, TestRoot + ".pristine", fresh: true); }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] saves: pristine copy failed: {e.Message}"); }
            ApplyPaths();
            // If the save manager is already up (the mod loads after it) —
            // re-read settings and slots from the test folder.
            var sm = GameManager.Instance != null ? GameManager.Instance.SaveManager : null;
            if (sm != null && sm.SaveStrategy != null) ReloadAll(sm, settingsToo: true);
        }

        /// <summary>Switch the slot folder. The slot window then sees the mode's slots.</summary>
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

        /// <summary>Test: restore the test folder to its state at game start.</summary>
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

        /// <summary>The game's active slot number (or -1).</summary>
        public static int ActiveSlot()
        {
            var sm = GameManager.Instance != null ? GameManager.Instance.SaveManager : null;
            if (sm == null) return -1;
            return (int)(AccessTools.Field(typeof(SaveManager), "activeSaveSlot")?.GetValue(sm) ?? -1);
        }

        // ------------------------------------------------------------ patches

        /// <summary>The game recreates the paths in Init — restore ours after it.</summary>
        [HarmonyPatch(typeof(WindowsSaveStrategy), nameof(WindowsSaveStrategy.Init))]
        private static class StrategyInitPatch
        {
            private static void Postfix()
            {
                if (TestRoot != null || IsCoop) ApplyPaths();
            }
        }

        /// <summary>"Last slot" in the settings file is always the single-player one.</summary>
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

        /// <summary>A co-op slot was deleted — delete its second boat data too.</summary>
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
