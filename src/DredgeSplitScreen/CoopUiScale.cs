using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Corrections for the half scale (CoopUi.HalfScale): the game computes UI
    /// sizes from the whole canvas scale, but the halves are scaled down further.
    /// </summary>
    internal static class CoopUiScale
    {
        /// <summary>
        /// Cell size in screen units. It is used to put the cursor in the cell center
        /// and to offset the held item by half a cell (GridCell.OnSelected,
        /// GridManager.AddItemOfTypeToCursor); without the correction the selection frame and
        /// the item would drift off the cells.
        /// </summary>
        [HarmonyPatch(typeof(GridManager), "get_ScaledCellSize")]
        private static class CellSize
        {
            private static void Postfix(ref float __result) => __result *= CoopUi.HalfScale;
        }

        /// <summary>
        /// The selection corners (UIFocusObject) live on a separate "Canvas" canvas
        /// that is not scaled down, and take the button size in the button's own
        /// units, so in a half they would come out 1/scale times larger than the button.
        /// Fit the size and center to the target's actual world corners.
        /// </summary>
        [HarmonyPatch(typeof(UIFocusObject), "Update")]
        private static class Focus
        {
            private static readonly AccessTools.FieldRef<UIFocusObject, GameObject> Target =
                AccessTools.FieldRefAccess<UIFocusObject, GameObject>("targetObject");
            private static readonly AccessTools.FieldRef<UIFocusObject, RectTransform> Container =
                AccessTools.FieldRefAccess<UIFocusObject, RectTransform>("container");
            private static readonly Vector3[] Corners = new Vector3[4];

            private static void Postfix(UIFocusObject __instance)
            {
                if (CoopUi.HalfScale >= 0.999f) return;
                var target = Target(__instance);
                var cont = Container(__instance);
                if (target == null || cont == null || !cont.gameObject.activeSelf) return;
                if (!(target.transform is RectTransform trt)) return;
                var parent = cont.parent;
                float ps = parent != null ? parent.lossyScale.x : 1f;
                float ts = trt.lossyScale.x;
                if (ps <= 0f || Mathf.Abs(ts / ps - 1f) < 0.01f) return;
                trt.GetWorldCorners(Corners);
                cont.position = (Corners[0] + Corners[2]) * 0.5f;
                cont.sizeDelta = trt.rect.size * (ts / ps);
            }
        }

        // ------------------------------------------------ debt panel at the dock

        private static readonly List<KeyValuePair<RectTransform, Vector2>> Moved = new List<KeyValuePair<RectTransform, Vector2>>();

        /// <summary>
        /// The dock progress panel ("Ship debt") is anchored to the center with an
        /// upward offset. In a scaled-down half the offset shrinks too, and the panel
        /// drops onto the dock buttons. Divide the offset by the scale so the panel sits
        /// at the same distance from the top of the screen as in the normal game.
        /// </summary>
        public static void Layout(Transform canvas)
        {
            float s = CoopUi.HalfScale;
            if (canvas == null || s >= 0.999f) return;
            foreach (var d in canvas.GetComponentsInChildren<DockProgressUI>(true))
            {
                var rt = (RectTransform)d.transform;
                Moved.Add(new KeyValuePair<RectTransform, Vector2>(rt, rt.anchoredPosition));
                rt.anchoredPosition = new Vector2(rt.anchoredPosition.x, rt.anchoredPosition.y / s);
            }
        }

        public static void Teardown()
        {
            foreach (var kv in Moved) if (kv.Key != null) kv.Key.anchoredPosition = kv.Value;
            Moved.Clear();
        }
    }
}
