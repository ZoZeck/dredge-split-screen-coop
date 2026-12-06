using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Погода одна на мир (решение владельца 2026-12-06): рядом у двоих всегда
    /// одинаковая; если мировая погода (например, снег) невозможна в зоне
    /// игрока, у этого игрока её нет.
    ///
    /// В игре WeatherController выбирает погоду по времени, а если она не может
    /// быть в зоне игрока (WeatherData.permittedZones), выбирает другую. Дождь —
    /// частицы на FollowCamera (следует за камерой P1), снег и молнии — на
    /// FollowPlayer (за лодкой P1); облака, сияние, пена — глобальные параметры
    /// шейдеров.
    ///
    /// Здесь:
    ///  - мировая погода меняется из-за зоны, только если она невозможна ни у
    ///    одного из двоих;
    ///  - у P2 свои копии частиц дождя и снега, которые идут за его камерой и
    ///    лодкой; оригиналы видит только камера P1, копии — только камера P2
    ///    (слои камер игроков); настройки копий каждый кадр берутся с оригиналов;
    ///  - игрок, в чьей зоне погода невозможна, не получает частиц, а облака,
    ///    сияние и пена в его половине — как у запасной погоды (_fallbackWeather).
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

        /// <summary>Мировая погода остаётся, пока она возможна хотя бы у одного.</summary>
        [HarmonyPostfix, HarmonyPatch(typeof(WeatherController), "CanCurrentWeatherExistInCurrentZone")]
        private static void CanExistPostfix(WeatherController __instance, ref bool __result)
        {
            if (!CoopBoat.IsActive) return;
            var w = Current(__instance);
            __result = CoopRules.WorldWeatherMayStay(PermittedFor(Seat.P1, w), PermittedFor(Seat.P2, w));
        }

        /// <summary>После погоды игры: копии частиц за P2, запрет по зоне каждого.</summary>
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
                // Корень копии сдвинут так же, как цель P2 относительно цели P1.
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

        /// <summary>Для тестов: частиц сейчас у оригинала и у копии P2.</summary>
        public static (int p1, int p2) ParticleCounts()
        {
            int a = 0, b = 0;
            foreach (var p in Pairs) { if (p.orig != null) a += p.orig.particleCount; if (p.copy != null) b += p.copy.particleCount; }
            return (a, b);
        }
    }
}
