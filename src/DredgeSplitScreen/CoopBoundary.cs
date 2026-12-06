using System;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Край мира держит обе лодки (решение владельца 2026-12-06).
    ///
    /// В игре край — не стена: за мягким радиусом показывается предупреждение,
    /// за жёстким появляется Левиафан и нападает (событие мира). Проверка
    /// BoundaryEnforcer смотрела только на P1. Теперь его состояние делится по
    /// местам, Update выполняется за каждого игрока, предупреждение — своё
    /// в половине каждого, а Левиафан приходит через события мира того игрока,
    /// кто заплыл (CoopWorldEvents).
    /// </summary>
    [HarmonyPatch]
    internal static class CoopBoundary
    {
        private static readonly Action<BoundaryEnforcer> RunUpdate =
            AccessTools.MethodDelegate<Action<BoundaryEnforcer>>(AccessTools.Method(typeof(BoundaryEnforcer), "Update"));
        private static readonly AccessTools.FieldRef<BoundaryEnforcer, GameObject> Warning =
            AccessTools.FieldRefAccess<BoundaryEnforcer, GameObject>("outOfBoundsWarning");

        private static bool _inP2;
        private static BoundaryEnforcer _be;

        public static void Setup()
        {
            _be = UnityEngine.Object.FindObjectOfType<BoundaryEnforcer>();
            if (_be == null) { WinchCore.Log.Warn("[SplitScreen] boundary: no BoundaryEnforcer"); return; }

            AddValue("BE.hasSpawnedLeviathan", "hasSpawnedLeviathan", () => false);
            AddValue("BE.teleportInProgress", "teleportInProgress", () => false);
            AddValue("BE.teleportCastTime", "teleportCastTime", () => 0f);
            AddValue("BE.timeOfLastCheck", "timeOfLastCheck", () => 0f);

            var w1 = Warning(_be);
            var w2 = w1 == null ? null : CoopUi.MapObject(w1) as GameObject;
            if (w2 != null)
                CoopFields.AddField<BoundaryEnforcer, GameObject>("BE.outOfBoundsWarning", () => _be, "outOfBoundsWarning", () => w2);
            WinchCore.Log.Info($"[SplitScreen] boundary: per-seat; warning P1={(w1 == null ? "none" : w1.name)} P2 copy={(w2 != null)}");
        }

        private static void AddValue(string name, string field, Func<object> p2)
        {
            var f = AccessTools.Field(typeof(BoundaryEnforcer), field);
            CoopFields.AddSlot(name,
                () => _be == null ? null : f.GetValue(_be),
                v => { if (_be != null && v != null) f.SetValue(_be, v); },
                p2);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(BoundaryEnforcer), "Update")]
        private static void UpdatePrefix(out bool __state)
        {
            __state = CoopBoat.IsActive;
            if (__state) CoopContext.Enter(_inP2 ? Seat.P2 : Seat.P1);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(BoundaryEnforcer), "Update")]
        private static void UpdatePostfix(BoundaryEnforcer __instance)
        {
            if (!CoopBoat.IsActive || _inP2) return;
            _inP2 = true;
            try { RunUpdate(__instance); }
            finally { _inP2 = false; }
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(BoundaryEnforcer), "Update")]
        private static Exception UpdateFinalizer(Exception __exception, bool __state)
        {
            if (__state) CoopContext.Exit();
            return __exception;
        }
    }
}
