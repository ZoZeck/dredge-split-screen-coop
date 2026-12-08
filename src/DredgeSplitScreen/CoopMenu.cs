using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Localization.Settings;
using UnityEngine.UI;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Main menu:
    ///   • a "Co-op (2 players)" button below "Load / New" — a copy of the game's
    ///     button; opens the same slot window, but over the saves-coop folder;
    ///   • "Continue" and "Load / New" are always single-player;
    ///   • "Load" on an occupied co-op slot first asks "Who is playing today?":
    ///     Together / Solo: boat 1 / Solo: boat 2.
    /// Co-op turns on by itself after a co-op save loads (CoopSession).
    /// </summary>
    [HarmonyPatch]
    internal static class CoopMenu
    {
        public const string KeyMenu = CoopTexts.MenuCoop;
        public const string KeyWho = CoopTexts.WhoText;
        public const string KeyBoth = CoopTexts.WhoBoth;
        public const string KeySolo1 = CoopTexts.WhoSolo1;
        public const string KeySolo2 = CoopTexts.WhoSolo2;

        /// <summary>Russian game language: chooses the Russian bug report form (only RU and EN forms exist).</summary>
        public static bool IsRussian() => Language() == "ru";

        /// <summary>The game's current language as a <see cref="CoopTexts"/> column ("en", "de", "zh-Hans"…).</summary>
        public static string Language() =>
            CoopTexts.LanguageOf(LocalizationSettings.SelectedLocale != null ? LocalizationSettings.SelectedLocale.Identifier.Code : "en");

        /// <summary>A mod string in the game's current language.</summary>
        public static string Text(string key) => CoopTexts.Get(key, Language());

        /// <summary>A mod string with values filled in ({0}, {1}…).</summary>
        public static string Text(string key, params object[] args) => string.Format(Text(key), args);

        /// <summary>Raised after the player switches the game language; mod texts set by hand refresh on it.</summary>
        public static event Action LanguageChanged;
        private static bool _localeHooked;

        /// <summary>Mod strings go into Winch's translation table (for game dialogs that take keys), each in its own language.</summary>
        public static void RegisterStrings()
        {
            try
            {
                foreach (var code in LocaleCodes())
                {
                    string lang = CoopTexts.LanguageOf(code);
                    foreach (var key in CoopTexts.Keys)
                        Winch.Util.LocalizationUtil.AddLocalizedString(code, key, CoopTexts.Get(key, lang));
                }
                if (!_localeHooked)
                {
                    _localeHooked = true;
                    LocalizationSettings.SelectedLocaleChanged += _ =>
                    {
                        WinchCore.Log.Info($"[SplitScreen] language: {LocalizationSettings.SelectedLocale?.Identifier.Code} -> mod texts {Language()}");
                        try { LanguageChanged?.Invoke(); }
                        catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] language: refresh failed: {e.Message}"); }
                    };
                }
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] menu: strings not registered: {e.Message}"); }
        }

        /// <summary>A string built on the fly (with values filled in) — into all languages.</summary>
        public static void SetRuntimeString(string key, string text)
        {
            foreach (var code in LocaleCodes()) Winch.Util.LocalizationUtil.AddLocalizedString(code, key, text);
        }

        private static readonly List<(TMPro.TMP_Text text, string key)> Bound = new List<(TMPro.TMP_Text, string)>();

        /// <summary>Sets a mod label now and again whenever the game language changes.</summary>
        public static void Bind(TMPro.TMP_Text tmp, string key)
        {
            if (tmp == null) return;
            // One line that shrinks to fit: translations differ a lot in length, and the copied
            // game buttons are narrow (German, Italian, Japanese… wrapped and got cut off).
            if (!tmp.enableAutoSizing)
            {
                tmp.fontSizeMax = tmp.fontSize;
                tmp.fontSizeMin = Mathf.Max(8f, tmp.fontSize * 0.55f);
                tmp.enableAutoSizing = true;
            }
            tmp.enableWordWrapping = false;
            tmp.text = Text(key);
            Bound.RemoveAll(b => b.text == null || b.text == tmp);
            Bound.Add((tmp, key));
            if (Bound.Count == 1) LanguageChanged += RefreshBound;
        }

        private static void RefreshBound()
        {
            Bound.RemoveAll(b => b.text == null);
            foreach (var b in Bound) b.text.text = Text(b.key);
        }

        private static List<string> LocaleCodes()
        {
            var locales = LocalizationSettings.AvailableLocales?.Locales;
            return locales != null && locales.Count > 0 ? locales.Select(l => l.Identifier.Code).ToList() : new List<string> { "en", "ru" };
        }

        // ------------------------------------------------------------ button

        private static PopupWindow _slotWindow;
        private static bool _launching;
        public static GameObject CoopButton { get; private set; }
        public static bool SlotWindowShowing => _slotWindow != null && _slotWindow.IsShowing;
        internal static void HideSlotWindow() { if (SlotWindowShowing) _slotWindow.HideProxy(); }
        internal static string SlotWindowId => _slotWindow == null ? "none" : _slotWindow.GetInstanceID() + (_slotWindow.IsShowing ? " showing" : " hidden");

        [HarmonyPostfix, HarmonyPatch(typeof(TitleController), "Awake")]
        private static void TitleAwake(TitleController __instance)
        {
            // The main menu always starts with the single-player slots.
            _launching = false;
            CoopSession.Reset();
            CoopSaves.SetMode(CoopSaves.SaveMode.Single);
            RegisterStrings();
            try
            {
                _slotWindow = AccessTools.Field(typeof(TitleController), "saveSlotWindow").GetValue(__instance) as PopupWindow;
                // Template is "Settings": that button is always there (the game removes "Load / New"
                // if there are no single-player saves). Its own handler is removed.
                var settings = __instance.transform.root.GetComponentsInChildren<SettingsButton>(true).FirstOrDefault()?.gameObject;
                var load = __instance.transform.root.GetComponentsInChildren<LoadGameButton>(true).FirstOrDefault()?.gameObject;
                if (settings == null) { WinchCore.Log.Warn("[SplitScreen] menu: no Settings button to copy"); return; }
                bool was = settings.activeSelf;
                settings.SetActive(false);
                var copy = Object.Instantiate(settings, settings.transform.parent);
                settings.SetActive(was);
                copy.name = "Coop";
                foreach (var c in copy.GetComponents<SettingsButton>()) Object.DestroyImmediate(c);
                foreach (var c in copy.GetComponents<SKUSpecificDisabler>()) Object.DestroyImmediate(c);
                var tmp = copy.GetComponentInChildren<TMPro.TMP_Text>(true);
                var loc = tmp != null ? tmp.GetComponent<UnityEngine.Localization.Components.LocalizeStringEvent>() : null;
                if (loc != null) Object.DestroyImmediate(loc);
                Bind(tmp, KeyMenu);
                // Below "Load / New", or before "Settings" if it's missing.
                int at = load != null && load.transform.parent == settings.transform.parent ? load.transform.GetSiblingIndex() + 1 : settings.transform.GetSiblingIndex();
                copy.transform.SetSiblingIndex(at);
                copy.SetActive(true);
                // Straight onto the Unity button: the game's handler (BasicButtonWrapper) lets a press through
                // only after its appear animation, and for the copy after returning to the menu
                // that animation might not finish — the button couldn't be pressed.
                var button = copy.GetComponentInChildren<UnityEngine.UI.Button>(true);
                if (button != null) button.onClick.AddListener(OnCoopClicked);
                var wrapper = copy.GetComponent<BasicButtonWrapper>();
                if (wrapper != null) wrapper.SetCanBeClicked(true);
                CoopButton = copy;
                WinchCore.Log.Info("[SplitScreen] menu: coop button added");
                CoopTrace.LogEnvironment();
            }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] menu: coop button failed: {e}"); }
        }

        public static void OnCoopClicked()
        {
            if (!CoopVersionGate.Supported) { CoopVersionGate.ShowBlocked(); return; }
            if (_slotWindow == null || _slotWindow.IsShowing)
            {
                WinchCore.Log.Info($"[SplitScreen] menu: coop click ignored (window {(_slotWindow == null ? "missing" : "already showing")})");
                return;
            }
            CoopSaves.SetMode(CoopSaves.SaveMode.Coop);
            _slotWindow.Show();
            WinchCore.Log.Info("[SplitScreen] menu: coop slots shown");
        }

        // "Load / New" and "Continue" are single-player.
        [HarmonyPrefix, HarmonyPatch(typeof(LoadGameButton), "OnClick")]
        private static void LoadClicked() => CoopSaves.SetMode(CoopSaves.SaveMode.Single);

        [HarmonyPrefix, HarmonyPatch(typeof(ContinueOrNewButton), "OnClick")]
        private static void ContinueClicked() => CoopSaves.SetMode(CoopSaves.SaveMode.Single);

        // A game dialog switches input to the SYSTEM layer and never switches it back, while the slot
        // window listens for "Back" on POPUP_WINDOW: after a dialog over the co-op slots (who plays,
        // "From single", delete) the window could no longer be closed.
        [HarmonyPostfix, HarmonyPatch(typeof(PopupDialog), "Hide")]
        private static void DialogHidden(PopupDialog __instance)
        {
            if (!SlotWindowShowing || _launching) return;   // a slot is loading: the game sets its own input
            if (Object.FindObjectsOfType<PopupDialog>().Any(d => d != __instance)) return;   // the next dialog is already open
            var input = GameManager.Instance != null ? GameManager.Instance.Input : null;
            if (input == null || input.GetActiveActionLayer() == ActionLayer.POPUP_WINDOW) return;
            input.SetActiveActionLayer(ActionLayer.POPUP_WINDOW);
            WinchCore.Log.Info("[SplitScreen] menu: dialog closed, input back to the slot window");
        }

        // The slot window was closed without loading anything — back to single-player.
        [HarmonyPostfix, HarmonyPatch(typeof(TitleController), "OnSaveSlotWindowHideComplete")]
        private static void SlotWindowHidden()
        {
            if (!_launching) CoopSaves.SetMode(CoopSaves.SaveMode.Single);
            if (CoopButton != null && CoopSaves.IsCoop == false) { }
        }

        // ------------------------------------------------------------ "who plays"

        // Winch intercepts OnClicked itself (its prefix loads the game), so the
        // question is asked earlier — in the slot button's handler: the game's OnClicked
        // handler is replaced with ours, which calls OnClicked after the answer.
        private static readonly HashSet<SaveSlotUI> Rewired = new HashSet<SaveSlotUI>();

        [HarmonyPostfix, HarmonyPatch(typeof(SaveSlotUI), "SetupUI")]
        private static void RewireSlot(SaveSlotUI __instance)
        {
            if (Rewired.Contains(__instance)) return;
            var w = AccessTools.Field(typeof(SaveSlotUI), "selectSlotButton").GetValue(__instance) as BasicButtonWrapper;
            if (w == null) return;
            var original = (Action)Delegate.CreateDelegate(typeof(Action), __instance, AccessTools.Method(typeof(SaveSlotUI), "OnClicked"));
            w.OnClick -= original;
            w.OnClick += () => SlotClicked(__instance, original);
            Rewired.Add(__instance);
        }

        private static void SlotClicked(SaveSlotUI slot, Action original)
        {
            var w = AccessTools.Field(typeof(SaveSlotUI), "selectSlotButton").GetValue(slot) as BasicButtonWrapper;
            if (!CoopSaves.IsCoop) { original(); return; }
            int slotNum = (int)AccessTools.Field(typeof(SaveSlotUI), "slotNum").GetValue(slot);
            bool has = GameManager.Instance.SaveManager.HasSaveFile(slotNum);
            WinchCore.Log.Info($"[SplitScreen] menu: coop slot {slotNum} clicked, has save {has}");
            if (!has) { CoopSession.Start(CoopSession.Players.Both); original(); return; }   // new co-op game — together
            AskWhoPlays(choice =>
            {
                if (choice == null) { CoopCopy.Focus(w != null ? w.gameObject : null); return; }
                CoopSession.Start(choice.Value);
                original();
            });
        }

        [HarmonyPrefix, HarmonyPatch(typeof(SaveSlotUI), "DoContinueOrNew")]
        private static void Launching()
        {
            _launching = true;
            if (CoopSaves.IsCoop && CoopSession.Current == CoopSession.Players.None) CoopSession.Start(CoopSession.Players.Both);
            WinchCore.Log.Info($"[SplitScreen] menu: launching {(CoopSaves.IsCoop ? "coop " + CoopSession.Current : "single")} game");
        }

        public static void AskWhoPlays(Action<CoopSession.Players?> done)
        {
            var dm = GameManager.Instance != null ? GameManager.Instance.DialogManager : null;
            if (dm == null) { done(CoopSession.Players.Both); return; }
            var opts = new DialogOptions
            {
                text = KeyWho,
                showScrim = true,
                buttonOptions = new[]
                {
                    new DialogButtonOptions { buttonString = KeyBoth, id = 0, hideOnButtonPress = true },
                    new DialogButtonOptions { buttonString = KeySolo1, id = 1, hideOnButtonPress = true },
                    new DialogButtonOptions { buttonString = KeySolo2, id = 2, hideOnButtonPress = true },
                    new DialogButtonOptions { buttonString = "prompt.cancel", id = 3, hideOnButtonPress = true, isBackOption = true },
                },
            };
            dm.ShowDialog(opts, r =>
            {
                WinchCore.Log.Info($"[SplitScreen] menu: who plays -> {r.id}");
                done(r.id == 0 ? CoopSession.Players.Both : r.id == 1 ? CoopSession.Players.SoloP1 : r.id == 2 ? CoopSession.Players.SoloP2 : (CoopSession.Players?)null);
            });
            try { LayoutWhoPlays(opts); }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] menu: who-plays layout failed: {e.Message}"); }
        }

        private static readonly AccessTools.FieldRef<PopupDialog, DialogOptions> DialogOpts =
            AccessTools.FieldRefAccess<PopupDialog, DialogOptions>("dialogOptions");
        private static readonly AccessTools.FieldRef<PopupDialog, Transform> ButtonContainer =
            AccessTools.FieldRefAccess<PopupDialog, Transform>("buttonContainer");

        /// <summary>
        /// "Who is playing today?": four buttons
        /// in a row didn't fit and overlapped. A large "Together" on top, below it
        /// two "Solo"; "Cancel" is hidden — "Back" (B) does it, as before.
        /// </summary>
        private static void LayoutWhoPlays(DialogOptions opts)
        {
            var dlg = Object.FindObjectsOfType<PopupDialog>().FirstOrDefault(d => DialogOpts(d).text == opts.text);
            var box = dlg == null ? null : ButtonContainer(dlg) as RectTransform;
            if (box == null || box.childCount < 4) { WinchCore.Log.Warn("[SplitScreen] menu: who-plays dialog not found"); return; }
            var both = box.GetChild(0); var solo1 = box.GetChild(1); var solo2 = box.GetChild(2); var cancel = box.GetChild(3);

            var h = box.GetComponent<UnityEngine.UI.HorizontalLayoutGroup>();
            float spacing = h != null ? h.spacing : 20f;
            if (h != null) Object.DestroyImmediate(h);
            var v = box.gameObject.AddComponent<UnityEngine.UI.VerticalLayoutGroup>();
            v.childAlignment = TextAnchor.LowerCenter;
            v.spacing = 16f;
            v.childControlWidth = true; v.childControlHeight = true;
            v.childForceExpandWidth = false; v.childForceExpandHeight = false;

            var row = new GameObject("CoopSoloRow", typeof(RectTransform));
            row.transform.SetParent(box, false);
            row.transform.SetSiblingIndex(1);
            var rh = row.AddComponent<UnityEngine.UI.HorizontalLayoutGroup>();
            rh.childAlignment = TextAnchor.MiddleCenter;
            rh.spacing = Mathf.Max(spacing, 28f);
            rh.childControlWidth = true; rh.childControlHeight = true;
            rh.childForceExpandWidth = false; rh.childForceExpandHeight = false;
            solo1.SetParent(row.transform, false);
            solo2.SetParent(row.transform, false);

            Size(both, 320f, 58f);
            Size(solo1, 240f, 50f);
            Size(solo2, 240f, 50f);
            cancel.gameObject.SetActive(false);

            // navigation: "Together" down — "Solo: boat 1"; the "Solo" row — left/right and up
            var sb = both.GetComponentInChildren<UnityEngine.UI.Selectable>(true);
            var s1 = solo1.GetComponentInChildren<UnityEngine.UI.Selectable>(true);
            var s2 = solo2.GetComponentInChildren<UnityEngine.UI.Selectable>(true);
            if (sb != null && s1 != null && s2 != null)
            {
                Nav(sb, null, null, null, s1);
                Nav(s1, null, s2, sb, null);
                Nav(s2, s1, null, sb, null);
            }
            // the button row became two-tier: the button strip (pinned to the window bottom, 100) and
            // the window itself (1000×500, centred) are taller, otherwise the bottom row sits on the frame
            box.sizeDelta = new Vector2(box.sizeDelta.x, 150f);
            v.padding = new RectOffset(0, 0, 4, 24);
            if (box.parent is RectTransform frame) frame.sizeDelta += new Vector2(0f, 70f);
            LayoutRebuilder.ForceRebuildLayoutImmediate(box);
            WinchCore.Log.Info("[SplitScreen] menu: who-plays laid out (both on top, solo row below, cancel on B)");
        }

        private static void Size(Transform t, float w, float hgt)
        {
            var le = t.GetComponent<UnityEngine.UI.LayoutElement>() ?? t.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
            le.preferredWidth = w; le.minWidth = w;
            le.preferredHeight = hgt; le.minHeight = hgt;
            le.flexibleWidth = 0f;
        }

        private static void Nav(UnityEngine.UI.Selectable s, UnityEngine.UI.Selectable left, UnityEngine.UI.Selectable right,
                                UnityEngine.UI.Selectable up, UnityEngine.UI.Selectable down)
        {
            var n = s.navigation;
            n.mode = UnityEngine.UI.Navigation.Mode.Explicit;
            n.selectOnLeft = left; n.selectOnRight = right; n.selectOnUp = up; n.selectOnDown = down;
            s.navigation = n;
        }
    }

    /// <summary>Who plays in the co-op save being loaded.</summary>
    internal static class CoopSession
    {
        public enum Players { None, Both, SoloP1, SoloP2 }
        public static Players Current { get; private set; } = Players.None;
        public static bool AutoStarted;

        public static void Start(Players p) { Current = p; AutoStarted = false; }
        public static void Reset() { Current = Players.None; AutoStarted = false; }
    }
}
