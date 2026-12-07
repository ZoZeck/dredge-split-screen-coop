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

        private static void SizeHalf(RectTransform rt, Transform canvas, float anchorX)
        {
            var canvasRect = ((RectTransform)canvas).rect;
            float s = CoopUi.HalfScale;
            float halfW = canvasRect.width * 0.5f;
            rt.anchorMin = rt.anchorMax = new Vector2(anchorX, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(halfW / s, canvasRect.height / s);
            rt.anchoredPosition = Vector2.zero;
            rt.localScale = new Vector3(s, s, 1f);
        }

        /// <summary>Размер окна изменился — половины подсказок по новому размеру (после CoopUi).</summary>
        public static void Resize()
        {
            for (int i = 0; i < Halves.Count; i++)
                if (Halves[i].Container != null && Halves[i].Canvas != null)
                    SizeHalf(Halves[i].Container, Halves[i].Canvas, i == 0 ? 0.25f : 0.75f);
        }

        /// <summary>Контейнер половины на холсте подсказки: масштаб и область как у интерфейса половины.</summary>
        private static Half MakeHalf(TooltipUI ui, Transform canvas, float anchorX)
        {
            var go = new GameObject("CoopTooltipHalf", typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(canvas, false);
            SizeHalf(rt, canvas, anchorX);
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

        /// <summary>
        /// Игра в начале каждого запроса подсказки обнуляет область (tooltipShowArea =
        /// null — «весь экран»); подсказки предметов сетки потом задают свою область,
        /// а подсказки узлов улучшений и исследований — нет. Подсказка такого узла у P2
        /// выбирала сторону по середине экрана и заезжала в половину P1 (игровой тест
        /// 2026-12-07). Пустую область после запроса заменяем половиной игрока.
        /// </summary>
        [HarmonyPatch(typeof(TooltipUI), "OnUITooltipRequested")]
        private static class RequestPatch
        {
            private static void Postfix(TooltipUI __instance)
            {
                if (__instance == null || ShowArea(__instance) != null) return;
                foreach (var h in Halves)
                    if (h.Ui == __instance && h.Container != null)
                    {
                        // углы области игра считает в RefreshTooltipContent — он уже прошёл
                        // с пустой областью, и без пересчёта рамка зажималась в x=0..0
                        ShowArea(__instance) = h.Container;
                        var corners = GameCorners(__instance);
                        if (corners != null && corners.Length >= 4) h.Container.GetWorldCorners(corners);
                        return;
                    }
            }
        }

        private static readonly AccessTools.FieldRef<TooltipUI, Vector3[]> GameCorners =
            AccessTools.FieldRefAccess<TooltipUI, Vector3[]>("worldCorners");

        // ------------------------------------------------ масштаб в LateUpdate

        [ThreadStatic] private static int _inLateUpdate;

        [ThreadStatic] private static TooltipUI _current;

        [HarmonyPatch(typeof(TooltipUI), "LateUpdate")]
        private static class LateUpdatePatch
        {
            // От имени владельца окна подсказки: у подсказки кнопки (узел улучшения,
            // исследования) «курсор» — рамка выбора GameManager.UIFocusObject, а она
            // подменяется по местам. Вне области окно P2 цеплялось к рамке P1 и
            // вставало в половине P1 (замечание 16, 2026-12-07).
            private static void Prefix(TooltipUI __instance)
            {
                _inLateUpdate++; _current = __instance;
                CoopContext.Enter(CoopBoat.IsActive ? CoopContext.OwnerOf(__instance) : null);
            }
            private static Exception Finalizer(Exception __exception)
            {
                CoopContext.Exit();
                _inLateUpdate--; _current = null; return __exception;
            }

            /// <summary>
            /// Сторона подсказки. Игра ставит её справа от ячейки, если курсор
            /// левее середины ЭКРАНА (x &lt; Screen.width * 0.5), иначе слева. В
            /// половине P1 курсор всегда левее середины экрана — подсказка шла
            /// вправо, упиралась в край половины и закрывала ячейки трюма (игра
            /// владельца 2026-12-06). Заменяем Screen.width в этом сравнении на
            /// удвоенную середину области подсказки игрока — середину его половины.
            /// </summary>
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var list = new List<CodeInstruction>(instructions);
                var getWidth = AccessTools.PropertyGetter(typeof(Screen), nameof(Screen.width));
                var replacement = AccessTools.Method(typeof(CoopTooltip), nameof(SideSplitWidth));
                int replaced = 0;
                for (int i = 0; i + 3 < list.Count; i++)
                {
                    if (!list[i].Calls(getWidth)) continue;
                    if (list[i + 1].opcode != System.Reflection.Emit.OpCodes.Conv_R4) continue;
                    if (!(list[i + 2].opcode == System.Reflection.Emit.OpCodes.Ldc_R4 && list[i + 2].operand is float f && Math.Abs(f - 0.5f) < 1e-6)) continue;
                    if (list[i + 3].opcode != System.Reflection.Emit.OpCodes.Mul) continue;
                    list[i] = new CodeInstruction(System.Reflection.Emit.OpCodes.Call, replacement).WithLabels(list[i].labels);
                    list[i + 1] = new CodeInstruction(System.Reflection.Emit.OpCodes.Nop);
                    replaced++;
                }
                WinchCore.Log.Info($"[SplitScreen] tooltip: side split patched at {replaced} place(s)");
                return list;
            }
        }

        /// <summary>«Ширина экрана» для выбора стороны: удвоенная середина области подсказки (по X).</summary>
        public static float SideSplitWidth()
        {
            var ui = _current;
            if (Halves.Count == 0 || ui == null) { LastSplit = -1f; return Screen.width; }
            var area = ShowArea(ui);
            if (area == null) { LastSplit = -2f; return Screen.width; }
            area.GetWorldCorners(Corners);
            LastSplit = CoopRules.TooltipSplitWidth(Corners[0].x, Corners[2].x);   // 2 * центр
            return LastSplit;
        }

        private static readonly Vector3[] Corners = new Vector3[4];

        /// <summary>Последняя «ширина» для выбора стороны (диагностика теста; −1 — окно не определено, −2 — нет области).</summary>
        public static float LastSplit;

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
