using System;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Когда пишется кооп-сохранение (решения владельца 2026-12-07):
    ///   • только когда обе лодки у причала (причалы могут быть разные);
    ///   • отчаливание из положения «оба у причала» сохраняет (игра пишет до
    ///     того, как лодка отойдёт);
    ///   • при игре одному — когда своя лодка у причала (вторая и так стоит);
    ///   • выход в меню: «Сохранить и выйти» — только если сохранение возможно,
    ///     иначе «Выйти» и предупреждение, какая лодка в море и когда было
    ///     последнее сохранение.
    ///
    /// Отказ сделан так же, как у самой игры при SaveData.ForbidSave:
    /// SaveManager.Save не пишет файлы, но сразу сообщает OnSaveComplete —
    /// иначе отчаливание ждало бы конца сохранения вечно.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopSaveRules
    {
        public const string KeyQuitNotBoth = "dss.quit.notboth";
        public const string KeyQuitNoSave = "dss.quit.nosave";

        /// <summary>Можно ли сейчас писать кооп-сохранение.</summary>
        public static bool Allowed()
        {
            if (!CoopSaves.IsCoop) return true;
            if (!CoopBoat.IsActive)
            {
                // Одна лодка (игра одному или второй ещё нет) — как в обычной игре.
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
        /// Выход в главное меню: кооп выключается до выгрузки сцены (сохранение
        /// к этому моменту уже записано) — иначе компоненты второй лодки
        /// обращаются к уже удалённым объектам.
        /// </summary>
        [HarmonyPrefix, HarmonyPatch(typeof(SceneLoader), nameof(SceneLoader.LoadTitleFromGame))]
        private static void LeavingToTitle()
        {
            // Главное меню — всегда с одиночными слотами, и до того, как кнопки меню
            // проснутся: «Загрузить / Новая» исчезает, если в папке нет сохранений.
            CoopSaves.SetMode(CoopSaves.SaveMode.Single);
            if (!CoopBoat.IsActive) return;
            _leavingFrame = Time.frameCount;
            WinchCore.Log.Info("[SplitScreen] coop save: leaving to title — coop off");
            CoopBoat.Teardown();
        }

        private static int _leavingFrame = -1000;

        /// <summary>Кооп выключен (выход в меню, сброс теста) — несколько кадров ошибки «ускорения» не выводятся.</summary>
        public static void MarkTeardown() => _leavingFrame = Time.frameCount;

        /// <summary>
        /// После выключения коопа при выходе в меню «ускорение» лодки 1 в последних
        /// кадрах перед выгрузкой сцены обращается к частицам удалённой лодки 2.
        /// Сцена всё равно выгружается — ошибка в эти кадры не нужна.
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

        // ------------------------------------------------------------ выход в меню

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
            // Строки мода игра не форматирует — готовый текст под отдельным ключом.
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
