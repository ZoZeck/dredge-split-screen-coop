using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Item tooltip — each player has their own, in their own half and at its scale.
    ///
    /// The game has one tooltip window (GameCanvases/Tooltip canvas, TooltipUI) for the whole
    /// screen. It runs on the "item hovered", "tooltip requested / remove
    /// tooltip" events — these are player events (CoopEvents.LocalEvents), so it is
    /// enough to give P2 its own copy of the window and assign owners: a P1 event
    /// reaches P1's window, a P2 event reaches P2's window.
    ///
    ///   * the canvas copy for P2 is enabled on behalf of P2: in Awake the window takes
    ///     P2's grid cursor (GridManager.CursorProxy is swapped per call site);
    ///   * the contents of each canvas go into a half container (scale as in
    ///     the half's UI), and the tooltipShowArea bounds are that
    ///     half: the tooltip does not spill onto the other screen;
    ///   * TooltipUI.LateUpdate computes sizes from GameManager.ScaleFactor
    ///     (whole-canvas scale) — during LateUpdate it is multiplied by the
    ///     half's scale.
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

                // canvas copy for P2, enabled on behalf of P2
                var holder = new GameObject("CoopTooltipHolder");
                holder.SetActive(false);
                _p2Canvas = Object.Instantiate(canvas.gameObject, holder.transform, false);
                _p2Canvas.name = canvas.name + "_P2";
                _p2Canvas.SetActive(false);   // wakes up below, on behalf of P2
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

        /// <summary>The window size changed — tooltip halves follow the new size (after CoopUi).</summary>
        public static void Resize()
        {
            for (int i = 0; i < Halves.Count; i++)
                if (Halves[i].Container != null && Halves[i].Canvas != null)
                    SizeHalf(Halves[i].Container, Halves[i].Canvas, i == 0 ? 0.25f : 0.75f);
        }

        /// <summary>Half container on the tooltip canvas: scale and area as in the half's UI.</summary>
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
        /// At the start of every tooltip request the game resets the area (tooltipShowArea =
        /// null — "the whole screen"); grid item tooltips then set their own area,
        /// but upgrade and research node tooltips do not. Such a node's tooltip for P2
        /// picked its side by the screen center and slid into P1's half.
        /// An empty area after the request is replaced with the player's half.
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
                        // the game computes the area corners in RefreshTooltipContent — it has already run
                        // with an empty area, and without a recompute the frame was squeezed into x=0..0
                        ShowArea(__instance) = h.Container;
                        var corners = GameCorners(__instance);
                        if (corners != null && corners.Length >= 4) h.Container.GetWorldCorners(corners);
                        return;
                    }
            }
        }

        private static readonly AccessTools.FieldRef<TooltipUI, Vector3[]> GameCorners =
            AccessTools.FieldRefAccess<TooltipUI, Vector3[]>("worldCorners");

        // ------------------------------------------------ scale in LateUpdate

        [ThreadStatic] private static int _inLateUpdate;

        [ThreadStatic] private static TooltipUI _current;

        [HarmonyPatch(typeof(TooltipUI), "LateUpdate")]
        private static class LateUpdatePatch
        {
            // On behalf of the tooltip window's owner: for a button tooltip (upgrade node,
            // research node) the "cursor" is the GameManager.UIFocusObject selection frame, which
            // is swapped per call site. Outside a scope P2's window latched onto P1's frame and
            // appeared in P1's half.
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
            /// Tooltip side. The game places it to the right of the cell if the cursor
            /// is left of the SCREEN center (x &lt; Screen.width * 0.5), otherwise to the left. In
            /// P1's half the cursor is always left of the screen center — the tooltip went
            /// right, hit the edge of the half and covered the hold cells. In this
            /// comparison Screen.width is replaced with
            /// twice the center of the player's tooltip area — the middle of their half.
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

        /// <summary>"Screen width" for picking the side: twice the center of the tooltip area (along X).</summary>
        public static float SideSplitWidth()
        {
            var ui = _current;
            if (Halves.Count == 0 || ui == null) { LastSplit = -1f; return Screen.width; }
            var area = ShowArea(ui);
            if (area == null) { LastSplit = -2f; return Screen.width; }
            area.GetWorldCorners(Corners);
            LastSplit = CoopRules.TooltipSplitWidth(Corners[0].x, Corners[2].x);   // 2 * center
            return LastSplit;
        }

        private static readonly Vector3[] Corners = new Vector3[4];

        /// <summary>Last "width" for picking the side (test diagnostics; −1 — window unknown, −2 — no area).</summary>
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
