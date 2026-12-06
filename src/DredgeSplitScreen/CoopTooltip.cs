using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Подсказка предмета — своя у каждого игрока, в своей половине и в её масштабе.
    ///
    /// В игре одно окно подсказки (холст GameCanvases/Tooltip, TooltipUI) на весь
    /// экран. Оно живёт на событиях «наведён предмет», «запрошена / убрать
    /// подсказку» — это события игрока (CoopEvents.LocalEvents), так что
    /// достаточно дать P2 свою копию окна и назначить владельцев: событие P1
    /// дойдёт до окна P1, событие P2 — до окна P2.
    ///
    ///   * копия холста для P2 включается от имени P2: в Awake окно берёт курсор
    ///     сетки P2 (GridManager.CursorProxy подменён по местам);
    ///   * содержимое каждого холста кладётся в контейнер половины (масштаб как у
    ///     интерфейса половины), а область ограничения tooltipShowArea — эта
    ///     половина: подсказка не вылезает на чужой экран;
    ///   * TooltipUI.LateUpdate считает размеры по GameManager.ScaleFactor
    ///     (масштаб всего холста) — на время LateUpdate он домножается на масштаб
    ///     половины.
    /// </summary>
    internal static class CoopTooltip
    {
        public static TooltipUI P1 { get; private set; }
        public static TooltipUI P2 { get; private set; }

        private static GameObject _p2Canvas;
        private static readonly List<Half> Halves = new List<Half>();
        private static readonly AccessTools.FieldRef<TooltipUI, RectTransform> ShowArea =
            AccessTools.FieldRefAccess<TooltipUI, RectTransform>("tooltipShowArea");

        private sealed class Half
        {
            public TooltipUI Ui; public Transform Canvas; public RectTransform Container;
            public List<Transform> Children; public RectTransform OldShowArea;
        }

        public static void Setup()
        {
            try
            {
                P1 = Object.FindObjectOfType<TooltipUI>();
                if (P1 == null) { WinchCore.Log.Warn("[SplitScreen] tooltip: no TooltipUI"); return; }
                var canvas = P1.GetComponentInParent<Canvas>()?.rootCanvas;
                if (canvas == null) { WinchCore.Log.Warn("[SplitScreen] tooltip: TooltipUI has no canvas"); return; }

                // копия холста для P2, включается от имени P2
                var holder = new GameObject("CoopTooltipHolder");
                holder.SetActive(false);
                _p2Canvas = Object.Instantiate(canvas.gameObject, holder.transform, false);
                _p2Canvas.name = canvas.name + "_P2";
                _p2Canvas.SetActive(false);   // проснётся ниже, от имени P2
                P2 = _p2Canvas.GetComponentInChildren<TooltipUI>(true);

                CoopContext.SetOwner(P1, Seat.P1);
                CoopContext.AddRoot(canvas.transform, Seat.P1);
                CoopContext.SetOwner(P2, Seat.P2);
                CoopContext.AddRoot(_p2Canvas.transform, Seat.P2);
                CoopContext.AddRoot(holder.transform, Seat.P2);

                _p2Canvas.transform.SetParent(canvas.transform.parent, false);
                Object.Destroy(holder);
                using (CoopContext.As(Seat.P2))
                    _p2Canvas.SetActive(true);

                Halves.Add(MakeHalf(P1, canvas.transform, 0.25f));
                Halves.Add(MakeHalf(P2, _p2Canvas.transform, 0.75f));
                WinchCore.Log.Info($"[SplitScreen] tooltip: P2 copy \"{_p2Canvas.name}\", scale {CoopUi.HalfScale:F3}");
            }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] tooltip setup failed: {e}"); }
        }

        /// <summary>Контейнер половины на холсте подсказки: масштаб и область как у интерфейса половины.</summary>
        private static Half MakeHalf(TooltipUI ui, Transform canvas, float anchorX)
        {
            var go = new GameObject("CoopTooltipHalf", typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(canvas, false);
            var canvasRect = ((RectTransform)canvas).rect;
            float s = CoopUi.HalfScale;
            float halfW = canvasRect.width * 0.5f;
            rt.anchorMin = rt.anchorMax = new Vector2(anchorX, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(halfW / s, canvasRect.height / s);
            rt.anchoredPosition = Vector2.zero;
            rt.localScale = new Vector3(s, s, 1f);
            var children = new List<Transform>();
            for (int i = 0; i < canvas.childCount; i++)
            {
                var ch = canvas.GetChild(i);
                if (ch != rt) children.Add(ch);
            }
            foreach (var ch in children) ch.SetParent(rt, false);
            var h = new Half { Ui = ui, Canvas = canvas, Container = rt, Children = children, OldShowArea = ShowArea(ui) };
            ShowArea(ui) = rt;
            return h;
        }

        public static void Teardown()
        {
            foreach (var h in Halves)
            {
                if (h.Ui != null) ShowArea(h.Ui) = h.OldShowArea;
                if (h.Canvas != null)
                    foreach (var ch in h.Children) if (ch != null) ch.SetParent(h.Canvas, false);
                if (h.Container != null) Object.Destroy(h.Container.gameObject);
            }
            Halves.Clear();
            if (_p2Canvas != null) Object.Destroy(_p2Canvas);
            _p2Canvas = null; P1 = null; P2 = null;
        }

        // ------------------------------------------------ масштаб в LateUpdate

        [ThreadStatic] private static int _inLateUpdate;

        [HarmonyPatch(typeof(TooltipUI), "LateUpdate")]
        private static class LateUpdatePatch
        {
            private static void Prefix() => _inLateUpdate++;
            private static Exception Finalizer(Exception __exception) { _inLateUpdate--; return __exception; }
        }

        [HarmonyPatch(typeof(GameManager), "get_ScaleFactor")]
        private static class ScaleFactorPatch
        {
            private static void Postfix(ref float __result)
            {
                if (_inLateUpdate > 0 && Halves.Count > 0) __result *= CoopUi.HalfScale;
            }
        }
    }
}
