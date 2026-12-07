using System;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Подсказки управления внизу справа («Отчалить (B)», «Уйти (B)») — у каждого
    /// игрока свои.
    ///
    /// Панель (Canvas/ControlPromptPanel, ControlPromptUI) одна на экран и
    /// показывает действия активного набора ввода. Она лежала в правом нижнем
    /// углу — то есть в половине P2 — и показывала подсказки P1. Теперь:
    ///   * панель P1 переезжает в «половину» P1 (тот же приём, что у GameCanvas:
    ///     виртуальный экран шириной CoopUi.LayoutWidth, уменьшенный до половины);
    ///   * у P2 копия панели в его половине, разбуженная от имени P2 — читает его
    ///     активный набор и рисует значки его геймпада;
    ///   * смена набора действий (DredgeInputManager.OnPlayerActionSetChanged —
    ///     обычное поле-делегат, мимо шины событий) доходит до панели только если
    ///     набор её игрока, и обрабатывается от его имени.
    /// </summary>
    internal static class CoopPrompts
    {
        public static GameObject P1Panel { get; private set; }
        public static GameObject P2Panel { get; private set; }

        private static Transform _origParent;
        private static int _origSibling;
        private static RectTransform _halfP1, _halfP2;

        public static void Setup()
        {
            var ui = Object.FindObjectsOfType<ControlPromptUI>(true)
                .FirstOrDefault(c => c != null && c.gameObject.name == "ControlPromptPanel"
                                     && (CoopUi.P1Canvas == null || !c.transform.IsChildOf(CoopUi.P1Canvas.transform))
                                     && (CoopUi.P2Canvas == null || !c.transform.IsChildOf(CoopUi.P2Canvas.transform)));
            if (ui == null) { WinchCore.Log.Warn("[SplitScreen] prompts: ControlPromptPanel not found"); return; }

            // «Набор действий изменился» — у каждого игрока свой флаг: иначе
            // флаг P2 съедал проход P1 и рассылал набор P1.
            CoopFields.AddSlot("Input._isDirty",
                () => GameManager.Instance.Input == null ? (object)false : InputP2Pass.Dirty(GameManager.Instance.Input),
                v => { if (GameManager.Instance.Input != null && v is bool b) InputP2Pass.Dirty(GameManager.Instance.Input) = b; },
                () => true);

            P1Panel = ui.gameObject;
            _origParent = P1Panel.transform.parent;
            _origSibling = P1Panel.transform.GetSiblingIndex();
            var parentRt = _origParent as RectTransform;
            if (parentRt == null) { WinchCore.Log.Warn("[SplitScreen] prompts: panel parent is not a RectTransform"); P1Panel = null; return; }

            _halfP1 = MakeHalf(parentRt, Seat.P1);
            _halfP2 = MakeHalf(parentRt, Seat.P2);
            P1Panel.transform.SetParent(_halfP1, false);
            CoopContext.SetOwner(ui, Seat.P1);
            CoopContext.AddRoot(_halfP1, Seat.P1);

            var holder = new GameObject("CoopPromptHolder");
            holder.SetActive(false);
            P2Panel = Object.Instantiate(P1Panel, holder.transform, false);
            P2Panel.name = "ControlPromptPanel_P2";
            // Строки подсказок копия унаследовала объектами, а список
            // controlPrompts не сериализуется — сама она их не уберёт
            // («Отчалить» P1 висело у P2). Чистим контейнер до пробуждения.
            var p2ui = P2Panel.GetComponent<ControlPromptUI>();
            if (p2ui != null && AccessTools.Field(typeof(ControlPromptUI), "controlPromptEntryContainer")?.GetValue(p2ui) is GameObject cont)
                foreach (Transform child in cont.transform) Object.Destroy(child.gameObject);
            CoopContext.AddRoot(P2Panel.transform, Seat.P2);
            CoopContext.AddRoot(_halfP2, Seat.P2);
            using (CoopContext.As(Seat.P2))
                P2Panel.transform.SetParent(_halfP2, false);
            Object.Destroy(holder);

            WinchCore.Log.Info($"[SplitScreen] prompts: control prompt panel split (parent \"{_origParent.name}\")");
        }

        public static void Teardown()
        {
            if (P1Panel != null && _origParent != null)
            {
                P1Panel.transform.SetParent(_origParent, false);
                P1Panel.transform.SetSiblingIndex(_origSibling);
            }
            if (P2Panel != null) Object.Destroy(P2Panel);
            if (_halfP1 != null) Object.Destroy(_halfP1.gameObject);
            if (_halfP2 != null) Object.Destroy(_halfP2.gameObject);
            P1Panel = null; P2Panel = null; _origParent = null; _halfP1 = null; _halfP2 = null;
        }

        private static RectTransform MakeHalf(RectTransform parent, Seat seat)
        {
            var go = new GameObject("CoopPromptHalf_" + seat, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            SizeHalf(rt, parent, seat);
            return rt;
        }

        /// <summary>Размер окна изменился — половины панели подсказок по новому размеру.</summary>
        public static void Resize()
        {
            if (!(_origParent is RectTransform parent)) return;
            if (_halfP1 != null) SizeHalf(_halfP1, parent, Seat.P1);
            if (_halfP2 != null) SizeHalf(_halfP2, parent, Seat.P2);
        }

        private static void SizeHalf(RectTransform rt, RectTransform parent, Seat seat)
        {
            var r = parent.rect;
            float halfW = r.width * 0.5f;
            float scale = Mathf.Min(1f, halfW / CoopUi.LayoutWidth);
            rt.anchorMin = rt.anchorMax = new Vector2(seat == Seat.P1 ? 0.25f : 0.75f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(halfW / scale, r.height / scale);
            rt.anchoredPosition = Vector2.zero;
            rt.localScale = new Vector3(scale, scale, 1f);
        }

        private static Seat? SeatOfSet(DredgePlayerActionSet set)
        {
            if (set == null) return null;
            foreach (var seat in new[] { Seat.P1, Seat.P2 })
                if (CoopFields.ValueFor("ActionSets", seat) is DredgePlayerActionSet[] sets && Array.IndexOf(sets, set) >= 0)
                    return seat;
            return null;
        }

        [HarmonyPatch(typeof(ControlPromptUI), "OnActivePlayerActionSetChanged")]
        private static class SetChangedPatch
        {
            private static bool Prefix(ControlPromptUI __instance, DredgePlayerActionSet __0, out bool __state)
            {
                __state = false;
                if (!CoopBoat.IsActive || P1Panel == null) return true;
                var owner = CoopContext.OwnerOf(__instance);
                if (owner == null) return true;
                var setSeat = SeatOfSet(__0);
                if (setSeat != null && setSeat != owner) return false;   // чужой набор
                if (owner != CoopContext.Current) { CoopContext.Enter(owner); __state = true; }
                return true;
            }

            private static Exception Finalizer(Exception __exception, bool __state)
            {
                if (__state) CoopContext.Exit();
                return __exception;
            }
        }
    }
}
