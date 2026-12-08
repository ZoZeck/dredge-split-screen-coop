using System;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// When a co-op save is written (project owner's decisions, 2026-12-07):
    ///   • only when both boats are at a dock (docks may differ);
    ///   • undocking from the "both docked" state saves (the game writes before
    ///     the boat leaves);
    ///   • in solo play — when your own boat is docked (the other one is parked anyway);
    ///   • quit to menu: "Save and Quit" only if saving is possible,
    ///     otherwise "Quit" plus a warning saying which boat is at sea and when the
    ///     last save was.
    ///
    /// Refusal works like the game's own SaveData.ForbidSave:
    /// SaveManager.Save writes no files but immediately reports OnSaveComplete —
    /// otherwise undocking would wait for the save forever.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopSaveRules
    {
        public const string KeyQuitNotBoth = "dss.quit.notboth";
        public const string KeyQuitNoSave = "dss.quit.nosave";

        /// <summary>Whether a co-op save may be written now.</summary>
        public static bool Allowed()
        {
            if (!CoopSaves.IsCoop) return true;
            if (!CoopBoat.IsActive)
            {
                // One boat (solo play or no second boat yet) — as in the normal game.
                var me = GameManager.Instance != null ? GameManager.Instance.Player : null;
                return CoopRules.CoopSaveAllowed(false, me != null && me.IsDocked, false);
            }
            bool p1 = CoopBoat.Primary != null && CoopBoat.Primary.IsDocked;
            bool p2 = CoopBoat.Secondary != null && CoopBoat.Secondary.IsDocked;
            return CoopRules.CoopSaveAllowed(true, p1, p2);
        }

        public static event Action Saved;

        [HarmonyPrefix, HarmonyPatch(typeof(SaveManager), nameof(SaveManager.Save))]
        private static bool SavePrefix(SaveManager __instance)
        {
            if (Allowed()) return true;
            WinchCore.Log.Info("[SplitScreen] coop save: skipped — not both boats docked");
            var done = AccessTools.Field(typeof(SaveManager), "OnSaveComplete").GetValue(__instance) as Action;
            done?.Invoke();
            return false;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(SaveManager), nameof(SaveManager.Save))]
        private static void SavePostfix(bool __runOriginal)
        {
            if (__runOriginal && CoopSaves.IsCoop) Saved?.Invoke();
        }

        /// <summary>
        /// Quit to main menu: co-op is shut down before the scene unloads (the save
        /// has already been written by then) — otherwise the second boat's components
        /// touch already destroyed objects.
        /// </summary>
        [HarmonyPrefix, HarmonyPatch(typeof(SceneLoader), nameof(SceneLoader.LoadTitleFromGame))]
        private static void LeavingToTitle()
        {
            // The main menu always uses single-player slots, and this must happen before the menu buttons
            // wake up: "Load / New" disappears if the folder has no saves.
            CoopSaves.SetMode(CoopSaves.SaveMode.Single);
            if (!CoopBoat.IsActive) return;
            _leavingFrame = Time.frameCount;
            WinchCore.Log.Info("[SplitScreen] coop save: leaving to title — coop off");
            CoopBoat.Teardown();
        }

        private static int _leavingFrame = -1000;

        /// <summary>Co-op shut down (quit to menu, test reset) — boost errors are suppressed for a few frames.</summary>
        public static void MarkTeardown() => _leavingFrame = Time.frameCount;

        /// <summary>
        /// After co-op shuts down on quitting to menu, boat 1's boost in the last
        /// frames before the scene unloads touches the particles of the destroyed boat 2.
        /// The scene is unloading anyway — the error is not needed in those frames.
        /// </summary>
        [HarmonyFinalizer, HarmonyPatch(typeof(BoostAbility), "Update")]
        private static Exception BoostUpdateFinalizer(BoostAbility __instance, Exception __exception)
        {
            if (__exception == null) return null;
            if (!_boostLogged)
            {
                _boostLogged = true;
                var t = __instance == null ? null : __instance.transform; var path = "";
                for (; t != null; t = t.parent) path = t.name + "/" + path;
                WinchCore.Log.Warn($"[SplitScreen] boost update failed on {path} coop={CoopBoat.IsActive}");
            }
            return Time.frameCount - _leavingFrame < 120 ? null : __exception;
        }
        private static bool _boostLogged;

        // ------------------------------------------------------------ quit to menu

        private static readonly AccessTools.FieldRef<QuitToMenuButton, bool> WillSave =
            AccessTools.FieldRefAccess<QuitToMenuButton, bool>("willSave");

        [HarmonyPostfix, HarmonyPatch(typeof(QuitToMenuButton), "OnEnable")]
        private static void QuitEnabled(QuitToMenuButton __instance)
        {
            if (!CoopSaves.IsCoop) return;
            var sd = GameManager.Instance != null ? GameManager.Instance.SaveData : null;
            bool will = Allowed() && (sd == null || !sd.ForbidSave);
            if (will == WillSave(__instance)) return;
            WillSave(__instance) = will;
            var wrapper = AccessTools.Field(typeof(QuitToMenuButton), "basicButtonWrapper").GetValue(__instance) as BasicButtonWrapper;
            var str = AccessTools.Field(typeof(QuitToMenuButton), will ? "saveAndQuitString" : "quitString").GetValue(__instance)
                as UnityEngine.Localization.LocalizedString;
            if (wrapper != null && wrapper.LocalizedString != null && str != null) wrapper.LocalizedString.StringReference = str;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(QuitToMenuButton), "OnClick")]
        private static bool QuitClicked(QuitToMenuButton __instance)
        {
            if (!CoopSaves.IsCoop || WillSave(__instance)) return true;
            (AccessTools.Field(typeof(QuitToMenuButton), "OnPopupShown").GetValue(__instance) as UnityEngine.Events.UnityEvent)?.Invoke();
            ApplicationEvents.Instance.TriggerSettingsConfirmationToggled(true);
            bool p1 = CoopBoat.IsActive ? CoopBoat.Primary != null && CoopBoat.Primary.IsDocked : GameManager.Instance.Player != null && GameManager.Instance.Player.IsDocked;
            bool p2 = !CoopBoat.IsActive || (CoopBoat.Secondary != null && CoopBoat.Secondary.IsDocked);
            if (CoopSession.Current == CoopSession.Players.SoloP2) { var t = p1; p1 = p2; p2 = t; }
            string atSea = CoopRules.BoatsAtSeaText(p1, p2, CoopMenu.IsRussian());
            var sd = GameManager.Instance.SaveData;
            string last = sd == null ? "—" : TimeHelper.FormattedTimeString(sd.lastSavedTime);
            // The game doesn't format mod strings — the ready text goes under a separate key.
            string text = string.Format(CoopMenu.Text(KeyQuitNotBoth), atSea, last);
            CoopMenu.SetRuntimeString(KeyQuitNotBoth + ".now", text);
            var opts = new DialogOptions
            {
                text = KeyQuitNotBoth + ".now",
                disableGameCanvas = false,
                buttonOptions = new[]
                {
                    new DialogButtonOptions { buttonString = "prompt.cancel", id = 0, hideOnButtonPress = true, isBackOption = true },
                    new DialogButtonOptions { buttonString = KeyQuitNoSave, id = 1, hideOnButtonPress = false },
                },
            };
            GameManager.Instance.CanUnpause = false;
            var cb = (Action<DialogButtonOptions>)Delegate.CreateDelegate(typeof(Action<DialogButtonOptions>), __instance,
                AccessTools.Method(typeof(QuitToMenuButton), "OnConfirmationResult"));
            GameManager.Instance.DialogManager.ShowDialog(opts, cb);
            WinchCore.Log.Info($"[SplitScreen] coop save: quit without save offered ({atSea}, last {last})");
            return false;
        }
    }
}
