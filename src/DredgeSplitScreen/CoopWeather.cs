using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Weather is one for the whole world (project owner's decision, 2026-12-06): near each other
    /// both always have the same; if the world weather (e.g. snow) is impossible in a
    /// player's zone, that player doesn't get it.
    ///
    /// In the game WeatherController picks weather by time, and if it can't
    /// exist in the player's zone (WeatherData.permittedZones), picks another. Rain is
    /// particles on FollowCamera (follows P1's camera), snow and lightning are on
    /// FollowPlayer (follows P1's boat); clouds, aurora, foam are global shader
    /// parameters.
    ///
    /// Here:
    ///  - the world weather changes because of the zone only if it is impossible for
    ///    both players;
    ///  - P2 has its own copies of the rain and snow particles that follow P2's camera and
    ///    boat; the originals are seen only by P1's camera, the copies only by P2's camera
    ///    (player camera layers); the copies' settings are taken from the originals every frame;
    ///  - a player in whose zone the weather is impossible gets no particles, and clouds,
    ///    aurora and foam in that player's half are those of the fallback weather (_fallbackWeather).
    /// </summary>
    [HarmonyPatch]
    internal static class CoopWeather
    {
        private static WeatherController _wc;
        private static readonly List<(ParticleSystem orig, ParticleSystem copy, Transform origRoot, Transform copyRoot, bool followsCamera)> Pairs =
            new List<(ParticleSystem, ParticleSystem, Transform, Transform, bool)>();
        public static readonly bool[] Permitted = { true, true };

        private static readonly AccessTools.FieldRef<WeatherController, WeatherData> Current =
            AccessTools.FieldRefAccess<WeatherController, WeatherData>("currentWeatherData");
        private static readonly AccessTools.FieldRef<WeatherController, WeatherData> Fallback =
            AccessTools.FieldRefAccess<WeatherController, WeatherData>("_fallbackWeather");

        private static readonly int Cloudiness = Shader.PropertyToID("_Cloudiness");
        private static readonly int CloudDarkness = Shader.PropertyToID("_CloudDarkness");
        private static readonly int Aurora = Shader.PropertyToID("_AuroraAmount");
        private static readonly int Foam = Shader.PropertyToID("_FoamAmount");

        private static bool _hooked;

        public static void Setup()
        {
            Teardown();
            _wc = Object.FindObjectOfType<WeatherController>();
            if (_wc == null) { WinchCore.Log.Warn("[SplitScreen] weather: no WeatherController"); return; }
            int l1 = CoopBoat.VcamLayer(Seat.P1), l2 = CoopBoat.VcamLayer(Seat.P2);
            foreach (var (field, followsCamera) in new[] { ("rainParticles", true), ("snowParticles", false) })
            {
                var orig = AccessTools.Field(typeof(WeatherController), field).GetValue(_wc) as ParticleSystem;
                if (orig == null) continue;
                var origRoot = orig.transform.parent != null ? orig.transform.parent : orig.transform;
                var copyGo = Object.Instantiate(orig.gameObject, origRoot.position, orig.transform.rotation);
                copyGo.name = orig.name + "_P2";
                var copyRoot = new GameObject(origRoot.name + "_P2").transform;
                copyRoot.SetPositionAndRotation(origRoot.position, origRoot.rotation);
                copyGo.transform.SetParent(copyRoot, true);
                copyGo.transform.localPosition = orig.transform.localPosition;
                copyGo.transform.localRotation = orig.transform.localRotation;
                if (l1 >= 0) SetLayer(orig.gameObject, l1);
                if (l2 >= 0) SetLayer(copyGo, l2);
                Pairs.Add((orig, copyGo.GetComponent<ParticleSystem>(), origRoot, copyRoot, followsCamera));
            }
            if (!_hooked) { RenderPipelineManager.beginCameraRendering += OnBeginCamera; _hooked = true; }
            WinchCore.Log.Info($"[SplitScreen] weather: {Pairs.Count} particle systems copied for P2 (layers P1={l1} P2={l2})");
        }

        public static void Teardown()
        {
            if (_hooked) { RenderPipelineManager.beginCameraRendering -= OnBeginCamera; _hooked = false; }
            foreach (var p in Pairs) if (p.copyRoot != null) Object.Destroy(p.copyRoot.gameObject);
            Pairs.Clear();
            Permitted[0] = Permitted[1] = true;
        }

        private static void SetLayer(GameObject go, int layer)
        {
            foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
        }

        private static bool PermittedFor(Seat seat, WeatherData w)
        {
            if (w == null) return true;
            var boat = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
            var det = boat == null ? null : boat.PlayerZoneDetector;
            return det == null || w.permittedZones.HasFlag(det.GetCurrentZone());
        }

        /// <summary>World weather stays while it is possible for at least one player.</summary>
        [HarmonyPostfix, HarmonyPatch(typeof(WeatherController), "CanCurrentWeatherExistInCurrentZone")]
        private static void CanExistPostfix(WeatherController __instance, ref bool __result)
        {
            if (!CoopBoat.IsActive) return;
            var w = Current(__instance);
            __result = CoopRules.WorldWeatherMayStay(PermittedFor(Seat.P1, w), PermittedFor(Seat.P2, w));
        }

        /// <summary>After the game's weather: P2's particle copies, per-player zone restriction.</summary>
        [HarmonyPostfix, HarmonyPatch(typeof(WeatherController), "Update")]
        private static void UpdatePostfix(WeatherController __instance)
        {
            if (!CoopBoat.IsActive || __instance != _wc) return;
            var w = Current(__instance);
            Permitted[0] = PermittedFor(Seat.P1, w);
            Permitted[1] = PermittedFor(Seat.P2, w);

            foreach (var p in Pairs)
            {
                if (p.orig == null || p.copy == null) continue;
                // The copy's root is offset the same way P2's target is offset from P1's target.
                Transform t1 = p.followsCamera ? (CoopBoat.Cam1 != null ? CoopBoat.Cam1.transform : null) : CoopBoat.Primary?.transform;
                Transform t2 = p.followsCamera ? (CoopBoat.Cam2 != null ? CoopBoat.Cam2.transform : null) : CoopBoat.Secondary?.transform;
                if (t1 != null && t2 != null)
                    p.copyRoot.SetPositionAndRotation(p.origRoot.position + (t2.position - t1.position), p.origRoot.rotation);

                var oe = p.orig.emission; var ce = p.copy.emission;
                var om = p.orig.main; var cm = p.copy.main;
                var rate = oe.rateOverTime;
                cm.simulationSpeed = om.simulationSpeed;
                cm.startSizeY = om.startSizeY;
                ce.rateOverTime = Permitted[1] ? rate : new ParticleSystem.MinMaxCurve(0f);
                if (!Permitted[0]) oe.rateOverTime = new ParticleSystem.MinMaxCurve(0f);
                if (p.orig.isPlaying && !p.copy.isPlaying) p.copy.Play();
            }
        }

        private static void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
        {
            if (!CoopBoat.IsActive || _wc == null) return;
            Seat seat;
            if (cam == CoopBoat.Cam1) seat = Seat.P1;
            else if (cam == CoopBoat.Cam2) seat = Seat.P2;
            else return;
            float cloud, dark, aurora, foam;
            if (Permitted[(int)seat])
            {
                cloud = (float)CloudField.GetValue(_wc); dark = (float)DarkField.GetValue(_wc);
                aurora = (float)AuroraField.GetValue(_wc); foam = (float)FoamField.GetValue(_wc);
            }
            else
            {
                var fb = Fallback(_wc)?.Parameters;
                if (fb == null) return;
                cloud = fb.cloudiness; dark = fb.cloudDarkness; aurora = fb.auroraAmount; foam = fb.foamAmount;
            }
            Shader.SetGlobalFloat(Cloudiness, cloud);
            Shader.SetGlobalFloat(CloudDarkness, dark);
            Shader.SetGlobalFloat(Aurora, aurora);
            Shader.SetGlobalFloat(Foam, foam);
        }

        private static readonly System.Reflection.FieldInfo CloudField = AccessTools.Field(typeof(WeatherController), "_cloudiness");
        private static readonly System.Reflection.FieldInfo DarkField = AccessTools.Field(typeof(WeatherController), "_cloudDarkness");
        private static readonly System.Reflection.FieldInfo AuroraField = AccessTools.Field(typeof(WeatherController), "_auroraAmount");
        private static readonly System.Reflection.FieldInfo FoamField = AccessTools.Field(typeof(WeatherController), "_foamAmount");

        /// <summary>For tests: current particle counts of the original and of P2's copy.</summary>
        public static (int p1, int p2) ParticleCounts()
        {
            int a = 0, b = 0;
            foreach (var p in Pairs) { if (p.orig != null) a += p.orig.particleCount; if (p.copy != null) b += p.copy.particleCount; }
            return (a, b);
        }
    }
}
