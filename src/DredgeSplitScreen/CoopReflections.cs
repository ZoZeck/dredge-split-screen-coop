using HarmonyLib;
using UnityEngine;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Seam down the middle of each half on the water (reported by the project owner, 2026-12-06).
    ///
    /// PlanarReflections (water reflections, from URP Boat Attack) renders the
    /// reflection with a separate camera into a texture before each camera and
    /// hands it to the water shader. It sets up the reflection camera with
    /// Camera.CopyFrom(player camera) — which also copies the half-screen rect
    /// (0,0,½,1 or ½,0,½,1). The reflection filled only half the texture, while
    /// the water reads the whole texture in its half's coordinates — so a seam
    /// appeared mid-half and light and reflections didn't line up.
    ///
    /// Here, after setup, the reflection camera gets the full frame back: the
    /// texture is already created at the half's size (GetDescriptor takes the
    /// player camera's pixelWidth), so the proportions match.
    /// </summary>
    [HarmonyPatch(typeof(PlanarReflections), "UpdateReflectionCamera")]
    internal static class CoopReflections
    {
        // The game's field is static: one reflection camera shared by all.
        private static readonly AccessTools.FieldRef<Camera> ReflectionCamera =
            AccessTools.StaticFieldRefAccess<Camera>(AccessTools.Field(typeof(PlanarReflections), "_reflectionCamera"));

        public static Rect LastRect;
        /// <summary>Test: turn the fix off to compare.</summary>
        public static bool Enabled = true;

        private static void Postfix(PlanarReflections __instance)
        {
            var cam = ReflectionCamera();
            if (cam == null || !Enabled) return;
            if (cam.rect != new Rect(0f, 0f, 1f, 1f)) cam.rect = new Rect(0f, 0f, 1f, 1f);
            LastRect = cam.rect;
        }
    }
}
