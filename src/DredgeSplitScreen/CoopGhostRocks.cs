using HarmonyLib;
using UnityEngine;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Ghost rocks are shared by both players (project owner's decision (2026-12-06)).
    ///
    /// In single-player a rock (GhostRockManager.UpdateRock) is needed when the
    /// player's panic is below the rock's threshold, it is night and the boat is
    /// within maxDistanceThreshold. A rock appears only if the boat is no closer
    /// than minDistanceThreshold, so it never pops up in view. It disappears when
    /// no longer needed and no camera sees it (Renderer.isVisible).
    ///
    /// In co-op the same, accounting for two players:
    ///  - a rock is needed if at least one player needs it (by their panic and
    ///    distance), and then both have it, since it's a single world object;
    ///  - it appears only if both boats are no closer than minDistanceThreshold,
    ///    so it pops up in view for nobody;
    ///  - it disappears when nobody needs it and neither of the two cameras sees it.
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

        /// <summary>For tests: how many rocks appeared and how close to the nearest boat.</summary>
        public static int Appeared;
        public static float ClosestAppear = float.MaxValue;

        public static float MinDistance(GhostRockManager m) => Config(m)?.minDistanceThreshold ?? 0f;

        /// <summary>For tests: how many rocks are shown now and the nearest one to each boat.</summary>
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
