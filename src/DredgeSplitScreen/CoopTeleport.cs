using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Teleport (the "manifest" ability to the Collector's island, and the teleport anchor)
    /// moves only the boat of whoever used it (project owner's decision,
    /// 2026-12-07). The game itself provides this: the ability fires in its own
    /// player's context, PlayerTeleport and its coroutine are components of that player's boat
    /// (CoopOwnership), and the teleport camera is that player's own.
    ///
    /// Only the arrival point is handled here: the ability has one for everyone (a marker on
    /// the island), so the second player would appear inside the partner's boat and the boats
    /// would collide and take damage. If the partner is closer than MinGap to the arrival
    /// point, the boat is placed nearby on open water.
    /// </summary>
    internal static class CoopTeleport
    {
        public const float MinGap = 12f;
        public static Vector3? LastShift;

        [HarmonyPatch(typeof(PlayerTeleport), nameof(PlayerTeleport.Teleport))]
        private static class TeleportPatch
        {
            private static void Prefix(PlayerTeleport __instance, ref Vector3 __0)
            {
                LastShift = null;
                if (!CoopBoat.IsActive || CoopBoat.Primary == null || CoopBoat.Secondary == null) return;
                var me = CoopContext.OwnerOf(__instance) == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
                var mate = me == CoopBoat.Primary ? CoopBoat.Secondary : CoopBoat.Primary;
                var target = __0;
                var mp = mate.transform.position;
                if (!CoopRules.TeleportNeedsShift(target.x, target.z, mp.x, mp.z, MinGap)) return;

                var free = FindFree(target, me, mate);
                if (free == null)
                {
                    WinchCore.Log.Warn($"[SplitScreen] teleport: partner at arrival ({target.x:F0},{target.z:F0}), no free water nearby — arriving as is");
                    return;
                }
                __0 = free.Value;
                LastShift = free.Value - target;
                WinchCore.Log.Info($"[SplitScreen] teleport {CoopContext.OwnerOf(__instance)}: partner at arrival, moved {LastShift.Value.magnitude:F0} m to ({free.Value.x:F0},{free.Value.z:F0})");
            }
        }

        private static Vector3? FindFree(Vector3 target, Player me, Player mate)
        {
            int boatLayer = me.gameObject.layer;
            var dirs = new[] { Vector3.right, Vector3.left, Vector3.forward, Vector3.back,
                               new Vector3(1, 0, 1).normalized, new Vector3(-1, 0, 1).normalized,
                               new Vector3(1, 0, -1).normalized, new Vector3(-1, 0, -1).normalized };
            foreach (float dist in new[] { 15f, 22f, 30f, 40f })
                foreach (var d in dirs)
                {
                    var p = target + d * dist;
                    var mp = mate.transform.position;
                    if (CoopRules.TeleportNeedsShift(p.x, p.z, mp.x, mp.z, MinGap)) continue;
                    if (Blocked(p, target, boatLayer, me, mate)) continue;
                    return p;
                }
            return null;
        }

        private static bool Ours(Collider c, Player me, Player mate) =>
            c.transform.IsChildOf(me.transform.root) || c.transform.IsChildOf(mate.transform.root);

        private static bool Blocked(Vector3 p, Vector3 from, int boatLayer, Player me, Player mate)
        {
            float water = from.y;
            foreach (var c in Physics.OverlapSphere(new Vector3(p.x, water, p.z), 6f, ~0, QueryTriggerInteraction.Ignore))
                if (c != null && !Physics.GetIgnoreLayerCollision(boatLayer, c.gameObject.layer) && !Ours(c, me, mate)) return true;
            foreach (var hit in Physics.RaycastAll(new Vector3(p.x, water + 500f, p.z), Vector3.down, 520f, ~0, QueryTriggerInteraction.Ignore))
                if (hit.point.y > water + 0.3f && !Physics.GetIgnoreLayerCollision(boatLayer, hit.collider.gameObject.layer) && !Ours(hit.collider, me, mate)) return true;
            // from the arrival point to the spot: over water, not across the shore
            var a = new Vector3(from.x, water + 1.5f, from.z); var b = new Vector3(p.x, water + 1.5f, p.z);
            foreach (var hit in Physics.RaycastAll(a, (b - a).normalized, Vector3.Distance(a, b), ~0, QueryTriggerInteraction.Ignore))
                if (!Physics.GetIgnoreLayerCollision(boatLayer, hit.collider.gameObject.layer) && !Ours(hit.collider, me, mate)) return true;
            return false;
        }
    }
}
