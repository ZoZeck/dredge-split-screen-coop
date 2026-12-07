using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Баннеры игры («Исследование завершено», улучшение, способность, трофей,
    /// книга) живут на общем полноэкранном холсте BannerCanvas и встают по центру
    /// экрана — ровно на стык половин (игровой тест 2026-12-07: P2 изучил лебёдку,
    /// баннер лёг поперёк обеих половин и обрезался окном исследований P2).
    /// Баннер запоминает игрока, от имени которого пришло событие, и показывается
    /// в его половине, в масштабе половины; выбор «верх/низ» (открыто ли окно)
    /// тоже по окнам этого игрока.
    /// </summary>
    internal static class CoopBanners
    {
        private sealed class SeatBox { public Seat Seat; }
        private static readonly ConditionalWeakTable<object, SeatBox> Seats = new ConditionalWeakTable<object, SeatBox>();
        private static readonly AccessTools.FieldRef<BannersUI, BannerUI> BannerRef =
            AccessTools.FieldRefAccess<BannersUI, BannerUI>("bannerUI");
        private static Vector3? _origScale;
        private static float _origX;

        /// <summary>Последнее размещение (диагностика теста): игрок и x в единицах холста.</summary>
        public static string Last = "";

        [HarmonyPatch(typeof(BannersUI), "AddNewListing")]
        private static class AddPatch
        {
            private static void Prefix(object __0)
            {
                if (__0 == null) return;
                Seats.Remove(__0);
                Seats.Add(__0, new SeatBox { Seat = CoopContext.Current });
            }
        }

        [HarmonyPatch(typeof(BannersUI), "ProcessListing")]
        private static class ProcessPatch
        {
            private static readonly System.Reflection.FieldInfo QueueField = AccessTools.Field(typeof(BannersUI), "queue");

            private static void Prefix(BannersUI __instance, out Seat? __state)
            {
                __state = null;
                if (!CoopBoat.IsActive || __instance == null) return;
                object head = null;
                foreach (var l in (System.Collections.IEnumerable)QueueField.GetValue(__instance)) { head = l; break; }
                if (head == null) return;
                __state = Seats.TryGetValue(head, out var box) ? box.Seat : Seat.P1;
                CoopContext.Enter(__state);
            }

            private static void Finalizer(BannersUI __instance, Seat? __state)
            {
                if (__state.HasValue) CoopContext.Exit();
                try { Place(__instance, __state); }
                catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] banners: placement failed: {e.Message}"); }
            }
        }

        private static void Place(BannersUI ui, Seat? seat)
        {
            var banner = ui == null ? null : BannerRef(ui);
            if (banner == null) return;
            var rt = (RectTransform)banner.transform;
            if (_origScale == null) { _origScale = rt.localScale; _origX = rt.anchoredPosition.x; }
            var canvas = rt.GetComponentInParent<Canvas>();
            var crt = canvas == null ? null : canvas.rootCanvas.transform as RectTransform;
            bool coop = CoopBoat.IsActive && seat.HasValue && crt != null;
            float x = coop ? CoopRules.BannerX(seat.Value == Seat.P2 ? 1 : 0, crt.rect.width) : _origX;
            float s = coop ? CoopUi.HalfScale : 1f;
            rt.anchoredPosition = new Vector2(x, rt.anchoredPosition.y);
            rt.localScale = _origScale.Value * s;
            Last = coop ? $"{seat.Value} x={x:F0} scale={s:F2}" : "solo";
        }
    }
}
