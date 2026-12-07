using System;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Окно обучения («Вращайте камеру…») — в своей половине.
    ///
    /// Шаг обучения задаёт якоря и сдвиг окна (TutorialStepData.position) в
    /// единицах холста во весь экран: например, центр и −480 по X — «середина
    /// левой части экрана». В половине тот же сдвиг уводил окно за край, у
    /// стыка его обрезал разделитель (замечание 17, 2026-12-07). Сдвиг
    /// пересчитывается в долю половины (та же относительная точка), а окно
    /// затем прижимается внутрь половины.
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
                if (half == null || !half.name.StartsWith("CoopHalf_")) return;   // окна мини-игр стоят в своих окнах
                float s = CoopUi.HalfScale;
                if (s <= 0f) return;
                // ширина половины в единицах холста — W/(2s), высота — H/s: та же доля
                var (ox, oy) = CoopRules.TutorialOffsetInHalf(stepData.position.x, stepData.position.y, s);
                rt.anchoredPosition = new Vector2(ox, oy);
                Clamp(rt, half);
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] tutorial: placement failed: {e.Message}"); }
        }

        /// <summary>Сдвинуть окно целиком внутрь половины (с отступом), если вылезает.</summary>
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
