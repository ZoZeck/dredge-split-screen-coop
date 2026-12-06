using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Лодки сталкиваются друг с другом (замечание владельца 2026-12-06).
    ///
    /// В матрице физики игры слой Player не сталкивается сам с собой — в
    /// одиночной игре лодка одна. Обе лодки на этом слое, поэтому проходили
    /// друг сквозь друга. На время коопа столкновение Player–Player включается
    /// (других коллайдеров на этом слое в мире нет — проверено командой
    /// автотеста boatcolliders). Урон обеим даёт сама игра: PlayerCollider каждой
    /// лодки получает OnCollisionEnter и записывает повреждение в трюм своей
    /// лодки (CoopHits/владельцы), с её же неуязвимостью после удара.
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
        /// Каждый кадр: пока хотя бы одна лодка у причала или причаливает, лодки
        /// друг с другом не сталкиваются — места у причалов стоят в 4–5 м, и
        /// пришвартованные лодки задевали бы друг друга (и получали урон).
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
