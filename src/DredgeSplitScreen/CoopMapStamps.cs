using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Метки на карте общие (SaveData.mapStamps), а карт две — у каждого своя.
    /// Карта рисует метки при открытии; поставленная или снятая одним игроком
    /// метка на уже открытой карте напарника не появлялась и не пропадала до
    /// переоткрытия (замечание 24, 2026-12-07). Теперь установка и снятие метки
    /// повторяются на открытой карте другого игрока — только картинка, данные
    /// меняет карта того, кто ставил.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopMapStamps
    {
        private static MapWindow _placing;
        private static bool _mirroring;

        private static readonly MethodInfo AddStamp = AccessTools.Method(typeof(MapWindow), "AddMapStamp");
        private static readonly MethodInfo RemoveMarker = AccessTools.Method(typeof(MapWindow), "RemoveSelectableMarker");
        private static readonly AccessTools.FieldRef<MapWindow, List<SelectableMapMarker>> Markers =
            AccessTools.FieldRefAccess<MapWindow, List<SelectableMapMarker>>("allSelectableMarkers");

        [HarmonyPrefix, HarmonyPatch(typeof(MapWindow), "OnPlaceMarkerPressComplete")]
        private static void PlacePrefix(MapWindow __instance) { _placing = __instance; }

        [HarmonyFinalizer, HarmonyPatch(typeof(MapWindow), "OnPlaceMarkerPressComplete")]
        private static Exception PlaceFinalizer(Exception __exception) { _placing = null; return __exception; }

        [HarmonyPostfix, HarmonyPatch(typeof(MapWindow), "AddMapStamp")]
        private static void AddPostfix(MapWindow __instance, object[] __args)
        {
            if (!CoopBoat.IsActive || _mirroring || _placing != __instance) return;
            foreach (var other in Others(__instance))
            {
                try
                {
                    _mirroring = true;
                    using (CoopContext.As(CoopContext.OwnerOf(other) ?? Seat.P1))
                        AddStamp.Invoke(other, new[] { __args[0], __args[1] });
                }
                catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] map: stamp copy failed: {e.InnerException?.Message ?? e.Message}"); }
                finally { _mirroring = false; }
            }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(MapWindow), "RemoveSelectableMarker")]
        private static void RemovePostfix(MapWindow __instance, SelectableMapMarker __0)
        {
            if (!CoopBoat.IsActive || _mirroring || !(__0 is MapStamp removed)) return;
            var data = removed.StampData;
            if (data == null) return;
            foreach (var other in Others(__instance))
            {
                var list = Markers(other);
                if (list == null) continue;
                MapStamp twin = null;
                foreach (var m in list)
                    if (m is MapStamp ms && ms != null && ReferenceEquals(ms.StampData, data)) { twin = ms; break; }
                if (twin == null) continue;
                try
                {
                    _mirroring = true;
                    // RemoveMarkerFromData у копии ещё раз уберёт ту же запись — её уже нет, это ничего не меняет.
                    using (CoopContext.As(CoopContext.OwnerOf(other) ?? Seat.P1))
                        RemoveMarker.Invoke(other, new object[] { twin });
                }
                catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] map: stamp removal copy failed: {e.InnerException?.Message ?? e.Message}"); }
                finally { _mirroring = false; }
            }
        }

        /// <summary>Открытые карты других игроков.</summary>
        private static IEnumerable<MapWindow> Others(MapWindow self)
        {
            foreach (var w in Object.FindObjectsOfType<MapWindow>())
                if (w != null && w != self && w.IsShowing) yield return w;
        }
    }
}
