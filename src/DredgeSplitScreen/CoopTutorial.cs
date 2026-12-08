using System;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// The tutorial window ("Rotate the camera…") stays in its own half.
    ///
    /// A tutorial step sets the window's anchors and offset (TutorialStepData.position) in
    /// full-screen canvas units: e.g. centre and −480 on X means "middle of the
    /// left part of the screen". In a half the same offset pushed the window off the edge, and at the
    /// seam the divider clipped it. The offset
    /// is converted to a fraction of the half (the same relative point), and the window
    /// is then clamped inside the half.
    /// </summary>
    [HarmonyPatch(typeof(TutorialPopup), nameof(TutorialPopup.Show))]
    internal static class CoopTutorial
    {
        private static readonly Vector3[] Corners = new Vector3[4];

        private static void Postfix(TutorialPopup __instance, TutorialStepData stepData)
        {
            try
            {
                if (!CoopBoat.IsActive || __instance == null || stepData == null) return;
                var rt = (RectTransform)__instance.transform;
                var half = rt.parent as RectTransform;
                if (half == null || !half.name.StartsWith("CoopHalf_")) return;   // minigame windows sit inside their own windows
                float s = CoopUi.HalfScale;
                if (s <= 0f) return;
                // half width in canvas units is W/(2s), height is H/s: same fraction
                var (ox, oy) = CoopRules.TutorialOffsetInHalf(stepData.position.x, stepData.position.y, s);
                rt.anchoredPosition = new Vector2(ox, oy);
                Clamp(rt, half);
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] tutorial: placement failed: {e.Message}"); }
        }

        /// <summary>Move the whole window inside the half (with a margin) if it sticks out.</summary>
        private static void Clamp(RectTransform rt, RectTransform half)
        {
            Canvas.ForceUpdateCanvases();
            half.GetWorldCorners(Corners);
            float hx0 = Corners[0].x, hx1 = Corners[2].x, hy0 = Corners[0].y, hy1 = Corners[2].y;
            rt.GetWorldCorners(Corners);
            float x0 = Corners[0].x, x1 = Corners[2].x, y0 = Corners[0].y, y1 = Corners[2].y;
            const float pad = 16f;
            float dx = CoopRules.ClampShift(x0, x1, hx0, hx1, pad);
            float dy = CoopRules.ClampShift(y0, y1, hy0, hy1, pad);
            if (dx == 0f && dy == 0f) return;
            var scale = rt.lossyScale;
            rt.anchoredPosition += new Vector2(dx / (scale.x == 0 ? 1 : scale.x), dy / (scale.y == 0 ? 1 : scale.y));
        }
    }
}
