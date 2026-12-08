using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Localization.Settings;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// "From single-player": an empty co-op slot has
    /// a button that copies a single-player save into that co-op slot.
    /// The single-player save is not changed (dredge-saveN.bin and Winch's .json
    /// are copied; backups are not). The second boat appears on the first
    /// load: a copy of boat 1 without catch or story items
    /// (CoopBoatData.CreateFromP1), at the same dock in the neighbouring slot.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopCopy
    {
        public const string KeyButton = CoopTexts.CopyButton;
        public const string KeyPick = CoopTexts.CopyPick;
        public const string KeyBoat = CoopTexts.CopyBoat;
        public const string KeyBoatCopy = CoopTexts.CopyBoatCopy;
        public const string KeyBoatNew = CoopTexts.CopyBoatNew;
        private const string KeySlotPrefix = "dss.copy.slot";

        private static readonly Dictionary<SaveSlotUI, GameObject> Buttons = new Dictionary<SaveSlotUI, GameObject>();

        [HarmonyPostfix, HarmonyPatch(typeof(SaveSlotUI), "SetupUI")]
        private static void SlotSetup(SaveSlotUI __instance)
        {
            try
            {
                bool has = (bool)AccessTools.Field(typeof(SaveSlotUI), "hasSaveFile").GetValue(__instance);
                bool show = CoopSaves.IsCoop && !has && SingleSlots().Count > 0;
                if (!Buttons.TryGetValue(__instance, out var b) || b == null)
                {
                    if (!show) return;
                    b = MakeButton(__instance);
                    Buttons[__instance] = b;
                }
                if (b != null) b.SetActive(show);
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] copy: slot button failed: {e.Message}"); }
        }

        private static GameObject MakeButton(SaveSlotUI slot)
        {
            var load = (AccessTools.Field(typeof(SaveSlotUI), "selectSlotButton").GetValue(slot) as BasicButtonWrapper)?.gameObject;
            var del = (AccessTools.Field(typeof(SaveSlotUI), "deleteSlotButton").GetValue(slot) as BasicButtonWrapper)?.gameObject;
            if (load == null || del == null) return null;
            bool was = load.activeSelf;
            load.SetActive(false);
            var copy = Object.Instantiate(load, load.transform.parent);
            load.SetActive(was);
            copy.name = "CopyFromSingle";
            var rt = (RectTransform)copy.transform; var drt = (RectTransform)del.transform;
            rt.anchorMin = drt.anchorMin; rt.anchorMax = drt.anchorMax; rt.pivot = drt.pivot;
            rt.anchoredPosition = drt.anchoredPosition; rt.sizeDelta = drt.sizeDelta;
            copy.transform.SetSiblingIndex(del.transform.GetSiblingIndex());
            var tmp = copy.GetComponentInChildren<TMPro.TMP_Text>(true);
            var loc = tmp != null ? tmp.GetComponent<UnityEngine.Localization.Components.LocalizeStringEvent>() : null;
            if (loc != null) Object.DestroyImmediate(loc);
            CoopMenu.Bind(tmp, KeyButton);
            copy.SetActive(true);
            int slotNum = (int)AccessTools.Field(typeof(SaveSlotUI), "slotNum").GetValue(slot);
            // Directly on the Unity button, as with "Co-op" (CoopMenu): the game's handler waits for the appear animation.
            var button = copy.GetComponentInChildren<UnityEngine.UI.Button>(true);
            if (button != null) button.onClick.AddListener(() => Pick(slot, slotNum));
            copy.GetComponent<BasicButtonWrapper>()?.SetCanBeClicked(true);
            return copy;
        }

        // ------------------------------------------------------------ selection and copy

        /// <summary>Single-player slots with saves: number and a "dock — day N" label.</summary>
        public static List<(int slot, string label)> SingleSlots()
        {
            var list = new List<(int, string)>();
            var sm = GameManager.Instance != null ? GameManager.Instance.SaveManager : null;
            if (sm == null || sm.SaveStrategy == null) return list;
            int n = (int)AccessTools.Field(typeof(SaveManager), "numSlots").GetValue(sm);
            for (int i = 0; i < n; i++)
            {
                string path = SinglePath(i);
                if (!File.Exists(path)) continue;
                string label = $"#{i + 1}";
                try
                {
                    var sd = sm.SaveStrategy.GetData<SaveData>(path);
                    if (sd != null)
                    {
                        string dock = sd.dockId;
                        try { dock = LocalizationSettings.StringDatabase.GetLocalizedString(LanguageManager.STRING_TABLE, sd.dockId); } catch { }
                        int day = (int)Math.Ceiling(sd.Time == 0m ? (decimal)sd.GetFloatVariable("time", 0f) : sd.Time);
                        label = CoopMenu.Text(CoopTexts.CopyDay, dock, Math.Max(1, day));
                    }
                }
                catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] copy: cannot read single slot {i}: {e.Message}"); }
                list.Add((i, label));
            }
            return list;
        }

        private static string SinglePath(int slot) => CoopSaves.SingleDir + $"dredge-save{slot}.bin";
        private static string CoopPath(int slot) => CoopSaves.CoopDir + $"dredge-save{slot}.bin";

        private static void Pick(SaveSlotUI slotUi, int coopSlot)
        {
            var singles = SingleSlots();
            var dm = GameManager.Instance != null ? GameManager.Instance.DialogManager : null;
            if (dm == null || singles.Count == 0) return;
            var buttons = new List<DialogButtonOptions>();
            foreach (var (slot, label) in singles)
            {
                string key = KeySlotPrefix + slot;
                foreach (var code in Locales()) Winch.Util.LocalizationUtil.AddLocalizedString(code, key, label);
                buttons.Add(new DialogButtonOptions { buttonString = key, id = slot, hideOnButtonPress = true });
            }
            // The game uses a back option's id as its index in buttonOptions: it must equal the position.
            buttons.Add(new DialogButtonOptions { buttonString = "prompt.cancel", id = buttons.Count, hideOnButtonPress = true, isBackOption = true });
            dm.ShowDialog(new DialogOptions { text = KeyPick, showScrim = true, buttonOptions = buttons.ToArray() }, r =>
            {
                // The game's window doesn't return selection anywhere when it closes — the gamepad "lost" the menu.
                // Selection goes to "Load" of the new slot or back to the button.
                if (r.isBackOption) { Focus(copyButtonOf(slotUi)); return; }
                PickBoat(slotUi, r.id, coopSlot);
            });
        }

        /// <summary>
        /// "Second player's boat":
        /// a copy of boat 1 or a new boat, as at game start.
        /// </summary>
        private static void PickBoat(SaveSlotUI slotUi, int singleSlot, int coopSlot)
        {
            var dm = GameManager.Instance != null ? GameManager.Instance.DialogManager : null;
            if (dm == null) return;
            var buttons = new[]
            {
                new DialogButtonOptions { buttonString = KeyBoatCopy, id = 0, hideOnButtonPress = true },
                new DialogButtonOptions { buttonString = KeyBoatNew, id = 1, hideOnButtonPress = true },
                new DialogButtonOptions { buttonString = "prompt.cancel", id = 2, hideOnButtonPress = true, isBackOption = true },
            };
            dm.ShowDialog(new DialogOptions { text = KeyBoat, showScrim = true, buttonOptions = buttons }, r =>
            {
                if (r.isBackOption) { Focus(copyButtonOf(slotUi)); return; }
                if (Copy(singleSlot, coopSlot, newBoat: r.id == 1)) RefreshWindow();
                Focus(SelectButton(slotUi));
            });
        }

        private static GameObject SelectButton(SaveSlotUI slot) =>
            (AccessTools.Field(typeof(SaveSlotUI), "selectSlotButton").GetValue(slot) as BasicButtonWrapper)?.gameObject;

        private static GameObject copyButtonOf(SaveSlotUI slot) =>
            Buttons.TryGetValue(slot, out var b) && b != null && b.activeInHierarchy ? b : SelectButton(slot);

        /// <summary>UI selection (gamepad navigation) goes to the button; one frame later, once the window has closed.</summary>
        public static void Focus(GameObject go)
        {
            if (go == null) return;
            var runner = CoopMenu.CoopButton != null ? CoopMenu.CoopButton.GetComponent<MonoBehaviour>() : null;
            if (runner == null) { UnityEngine.EventSystems.EventSystem.current?.SetSelectedGameObject(go); return; }
            runner.StartCoroutine(FocusLater(go));
        }

        private static System.Collections.IEnumerator FocusLater(GameObject go)
        {
            yield return null;
            yield return null;
            var es = UnityEngine.EventSystems.EventSystem.current;
            if (es != null && go != null && go.activeInHierarchy)
            {
                es.SetSelectedGameObject(null);
                es.SetSelectedGameObject(go);
                WinchCore.Log.Info($"[SplitScreen] menu: focus -> {go.name}");
            }
        }

        private static IEnumerable<string> Locales()
        {
            var locales = LocalizationSettings.AvailableLocales?.Locales;
            return locales != null && locales.Count > 0 ? locales.Select(l => l.Identifier.Code) : new[] { "en", "ru" };
        }

        /// <summary>Copy a single-player slot into a co-op slot. Single-player files are only read.</summary>
        public static bool Copy(int singleSlot, int coopSlot, bool newBoat = false)
        {
            try
            {
                string src = SinglePath(singleSlot), dst = CoopPath(coopSlot);
                if (!File.Exists(src)) { WinchCore.Log.Warn($"[SplitScreen] copy: no single slot {singleSlot}"); return false; }
                if (File.Exists(dst)) { WinchCore.Log.Warn($"[SplitScreen] copy: coop slot {coopSlot} is not empty"); return false; }
                Directory.CreateDirectory(CoopSaves.CoopDir);
                File.Copy(src, dst, false);
                string srcJson = Path.ChangeExtension(src, ".json"), dstJson = Path.ChangeExtension(dst, ".json");
                if (File.Exists(srcJson)) File.Copy(srcJson, dstJson, true);
                string p2 = CoopSaves.P2Path(coopSlot);
                if (File.Exists(p2)) File.Delete(p2);   // the second boat is recreated on first load
                string mark = CoopSaves.P2NewBoatMark(coopSlot);
                if (newBoat) File.WriteAllText(mark, "new boat for player 2");
                else if (File.Exists(mark)) File.Delete(mark);
                WinchCore.Log.Info($"[SplitScreen] copy: single slot {singleSlot} -> coop slot {coopSlot}, boat 2: {(newBoat ? "new" : "copy of boat 1")}");
                return true;
            }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] copy failed: {e}"); return false; }
        }

        private static void RefreshWindow()
        {
            var sm = GameManager.Instance.SaveManager;
            int n = (int)AccessTools.Field(typeof(SaveManager), "numSlots").GetValue(sm);
            for (int i = 0; i < n; i++) sm.RemoveInMemorySaveDataForSlot(i);
            sm.LoadAllIntoMemory();
            foreach (var ui in Object.FindObjectsOfType<SaveSlotUI>())
                AccessTools.Method(typeof(SaveSlotUI), "SetupUI").Invoke(ui, null);
        }
    }
}
