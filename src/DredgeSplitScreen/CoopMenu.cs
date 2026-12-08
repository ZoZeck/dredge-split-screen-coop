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
    /// Main menu (project owner's decisions, 2026-12-07, "Co-op saves" mockups):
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
        public const string KeyMenu = "dss.menu.coop";
        public const string KeyWho = "dss.who.text";
        public const string KeyBoth = "dss.who.both";
        public const string KeySolo1 = "dss.who.solo1";
        public const string KeySolo2 = "dss.who.solo2";

        private static readonly Dictionary<string, (string ru, string en)> Texts = new Dictionary<string, (string, string)>
        {
            { KeyMenu, ("Кооп (2 игрока)", "Co-op (2 players)") },
            { KeyWho, ("Кто сегодня играет?\n\n«Вдвоём» — каждый на своей лодке, экран делится пополам.\n«Один» — одна лодка на весь экран; вторая ждёт у своего причала со всем грузом.",
                       "Who is playing today?\n\n“Together” — each on their own boat, split screen.\n“Solo” — one boat full screen; the other waits at its dock with all its cargo.") },
            { KeyBoth, ("Вдвоём", "Together") },
            { KeySolo1, ("Один: лодка 1", "Solo: boat 1") },
            { KeySolo2, ("Один: лодка 2", "Solo: boat 2") },
            { CoopSaveRules.KeyQuitNotBoth, ("Вы действительно хотите выйти?\n\nИгра сохраняется, только когда обе лодки у причала.\n{0}. Последнее сохранение: {1}.\nВсё, что было после, пропадёт.",
                                             "Are you sure you want to quit?\n\nThe game saves only when both boats are docked.\n{0}. Last save: {1}.\nEverything since then will be lost.") },
            { CoopSaveRules.KeyQuitNoSave, ("Выйти без сохранения", "Quit without saving") },
            { CoopCopy.KeyButton, ("Из одиночной", "From single") },
            { CoopReportBug.Key, ("Сообщить об ошибке", "Report a bug") },
            { CoopVersionGate.KeyOk, ("Понятно", "OK") },
            { CoopCopy.KeyPick, ("Продолжить одиночную игру вдвоём\n\nВыберите одиночное сохранение. В кооп-слот попадёт его копия, само сохранение не изменится.",
                                 "Continue a single-player game together\n\nPick a single-player save. A copy goes into this co-op slot; the save itself is not changed.") },
            { CoopCopy.KeyBoat, ("Лодка второго игрока\n\n«Копия лодки 1» — тот же корпус, улучшения и снаряжение. Трюм и трал пустые, сюжетных предметов и реликвий нет. Можно сразу плыть куда угодно.\n\n«Новая лодка» — как в начале игры: простой корпус и стартовое снаряжение. Улучшения покупаются заново у корабельщика за общие деньги.\n\nЛодка 2 появится у того же причала, на соседнем месте.",
                                 "Boat of player 2\n\n“Copy of boat 1” — same hull, upgrades and equipment. Empty hold and trawl, no story items or relics. Can go anywhere right away.\n\n“New boat” — as at the start of the game: basic hull and starting equipment. Upgrades are bought again at the shipwright with shared money.\n\nBoat 2 appears at the same dock, in the next berth.") },
            { CoopCopy.KeyBoatCopy, ("Копия лодки 1", "Copy of boat 1") },
            { CoopCopy.KeyBoatNew, ("Новая лодка", "New boat") },
        };

        public static bool IsRussian()
        {
            var code = LocalizationSettings.SelectedLocale != null ? LocalizationSettings.SelectedLocale.Identifier.Code : "en";
            return code.StartsWith("ru", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A mod string in the game's language (Russian for ru, otherwise English).</summary>
        public static string Text(string key) => Texts.TryGetValue(key, out var t) ? (IsRussian() ? t.ru : t.en) : key;

        /// <summary>Mod strings go into Winch's translation table (for game dialogs that take keys).</summary>
        public static void RegisterStrings()
        {
            try
            {
                var locales = LocalizationSettings.AvailableLocales?.Locales;
                var codes = locales != null && locales.Count > 0 ? locales.Select(l => l.Identifier.Code).ToList() : new List<string> { "en", "ru" };
                foreach (var code in codes)
                    foreach (var kv in Texts)
                        Winch.Util.LocalizationUtil.AddLocalizedString(code, kv.Key,
                            code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? kv.Value.ru : kv.Value.en);
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] menu: strings not registered: {e.Message}"); }
        }

        /// <summary>A string built on the fly (with values filled in) — into all languages.</summary>
        public static void SetRuntimeString(string key, string text)
        {
            var locales = LocalizationSettings.AvailableLocales?.Locales;
            var codes = locales != null && locales.Count > 0 ? locales.Select(l => l.Identifier.Code).ToList() : new List<string> { "en", "ru" };
            foreach (var code in codes) Winch.Util.LocalizationUtil.AddLocalizedString(code, key, text);
        }

        // ------------------------------------------------------------ button

        private static PopupWindow _slotWindow;
        private static bool _launching;
        public static GameObject CoopButton { get; private set; }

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
                if (tmp != null) tmp.text = Text(KeyMenu);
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
        /// "Who is playing today?" (project owner's decision, 2026-12-07): four buttons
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
