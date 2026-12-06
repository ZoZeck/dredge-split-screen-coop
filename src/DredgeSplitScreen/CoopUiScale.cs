using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Поправки на масштаб половин (CoopUi.HalfScale): игра считает размеры
    /// интерфейса по масштабу всего холста, а половины ещё уменьшены.
    /// </summary>
    internal static class CoopUiScale
    {
        /// <summary>
        /// Размер клетки в экранных единицах. По нему курсор встаёт в центр
        /// клетки и предмет в руке смещается на полклетки (GridCell.OnSelected,
        /// GridManager.AddItemOfTypeToCursor) — без поправки рамка выбора и
        /// предмет уезжали мимо клеток.
        /// </summary>
        [HarmonyPatch(typeof(GridManager), "get_ScaledCellSize")]
        private static class CellSize
        {
            private static void Postfix(ref float __result) => __result *= CoopUi.HalfScale;
        }

        /// <summary>
        /// Уголки выбора (UIFocusObject) живут на отдельном холсте «Canvas»,
        /// который не уменьшен, и берут размер кнопки в её собственных
        /// единицах — на половине они выходили в 1/масштаб раз больше кнопки.
        /// Подгоняем размер и центр по реальным мировым углам цели.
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

        // ------------------------------------------------ панель долга у причала

        private static readonly List<KeyValuePair<RectTransform, Vector2>> Moved = new List<KeyValuePair<RectTransform, Vector2>>();

        /// <summary>
        /// Панель прогресса причала («Долг за корабль») привязана к центру со
        /// сдвигом вверх. В уменьшенной половине сдвиг тоже уменьшался, и панель
        /// опускалась на кнопки причала. Делим сдвиг на масштаб — панель стоит
        /// на том же расстоянии от верха экрана, что и в обычной игре.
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
