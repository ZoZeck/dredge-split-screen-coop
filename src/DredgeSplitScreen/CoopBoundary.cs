using System;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// The world edge holds both boats (project owner's decision, 2026-12-06).
    ///
    /// In the game the edge is not a wall: past the soft radius a warning is shown,
    /// past the hard one the Leviathan appears and attacks (a world event). The
    /// BoundaryEnforcer check only looked at P1. Now its state is split per
    /// seat, Update runs for each player, the warning is shown
    /// in each player's own half, and the Leviathan comes through the world events of the player
    /// who sailed out (CoopWorldEvents).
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

            CoopFields.AddValueField<BoundaryEnforcer, bool>("BE.hasSpawnedLeviathan", () => _be, "hasSpawnedLeviathan", () => false);
            CoopFields.AddValueField<BoundaryEnforcer, bool>("BE.teleportInProgress", () => _be, "teleportInProgress", () => false);
            CoopFields.AddValueField<BoundaryEnforcer, float>("BE.teleportCastTime", () => _be, "teleportCastTime", () => 0f);
            CoopFields.AddValueField<BoundaryEnforcer, float>("BE.timeOfLastCheck", () => _be, "timeOfLastCheck", () => 0f);

            var w1 = Warning(_be);
            var w2 = w1 == null ? null : CoopUi.MapObject(w1) as GameObject;
            if (w2 != null)
                CoopFields.AddField<BoundaryEnforcer, GameObject>("BE.outOfBoundsWarning", () => _be, "outOfBoundsWarning", () => w2);
            WinchCore.Log.Info($"[SplitScreen] boundary: per-seat; warning P1={(w1 == null ? "none" : w1.name)} P2 copy={(w2 != null)}");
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
