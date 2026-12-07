using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Localization.Settings;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Главное меню (решения владельца 2026-12-07, макеты «Кооп-сохранения»):
    ///   • кнопка «Кооп (2 игрока)» под «Загрузить / Новая» — копия игровой
    ///     кнопки; открывает то же окно слотов, но над папкой saves-coop;
    ///   • «Продолжить» и «Загрузить / Новая» — всегда одиночные;
    ///   • «Загрузить» у занятого кооп-слота — сначала «Кто сегодня играет?»:
    ///     Вдвоём / Один: лодка 1 / Один: лодка 2.
    /// Кооп включается сам после загрузки кооп-сохранения (CoopSession).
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

        /// <summary>Строка мода на языке игры (русский — для ru, иначе английский).</summary>
        public static string Text(string key) => Texts.TryGetValue(key, out var t) ? (IsRussian() ? t.ru : t.en) : key;

        /// <summary>Строки мода — в таблицу переводов Winch (для диалогов игры, которые берут ключи).</summary>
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

        /// <summary>Строка, собранная на ходу (с подставленными значениями), — во все языки.</summary>
        public static void SetRuntimeString(string key, string text)
        {
            var locales = LocalizationSettings.AvailableLocales?.Locales;
            var codes = locales != null && locales.Count > 0 ? locales.Select(l => l.Identifier.Code).ToList() : new List<string> { "en", "ru" };
            foreach (var code in codes) Winch.Util.LocalizationUtil.AddLocalizedString(code, key, text);
        }

        // ------------------------------------------------------------ кнопка

        private static PopupWindow _slotWindow;
        private static bool _launching;
        public static GameObject CoopButton { get; private set; }

        [HarmonyPostfix, HarmonyPatch(typeof(TitleController), "Awake")]
        private static void TitleAwake(TitleController __instance)
        {
            // Главное меню всегда начинает с одиночных слотов.
            _launching = false;
            CoopSession.Reset();
            CoopSaves.SetMode(CoopSaves.SaveMode.Single);
            RegisterStrings();
            try
            {
                _slotWindow = AccessTools.Field(typeof(TitleController), "saveSlotWindow").GetValue(__instance) as PopupWindow;
                // Образец — «Настройки»: эта кнопка есть всегда («Загрузить / Новая» игра
                // убирает, если одиночных сохранений нет). Её собственный обработчик снимается.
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
                // Под «Загрузить / Новая», а если её нет — перед «Настройками».
                int at = load != null && load.transform.parent == settings.transform.parent ? load.transform.GetSiblingIndex() + 1 : settings.transform.GetSiblingIndex();
                copy.transform.SetSiblingIndex(at);
                copy.SetActive(true);
                // Прямо на кнопку Unity: обработчик игры (BasicButtonWrapper) пускает нажатие
                // только после своей анимации появления, а у копии после возврата в меню
                // она могла не завершиться — кнопка не нажималась.
                var button = copy.GetComponentInChildren<UnityEngine.UI.Button>(true);
                if (button != null) button.onClick.AddListener(OnCoopClicked);
                var wrapper = copy.GetComponent<BasicButtonWrapper>();
                if (wrapper != null) wrapper.SetCanBeClicked(true);
                CoopButton = copy;
                WinchCore.Log.Info("[SplitScreen] menu: coop button added");
            }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] menu: coop button failed: {e}"); }
        }

        public static void OnCoopClicked()
        {
            if (_slotWindow == null || _slotWindow.IsShowing)
            {
                WinchCore.Log.Info($"[SplitScreen] menu: coop click ignored (window {(_slotWindow == null ? "missing" : "already showing")})");
                return;
            }
            CoopSaves.SetMode(CoopSaves.SaveMode.Coop);
            _slotWindow.Show();
            WinchCore.Log.Info("[SplitScreen] menu: coop slots shown");
        }

        // «Загрузить / Новая» и «Продолжить» — одиночные.
        [HarmonyPrefix, HarmonyPatch(typeof(LoadGameButton), "OnClick")]
        private static void LoadClicked() => CoopSaves.SetMode(CoopSaves.SaveMode.Single);

        [HarmonyPrefix, HarmonyPatch(typeof(ContinueOrNewButton), "OnClick")]
        private static void ContinueClicked() => CoopSaves.SetMode(CoopSaves.SaveMode.Single);

        // Окно слотов закрыли, ничего не загрузив, — обратно к одиночным.
        [HarmonyPostfix, HarmonyPatch(typeof(TitleController), "OnSaveSlotWindowHideComplete")]
        private static void SlotWindowHidden()
        {
            if (!_launching) CoopSaves.SetMode(CoopSaves.SaveMode.Single);
            if (CoopButton != null && CoopSaves.IsCoop == false) { }
        }

        // ------------------------------------------------------------ «кто играет»

        // Winch сам перехватывает OnClicked (своим префиксом грузит игру), поэтому
        // вопрос задаётся раньше — в обработчике кнопки слота: обработчик игры
        // OnClicked заменён на свой, который после ответа зовёт OnClicked.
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
            if (!has) { CoopSession.Start(CoopSession.Players.Both); original(); return; }   // новая кооп-игра — вдвоём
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
        }
    }

    /// <summary>Кто играет в загружаемом кооп-сохранении.</summary>
    internal static class CoopSession
    {
        public enum Players { None, Both, SoloP1, SoloP2 }
        public static Players Current { get; private set; } = Players.None;
        public static bool AutoStarted;

        public static void Start(Players p) { Current = p; AutoStarted = false; }
        public static void Reset() { Current = Players.None; AutoStarted = false; }
    }
}
