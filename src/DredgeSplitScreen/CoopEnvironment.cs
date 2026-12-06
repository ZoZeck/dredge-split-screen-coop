using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Океан, туман, цвет воды и эффект паники — по лодке каждой половины
    /// (решение владельца 2026-12-06).
    ///
    /// FogController, WaterController, SanityChromaticAberration и OceanMover
    /// каждый кадр считают своё по GameManager.Player и пишут в общее состояние
    /// отрисовки: глобальные параметры шейдеров, RenderSettings.fogColor,
    /// профиль постобработки, положение плоскости океана. Их расчёт не копит
    /// состояние между кадрами — это функция от места лодки, времени и паники.
    ///
    /// Поэтому перед отрисовкой камеры каждой половины (beginCameraRendering
    /// URP, до обновления объёмов постобработки) их Update повторяется от имени
    /// игрока этой камеры. Каждая половина рисуется со своим туманом, водой,
    /// паникой и океаном под своей лодкой.
    /// </summary>
    internal static class CoopEnvironment
    {
        private static readonly List<(MonoBehaviour comp, Action<MonoBehaviour> run)> Controllers =
            new List<(MonoBehaviour, Action<MonoBehaviour>)>();
        private static readonly Dictionary<int, Seat?> CameraSeat = new Dictionary<int, Seat?>();
        private static bool _hooked;

        // Для тестов: что получила камера каждой половины в последний кадр.
        public static readonly Vector3[] LastOcean = new Vector3[2];
        public static readonly float[] LastAberration = new float[2];
        public static readonly Color[] LastFogColor = new Color[2];
        public static readonly float[] LastFogDensity = new float[2];
        public static readonly float[] LastFogHeight = new float[2];
        private static readonly int FogDensityId = Shader.PropertyToID("_FogDensity");
        private static readonly int FogHeightId = Shader.PropertyToID("_FogHeight");
        public static readonly int[] Renders = new int[2];

        private static readonly string[] TypeNames =
            { "OceanMover", "FogController", "WaterController", "SanityChromaticAberration" };

        public static void Setup()
        {
            Controllers.Clear();
            CameraSeat.Clear();
            foreach (var name in TypeNames)
            {
                var t = AccessTools.TypeByName(name);
                var m = t == null ? null : AccessTools.Method(t, "Update");
                if (m == null) { WinchCore.Log.Warn($"[SplitScreen] environment: no {name}.Update"); continue; }
                foreach (var o in UnityEngine.Object.FindObjectsOfType(t))
                {
                    var mb = (MonoBehaviour)o;
                    Controllers.Add((mb, x => m.Invoke(x, null)));
                }
            }
            if (!_hooked) { RenderPipelineManager.beginCameraRendering += OnBeginCamera; _hooked = true; }
            WinchCore.Log.Info($"[SplitScreen] environment: {Controllers.Count} controllers per camera");
        }

        public static void Teardown()
        {
            if (_hooked) { RenderPipelineManager.beginCameraRendering -= OnBeginCamera; _hooked = false; }
            Controllers.Clear();
            CameraSeat.Clear();
        }

        private static Seat? SeatOf(Camera cam)
        {
            int id = cam.GetInstanceID();
            if (CameraSeat.TryGetValue(id, out var s)) return s;
            Seat? seat = null;
            var p1 = CoopBoat.PrimaryCamera; var p2 = CoopBoat.SecondaryCamera;
            if (p2 != null && (cam.transform.IsChildOf(p2.transform) || p2.transform.IsChildOf(cam.transform))) seat = Seat.P2;
            else if (p1 != null && (cam.transform.IsChildOf(p1.transform) || p1.transform.IsChildOf(cam.transform))) seat = Seat.P1;
            else if (cam.cameraType == CameraType.Game) seat = CoopContext.OwnerOf(cam);
            CameraSeat[id] = seat;
            WinchCore.Log.Info($"[SplitScreen] environment: camera {cam.name} -> {(seat.HasValue ? seat.Value.ToString() : "none")}");
            return seat;
        }

        public static long Ticks;

        private static void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try { OnBeginCameraCore(cam); }
            finally { Ticks += System.Diagnostics.Stopwatch.GetTimestamp() - t0; }
        }

        private static void OnBeginCameraCore(Camera cam)
        {
            if (!CoopBoat.IsActive || cam == null || Controllers.Count == 0) return;
            var seat = SeatOf(cam);
            if (!seat.HasValue) return;
            int i = seat.Value == Seat.P2 ? 1 : 0;
            using (CoopContext.As(seat.Value))
            {
                foreach (var (comp, run) in Controllers)
                {
                    if (comp == null || !comp.isActiveAndEnabled) continue;
                    // OceanMover запоминает лодку и камеру один раз (P1) — подставляем свои.
                    if (comp.GetType().Name == "OceanMover") AimOcean(comp, seat.Value, cam);
                    try { run(comp); }
                    catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] environment: {comp.GetType().Name}: {e.InnerException?.Message ?? e.Message}"); }
                    if (comp.GetType().Name == "OceanMover") LastOcean[i] = comp.transform.position;
                }
            }
            AimFogCenter(seat.Value);
            LastFogColor[i] = RenderSettings.fogColor;
            LastFogDensity[i] = Shader.GetGlobalFloat(FogDensityId);
            LastFogHeight[i] = Shader.GetGlobalFloat(FogHeightId);
            var ca = FindAberration();
            LastAberration[i] = ca == null ? -1f : ca.intensity.value;
            Renders[i]++;
        }

        // Ночной туман расчищается вокруг одной глобальной точки _FogCenter.
        // Её каждый кадр ставит TimeController.Update по GameManager.Player
        // (RealPlayerProxy) — то есть по P1: у P2 его лодка ночью тонула в тумане.
        // Перед каждой половиной ставим точку по её лодке.
        private static readonly int FogCenter = Shader.PropertyToID("_FogCenter");
        public static readonly Vector3[] LastFogCenter = new Vector3[2];

        private static void AimFogCenter(Seat seat)
        {
            var boat = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
            if (boat == null) return;
            var p = boat.transform.position;
            Shader.SetGlobalVector(FogCenter, new Vector4(p.x, p.y, p.z, 0f));
            LastFogCenter[seat == Seat.P2 ? 1 : 0] = p;
        }

        private static void AimOcean(MonoBehaviour ocean, Seat seat, Camera cam)
        {
            var boat = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
            var t = ocean.GetType();
            if (boat != null) AccessTools.Field(t, "playerRef").SetValue(ocean, boat.transform);
            AccessTools.Field(t, "cameraRef").SetValue(ocean, cam.transform);
        }

        private static UnityEngine.Rendering.Universal.ChromaticAberration _ca;
        private static UnityEngine.Rendering.Universal.ChromaticAberration FindAberration()
        {
            if (_ca != null) return _ca;
            foreach (var (comp, _) in Controllers)
                if (comp != null && comp.GetType().Name == "SanityChromaticAberration")
                    _ca = AccessTools.Field(comp.GetType(), "chromaticAberration").GetValue(comp) as UnityEngine.Rendering.Universal.ChromaticAberration;
            return _ca;
        }
    }
}
