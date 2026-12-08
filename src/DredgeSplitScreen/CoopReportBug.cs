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
    /// "Report a bug" button in the bottom row of the pause and settings menu (the
    /// simplest option: it opens the GitHub issue form). The form is in the
    /// game's language: Russian for ru, English otherwise. Requires a GitHub account.
    /// The button is a copy of "Restore default settings" without its handler.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopReportBug
    {
        public const string Key = CoopTexts.ReportBug;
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
                CoopMenu.Bind(tmp, Key);
                copy.transform.SetSiblingIndex(reset.transform.GetSiblingIndex());   // left of "Restore settings"
                copy.SetActive(was);
                // The row was laid out for three 300-wide buttons (padding 100, spacing 50 in a
                // 1400 row); a fourth one pushed "Save and quit" past the panel edge.
                var row = copy.transform.parent.GetComponent<HorizontalLayoutGroup>();
                if (row != null)
                {
                    row.padding.left = row.padding.right = Mathf.Min(row.padding.left, 40);
                    row.spacing = Mathf.Min(row.spacing, 30f);
                }

                var button = copy.GetComponentInChildren<Button>(true);
                if (button != null)
                {
                    button.onClick = new Button.ButtonClickedEvent();
                    button.onClick.AddListener(Open);
                    // d-pad: into the button row, left of "Restore settings"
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

        /// <summary>Label in the game's current language (the menu is created earlier, and the language can change).</summary>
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
            if (CoopTest.Active) return;
#endif
            Application.OpenURL(Url);
        }
    }
}
