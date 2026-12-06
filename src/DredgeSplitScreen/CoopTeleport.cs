using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Телепорт (умение «manifest» к острову Коллекционера и якорь телепорта)
    /// переносит только лодку того, кто его применил (решение владельца
    /// 2026-12-07). Это даёт сама игра: умение срабатывает в контексте своего
    /// игрока, PlayerTeleport и его корутина — компоненты своей лодки
    /// (CoopOwnership), камера телепорта — своя.
    ///
    /// Здесь — только точка прибытия: у умения она одна на всех (метка на
    /// острове), и второй игрок появлялся внутри лодки напарника — лодки
    /// сталкивались и получали урон. Если напарник ближе MinGap к точке
    /// прибытия, лодка ставится рядом на свободную воду.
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
            // от точки прибытия до места — по воде, не через берег
            var a = new Vector3(from.x, water + 1.5f, from.z); var b = new Vector3(p.x, water + 1.5f, p.z);
            foreach (var hit in Physics.RaycastAll(a, (b - a).normalized, Vector3.Distance(a, b), ~0, QueryTriggerInteraction.Ignore))
                if (!Physics.GetIgnoreLayerCollision(boatLayer, hit.collider.gameObject.layer) && !Ours(hit.collider, me, mate)) return true;
            return false;
        }
    }
}
