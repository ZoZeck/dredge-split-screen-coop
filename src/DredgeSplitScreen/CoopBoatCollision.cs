using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Boats collide with each other (reported by the project owner (2026-12-06)).
    ///
    /// In the game's physics matrix the Player layer doesn't collide with itself:
    /// single-player has only one boat. Both boats are on this layer, so they
    /// passed through each other. During co-op Player-Player collision is enabled
    /// (there are no other colliders on this layer in the world, checked with the
    /// boatcolliders autotest command). The game itself damages both: each boat's
    /// PlayerCollider gets OnCollisionEnter and writes the damage into its own
    /// boat's hold (CoopHits/owners), with that boat's own post-hit invulnerability.
    /// </summary>
    internal static class CoopBoatCollision
    {
        private static int _layer = -1;
        private static bool? _wasIgnored;

        public static void Setup()
        {
            _layer = LayerMask.NameToLayer("Player");
            if (_layer < 0) { WinchCore.Log.Warn("[SplitScreen] boat collision: no Player layer"); return; }
            _wasIgnored = Physics.GetIgnoreLayerCollision(_layer, _layer);
            Physics.IgnoreLayerCollision(_layer, _layer, false);
            WinchCore.Log.Info($"[SplitScreen] boat collision: Player-Player on (was ignored={_wasIgnored})");
        }

        private static bool _pairIgnored;

        /// <summary>
        /// Every frame: while at least one boat is docked or docking, the boats
        /// don't collide with each other: dock slots are 4-5 m apart, and moored
        /// boats would hit each other (and take damage).
        /// </summary>
        public static void Tick()
        {
            var a = CoopBoat.Primary; var b = CoopBoat.Secondary;
            if (a == null || b == null || _layer < 0) return;
            bool ignore = Docking(a) || Docking(b);
            if (ignore == _pairIgnored) return;
            foreach (var c1 in a.GetComponentsInChildren<Collider>(true))
                foreach (var c2 in b.GetComponentsInChildren<Collider>(true))
                    if (!c1.isTrigger && !c2.isTrigger) Physics.IgnoreCollision(c1, c2, ignore);
            _pairIgnored = ignore;
            WinchCore.Log.Info($"[SplitScreen] boat collision: boats {(ignore ? "pass through (docked)" : "collide")}");
        }

        private static bool Docking(Player p)
        {
            if (p.IsDocked) return true;
            var h = p.GetComponentInChildren<DockPOIHandler>(true);
            return h != null && (bool)HarmonyLib.AccessTools.Field(typeof(DockPOIHandler), "isDockingInProgress").GetValue(h);
        }

        public static void Teardown()
        {
            _pairIgnored = false;
            if (_layer >= 0 && _wasIgnored.HasValue) Physics.IgnoreLayerCollision(_layer, _layer, _wasIgnored.Value);
            _wasIgnored = null;
        }
    }
}
