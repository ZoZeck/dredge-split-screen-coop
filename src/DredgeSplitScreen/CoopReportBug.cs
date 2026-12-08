using System;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Кнопка «Сообщить об ошибке» в нижнем ряду меню паузы и настроек (решение владельца
    /// 2026-12-08: самый простой вариант — открыть форму обращения на GitHub). Форма — на
    /// языке игры: русская для ru, иначе английская. Нужна учётная запись GitHub.
    /// Кнопка — копия «Восстановить настройки по умолчанию» без её обработчика.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopReportBug
    {
        public const string Key = "coop.report-bug";
        private const string Repo = "https://github.com/ZoZeck/dredge-split-screen-coop/issues/new?template=";

        public static string Url => Repo + (CoopMenu.IsRussian() ? "bug_report_ru.yml" : "bug_report.yml");
        public static GameObject Button { get; private set; }

        [HarmonyPostfix, HarmonyPatch(typeof(SettingsDialog), "Awake")]
        private static void Add(SettingsDialog __instance)
        {
            try
            {
                var reset = __instance.GetComponentsInChildren<ResetAllSettingsButton>(true).FirstOrDefault()?.gameObject;
                if (reset == null) { WinchCore.Log.Warn("[SplitScreen] report bug: no Reset button to copy"); return; }
                bool was = reset.activeSelf;
                reset.SetActive(false);
                var copy = Object.Instantiate(reset, reset.transform.parent);
                reset.SetActive(was);
                copy.name = "ReportBugButton";
                foreach (var c in copy.GetComponents<ResetAllSettingsButton>()) Object.DestroyImmediate(c);
                var tmp = copy.GetComponentInChildren<TMPro.TMP_Text>(true);
                var loc = tmp != null ? tmp.GetComponent<UnityEngine.Localization.Components.LocalizeStringEvent>() : null;
                if (loc != null) Object.DestroyImmediate(loc);
                if (tmp != null) tmp.text = CoopMenu.Text(Key);
                copy.transform.SetSiblingIndex(reset.transform.GetSiblingIndex());   // левее «Восстановить настройки»
                copy.SetActive(was);

                var button = copy.GetComponentInChildren<Button>(true);
                if (button != null)
                {
                    button.onClick = new Button.ButtonClickedEvent();
                    button.onClick.AddListener(Open);
                    // крестовина: в ряд кнопок слева от «Восстановить настройки»
                    var resetSel = reset.GetComponentInChildren<Selectable>(true);
                    if (resetSel != null && resetSel.navigation.mode == Navigation.Mode.Explicit)
                    {
                        var nav = resetSel.navigation;
                        var mine = nav; mine.selectOnRight = resetSel; mine.selectOnLeft = null;
                        button.navigation = mine;
                        nav.selectOnLeft = button;
                        resetSel.navigation = nav;
                    }
                }
                copy.GetComponent<BasicButtonWrapper>()?.SetCanBeClicked(true);
                Button = copy;
                WinchCore.Log.Info("[SplitScreen] report bug: button added to the settings / pause menu");
            }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] report bug: button failed: {e}"); }
        }

        /// <summary>Надпись — на нынешнем языке игры (меню создаётся раньше, а язык можно сменить).</summary>
        [HarmonyPostfix, HarmonyPatch(typeof(SettingsDialog), "OnToggleSettings")]
        private static void RefreshText()
        {
            var tmp = Button != null ? Button.GetComponentInChildren<TMPro.TMP_Text>(true) : null;
            if (tmp != null) tmp.text = CoopMenu.Text(Key);
        }

        private static void Open()
        {
            WinchCore.Log.Info("[SplitScreen] report bug: opening " + Url);
#if COOPTEST
            if (CoopTest.Active) return;   // в тестах браузер не открывать
#endif
            Application.OpenURL(Url);
        }
    }
}
