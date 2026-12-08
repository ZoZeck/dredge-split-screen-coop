using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Glowing "lore" rocks (project owner's decision, 2026-12-06: near — for
    /// both, apart — each their own).
    ///
    /// In the game LoreRockManager.Update turns on the glow (a shared material,
    /// _GlowStrength) when the player's panic is below the threshold, and ramps it up smoothly.
    /// It looked only at P1. Here the glow strength is computed for each
    /// player from their own panic, and if the boats are near (CoopWorldEvents.NearDistance),
    /// the rocks glow for both if they should glow for at least one. Before
    /// each half is rendered, the material gets that half's player's strength.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopLoreRocks
    {
        private static LoreRockManager _mgr;
        private static readonly float[] Strength = new float[2];
        private static float _pulse;
        private static bool _hooked;
        private static readonly int Glow = Shader.PropertyToID("_GlowStrength");

        private static readonly AccessTools.FieldRef<LoreRockManager, Material> Mat = AccessTools.FieldRefAccess<LoreRockManager, Material>("material");
        private static readonly AccessTools.FieldRef<LoreRockManager, float> Threshold = AccessTools.FieldRefAccess<LoreRockManager, float>("sanityThreshold");
        private static readonly AccessTools.FieldRef<LoreRockManager, float> MaxStrength = AccessTools.FieldRefAccess<LoreRockManager, float>("maxStrength");
        private static readonly AccessTools.FieldRef<LoreRockManager, float> Period = AccessTools.FieldRefAccess<LoreRockManager, float>("pulsePeriod");
        private static readonly AccessTools.FieldRef<LoreRockManager, AnimationCurve> Curve = AccessTools.FieldRefAccess<LoreRockManager, AnimationCurve>("pulseCurve");
        private static readonly AccessTools.FieldRef<LoreRockManager, float> CurrentStrength = AccessTools.FieldRefAccess<LoreRockManager, float>("currentStrength");

        public static void Setup()
        {
            _mgr = Object.FindObjectOfType<LoreRockManager>();
            if (_mgr != null) Strength[0] = Strength[1] = CurrentStrength(_mgr);
            if (!_hooked) { RenderPipelineManager.beginCameraRendering += OnBeginCamera; _hooked = true; }
        }

        public static void Teardown()
        {
            if (_hooked) { RenderPipelineManager.beginCameraRendering -= OnBeginCamera; _hooked = false; }
            _mgr = null;
        }

        public static float StrengthOf(Seat seat) => Strength[(int)seat];

        [HarmonyPostfix, HarmonyPatch(typeof(LoreRockManager), "Update")]
        private static void UpdatePostfix(LoreRockManager __instance)
        {
            if (!CoopBoat.IsActive || __instance != _mgr) return;
            var p1 = CoopBoat.Primary; var p2 = CoopBoat.Secondary;
            if (p1 == null || p2 == null || p1.Sanity == null || p2.Sanity == null) return;
            float th = Threshold(__instance);
            var (want1, want2) = CoopRules.LoreGlow(p1.Sanity.CurrentSanity < th, p2.Sanity.CurrentSanity < th, CoopWorldEvents.BoatsNear());
            float dt = Time.deltaTime;
            Strength[0] = Mathf.Lerp(Strength[0], want1 ? 1f : 0f, dt);
            Strength[1] = Mathf.Lerp(Strength[1], want2 ? 1f : 0f, dt);
            float period = Period(__instance);
            _pulse = Curve(__instance).Evaluate(Mathf.InverseLerp(0f, period, Mathf.PingPong(Time.time, period)));
        }

        private static void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
        {
            if (!CoopBoat.IsActive || _mgr == null) return;
            Seat seat;
            if (cam == CoopBoat.Cam1) seat = Seat.P1;
            else if (cam == CoopBoat.Cam2) seat = Seat.P2;
            else return;
            var m = Mat(_mgr);
            if (m != null) m.SetFloat(Glow, MaxStrength(_mgr) * Strength[(int)seat] * _pulse);
        }
    }
}
