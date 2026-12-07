using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Этап 4 (частично): отсечение по обеим лодкам.
    ///
    /// CullingBrain.OnGameLoaded настраивает каждую CullingGroup так:
    ///     group.targetCamera = Camera.main;
    ///     group.SetDistanceReferencePoint(Camera.main.transform);
    /// а дальше:
    ///     QueryAllCullables -> CullingGroup.IsVisible(i)
    ///                       -> CullingGroup.GetDistance(i)
    ///                       -> ProcessCullable(cullable, isVisible, distanceIndex)
    ///                       -> GameObject.SetActive(...)
    ///
    /// Отсюда две беды при сплит-скрине:
    ///   1. IsVisible считается по фрустуму ПЕРВОЙ камеры — стоит первой лодке
    ///      отвернуться, и объекты гаснут у обеих.
    ///   2. Опорная точка расстояния одна, поэтому вторая лодка всегда
    ///      оказывается на краю или за краем дистанционных поясов.
    ///
    /// ВАЖНО, чего делать нельзя: обнулять targetCamera. Без камеры
    /// CullingGroup.IsVisible возвращает false ДЛЯ ВСЕГО — фрустум не против
    /// чего тестировать, — и ProcessCullable гасит весь мир, включая точки лова.
    /// Это ровно тот регресс, что был в прошлой сборке.
    ///
    /// Правильное лечение:
    ///   * targetCamera оставляем как есть, чтобы машинерия CullingGroup жила
    ///     и продолжала слать события;
    ///   * флаг ForceVisible заставляет префикс на ProcessCullable подменять
    ///     isVisible на true, то есть отсечение становится чисто дистанционным;
    ///   * опорная точка — якорь посередине между лодками, а пояса расширяются
    ///     на половину расстояния между ними.
    ///
    /// Расширение корректно: любая лодка отстоит от якоря не более чем на
    /// separation/2, поэтому объект, попавший в пояс k от якоря, гарантированно
    /// не дальше пояса k от каждой из лодок.
    ///
    /// Но запас поясов ограничен (MaxExtra): лодки разошлись на ~800 м — и мир
    /// вокруг обеих гас, вместе с точками лова (замечание 29). Поэтому решающий
    /// пояс считается сам — от ближайшей лодки (DistanceBand); якорь и
    /// расширенные пояса нужны только чтобы CullingGroup продолжала слать события.
    /// </summary>
    internal static class CoopCulling
    {
        private const float RefreshThreshold = 10f;   // метров изменения разноса
        private const float Margin = 5f;              // запас к поясам
        private const float MaxExtra = 120f;          // потолок расширения поясов
        private const float SweepIntervalSec = 0.2f;  // свой проход по Cullable

        private static float _nextSweep;

        private static GameObject _anchor;
        private static readonly Dictionary<object, float[]> OriginalDistances =
            new Dictionary<object, float[]>();
        private static float _appliedSeparation = -1f;
        private static bool _active;

        public static bool IsActive => _active;

        /// <summary>
        /// Пока true, префикс на CullingBrain.ProcessCullable подменяет isVisible
        /// собственным тестом: фрустум первой камеры больше не решает за обоих.
        /// </summary>
        public static bool ForceVisible => _active;

        // --- видимость по двум фрустумам ---------------------------------
        //
        // Глушить фрустум совсем (isVisible = true для всего) корректно, но
        // дорого: мир рисуется целиком вокруг обеих лодок, и при двух камерах
        // это заметно по кадрам. Поэтому тест считается сами, но против ОБЕИХ
        // камер, а не одной.
        //
        // Плоскости пересчитываются раз в кадр: ProcessCullable за один проход
        // QueryAllCullables зовётся столько раз, сколько в сцене Cullable.

        private static readonly Plane[] Planes1 = new Plane[6];
        private static readonly Plane[] Planes2 = new Plane[6];
        private static int _planesFrame = -1;
        // Компилированный доступ: проход идёт по всем Cullable пять раз в секунду.
        private static readonly AccessTools.FieldRef<Cullable, float> Radius =
            AccessTools.FieldRefAccess<Cullable, float>("sphereRadius");
        private static readonly AccessTools.FieldRef<Cullable, Vector3> Offset =
            AccessTools.FieldRefAccess<Cullable, Vector3>("sphereOffset");

        public static bool IsVisibleToEither(Cullable cullable, bool fallback)
        {
            if (!_active || cullable == null) return fallback;

            var cam1 = CoopBoat.Cam1;
            var cam2 = CoopBoat.Cam2;
            if (cam1 == null || cam2 == null) return fallback;

            try
            {
                if (_planesFrame != Time.frameCount)
                {
                    _planesFrame = Time.frameCount;
                    GeometryUtility.CalculateFrustumPlanes(cam1, Planes1);
                    GeometryUtility.CalculateFrustumPlanes(cam2, Planes2);
                }

                float radius = Radius(cullable);
                Vector3 center = cullable.transform.position + Offset(cullable);

                return InFrustum(Planes1, center, radius) || InFrustum(Planes2, center, radius);
            }
            catch
            {
                return true;   // при сомнении лучше показать, чем погасить мир
            }
        }

        private static readonly AccessTools.FieldRef<Cullable, CullingGroupType> GroupType =
            AccessTools.FieldRefAccess<Cullable, CullingGroupType>("cullingGroupType");
        private static readonly AccessTools.FieldRef<CullingBrain, Dictionary<CullingGroupType, float[]>> Bounds =
            AccessTools.FieldRefAccess<CullingBrain, Dictionary<CullingGroupType, float[]>>("boundingDistances");

        /// <summary>Пояс дальности от ближайшей лодки по исходным порогам игры (CoopRules.CullBand).</summary>
        public static int DistanceBand(Cullable cullable, int fallback)
        {
            if (!_active || cullable == null || CoopBoat.Primary == null || CoopBoat.Secondary == null) return fallback;
            try
            {
                var brain = GameManager.Instance?.CullingBrain;
                if (brain == null || !Bounds(brain).TryGetValue(GroupType(cullable), out var bounds) || bounds == null) return fallback;
                Vector3 center = cullable.transform.position + Offset(cullable);
                return CoopRules.CullBand(Vector3.Distance(center, CoopBoat.Primary.transform.position),
                                          Vector3.Distance(center, CoopBoat.Secondary.transform.position),
                                          Radius(cullable), bounds);
            }
            catch { return fallback; }
        }

        private static bool InFrustum(Plane[] planes, Vector3 center, float radius)
        {
            for (int i = 0; i < planes.Length; i++)
                if (planes[i].GetDistanceToPoint(center) < -radius) return false;
            return true;
        }

        public static void Enable()
        {
            var brain = GameManager.Instance?.CullingBrain;
            if (brain == null) { WinchCore.Log.Warn("[SplitScreen] culling: no CullingBrain"); return; }

            var groups = GetGroups(brain);
            if (groups == null || groups.Count == 0)
            {
                WinchCore.Log.Warn("[SplitScreen] culling: no culling groups (game not loaded?)");
                return;
            }

            _anchor = new GameObject("CoopCullingAnchor");
            Object.DontDestroyOnLoad(_anchor);
            if (CoopBoat.Primary != null) _anchor.transform.position = CoopBoat.Primary.transform.position;

            var distances = GetBoundingDistances(brain);

            int n = 0;
            foreach (System.Collections.DictionaryEntry kv in groups)
            {
                var group = kv.Value as CullingGroup;
                if (group == null) continue;
                try
                {
                    // targetCamera НЕ трогаем — см. комментарий к классу.
                    group.SetDistanceReferencePoint(_anchor.transform);

                    if (distances != null && distances.TryGetValue(kv.Key, out var arr) && arr != null)
                        OriginalDistances[group] = (float[])arr.Clone();
                    n++;
                }
                catch (Exception e)
                {
                    WinchCore.Log.Warn($"[SplitScreen] culling: group {kv.Key} failed: {e.Message}");
                }
            }

            _active = true;
            _appliedSeparation = -1f;
            WinchCore.Log.Info(
                $"[SplitScreen] culling: {n} groups re-anchored, frustum test bypassed via ProcessCullable");

            // События CullingGroup приходят только на смену состояния, поэтому
            // всё, что было погашено до включения, надо пересчитать вручную.
            Requery("enable");
        }

        public static void Tick()
        {
            if (!_active || _anchor == null) return;
            if (!CoopBoat.IsActive || CoopBoat.Primary == null || CoopBoat.Secondary == null) return;

            Vector3 a = CoopBoat.Primary.transform.position;
            Vector3 b = CoopBoat.Secondary.transform.position;
            _anchor.transform.position = (a + b) * 0.5f;

            // CullingGroup шлёт события только на смену СВОЕГО состояния, то есть
            // по фрустуму первой камеры. Объект, вышедший из её поля зрения, но
            // оставшийся в поле второй, иначе дождался бы пересчёта только при
            // следующем изменении у первой. Поэтому гоняем свой проход.
            if (Time.unscaledTime >= _nextSweep)
            {
                _nextSweep = Time.unscaledTime + SweepIntervalSec;
                Requery(null);
            }

            float separation = Vector3.Distance(a, b);
            if (_appliedSeparation >= 0f && Mathf.Abs(separation - _appliedSeparation) < RefreshThreshold)
                return;

            _appliedSeparation = separation;
            float extra = Mathf.Min(separation * 0.5f + Margin, MaxExtra);

            foreach (var kv in OriginalDistances)
            {
                var group = kv.Key as CullingGroup;
                if (group == null) continue;
                var scaled = new float[kv.Value.Length];
                for (int i = 0; i < scaled.Length; i++) scaled[i] = kv.Value[i] + extra;
                try { group.SetBoundingDistances(scaled); }
                catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] culling: distances failed: {e.Message}"); }
            }

            WinchCore.Log.Info($"[SplitScreen] culling: separation={separation:F1}, bands widened by {extra:F1}");
            Requery("bands");
        }

        public static void Disable()
        {
            if (!_active) { CleanupAnchor(); return; }

            var brain = GameManager.Instance?.CullingBrain;
            var groups = brain == null ? null : GetGroups(brain);
            var mainCam = Camera.main;

            if (groups != null)
            {
                foreach (System.Collections.DictionaryEntry kv in groups)
                {
                    var group = kv.Value as CullingGroup;
                    if (group == null) continue;
                    try
                    {
                        if (mainCam != null) group.SetDistanceReferencePoint(mainCam.transform);
                        if (OriginalDistances.TryGetValue(group, out var arr) && arr != null)
                            group.SetBoundingDistances(arr);
                    }
                    catch (Exception e)
                    {
                        WinchCore.Log.Warn($"[SplitScreen] culling restore failed: {e.Message}");
                    }
                }
            }

            OriginalDistances.Clear();
            _active = false;
            _appliedSeparation = -1f;
            CleanupAnchor();
            Requery("disable");
            WinchCore.Log.Info("[SplitScreen] culling restored to vanilla");
        }

        /// <summary>
        /// Прогоняет CullingBrain.QueryAllCullables: пересчитывает активность
        /// всех объектов немедленно, не дожидаясь смены состояния в CullingGroup.
        /// </summary>
        private static void Requery(string reason)
        {
            try
            {
                var brain = GameManager.Instance?.CullingBrain;
                if (brain == null) return;
                AccessTools.Method(typeof(CullingBrain), "QueryAllCullables")?.Invoke(brain, null);
                // reason == null — регулярный проход, его в лог не пишем.
                if (reason != null)
                    WinchCore.Log.Info($"[SplitScreen] culling: requeried all cullables ({reason})");
            }
            catch (Exception e)
            {
                WinchCore.Log.Warn($"[SplitScreen] culling: requery failed: {e.Message}");
            }
        }

        private static void CleanupAnchor()
        {
            if (_anchor != null) Object.Destroy(_anchor);
            _anchor = null;
        }

        private static System.Collections.IDictionary GetGroups(object brain)
            => AccessTools.Field(typeof(CullingBrain), "cullingGroups")?.GetValue(brain)
               as System.Collections.IDictionary;

        private static Dictionary<object, float[]> GetBoundingDistances(object brain)
        {
            var raw = AccessTools.Field(typeof(CullingBrain), "boundingDistances")?.GetValue(brain)
                      as System.Collections.IDictionary;
            if (raw == null) return null;
            var result = new Dictionary<object, float[]>();
            foreach (System.Collections.DictionaryEntry e in raw)
                result[e.Key] = e.Value as float[];
            return result;
        }
    }
}
