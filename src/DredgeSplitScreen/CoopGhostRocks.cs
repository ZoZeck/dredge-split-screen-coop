using HarmonyLib;
using UnityEngine;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Камни-призраки — общие для двоих (решение владельца 2026-12-06).
    ///
    /// В одиночной игре камень (GhostRockManager.UpdateRock) нужен, когда
    /// паника игрока ниже порога камня, ночь и лодка не дальше
    /// maxDistanceThreshold. Появляется камень только если лодка не ближе
    /// minDistanceThreshold — так он не возникает на глазах. Исчезает, когда
    /// больше не нужен и его не видит ни одна камера (Renderer.isVisible).
    ///
    /// В коопе то же самое с учётом двоих:
    ///  - камень нужен, если он нужен хотя бы одному (по его панике и
    ///    расстоянию) — и тогда он есть у обоих, это один объект мира;
    ///  - появляется, только если обе лодки не ближе minDistanceThreshold —
    ///    ни у кого не возникает на глазах;
    ///  - исчезает, когда не нужен никому и не виден ни одной из двух камер.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopGhostRocks
    {
        private static readonly AccessTools.FieldRef<GhostRockManager, GhostRockConfig> Config =
            AccessTools.FieldRefAccess<GhostRockManager, GhostRockConfig>("ghostRockConfig");
        private static readonly System.Reflection.MethodInfo SetShowing =
            AccessTools.PropertySetter(typeof(GhostRock), "IsShowing");

        [HarmonyPrefix, HarmonyPatch(typeof(GhostRockManager), "UpdateRock")]
        private static bool UpdateRockPrefix(GhostRockManager __instance, GhostRock __0)
        {
            var p1 = CoopBoat.Primary; var p2 = CoopBoat.Secondary;
            if (!CoopBoat.IsActive || p1 == null || p2 == null || __0 == null) return true;
            var cfg = Config(__instance);
            if (cfg == null) return true;

            float time = GameManager.Instance.Time.Time;
            bool night = !(time < cfg.spawnStartTime && time > cfg.spawnEndTime);
            bool showing = __0.IsShowing;
            var pos = __0.transform.position;
            float d1 = Vector3.Distance(pos, p1.transform.position);
            float d2 = Vector3.Distance(pos, p2.transform.position);

            var action = CoopRules.GhostRock(showing, night, Sanity(p1), Sanity(p2), __0.SanityThreshold,
                                             d1, d2, cfg.minDistanceThreshold, cfg.maxDistanceThreshold,
                                             showing && __0.RockRenderer.isVisible);
            if (action == CoopRules.RockAction.Show)
            {
                __0.RockMeshObject.SetActive(true);
                SetShowing.Invoke(__0, new object[] { true });
                ClosestAppear = Mathf.Min(ClosestAppear, Mathf.Min(d1, d2));
                Appeared++;
            }
            else if (action == CoopRules.RockAction.Hide)
            {
                __0.RockMeshObject.SetActive(false);
                SetShowing.Invoke(__0, new object[] { false });
            }
            return false;
        }

        private static float Sanity(Player p) => p.Sanity != null ? p.Sanity.CurrentSanity : 1f;

        /// <summary>Для тестов: сколько камней появилось и как близко к ближайшей лодке.</summary>
        public static int Appeared;
        public static float ClosestAppear = float.MaxValue;

        public static float MinDistance(GhostRockManager m) => Config(m)?.minDistanceThreshold ?? 0f;

        /// <summary>Для тестов: сколько камней сейчас показано и ближайший к лодке.</summary>
        public static (int shown, float nearestToP1, float nearestToP2) Stats()
        {
            int n = 0; float n1 = float.MaxValue, n2 = float.MaxValue;
            foreach (var r in Object.FindObjectsOfType<GhostRock>())
            {
                if (!r.IsShowing) continue;
                n++;
                if (CoopBoat.Primary != null) n1 = Mathf.Min(n1, Vector3.Distance(r.transform.position, CoopBoat.Primary.transform.position));
                if (CoopBoat.Secondary != null) n2 = Mathf.Min(n2, Vector3.Distance(r.transform.position, CoopBoat.Secondary.transform.position));
            }
            return (n, n1, n2);
        }
    }
}
