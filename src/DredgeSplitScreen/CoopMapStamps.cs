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
    /// Map stamps are shared (SaveData.mapStamps), but there are two maps — one each.
    /// A map draws stamps when opened; a stamp placed or removed by one player
    /// didn't appear on or vanish from the partner's already open map until it
    /// was reopened (2026-12-07). Now placing and removing a stamp is
    /// repeated on the other player's open map — visuals only; the data is
    /// changed by the map of the player who placed it.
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
                    // RemoveMarkerFromData on the copy removes the same entry again — it's already gone, so nothing changes.
                    using (CoopContext.As(CoopContext.OwnerOf(other) ?? Seat.P1))
                        RemoveMarker.Invoke(other, new object[] { twin });
                }
                catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] map: stamp removal copy failed: {e.InnerException?.Message ?? e.Message}"); }
                finally { _mirroring = false; }
            }
        }

        /// <summary>Open maps of the other players.</summary>
        private static IEnumerable<MapWindow> Others(MapWindow self)
        {
            foreach (var w in Object.FindObjectsOfType<MapWindow>())
                if (w != null && w != self && w.IsShowing) yield return w;
        }
    }
}
