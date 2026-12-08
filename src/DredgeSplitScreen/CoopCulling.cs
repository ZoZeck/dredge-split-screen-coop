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
    /// Stage 4 (partial): culling by both boats.
    ///
    /// CullingBrain.OnGameLoaded sets up each CullingGroup like this:
    ///     group.targetCamera = Camera.main;
    ///     group.SetDistanceReferencePoint(Camera.main.transform);
    /// and then:
    ///     QueryAllCullables -> CullingGroup.IsVisible(i)
    ///                       -> CullingGroup.GetDistance(i)
    ///                       -> ProcessCullable(cullable, isVisible, distanceIndex)
    ///                       -> GameObject.SetActive(...)
    ///
    /// Hence two problems in split screen:
    ///   1. IsVisible is computed against the FIRST camera's frustum — once the first boat
    ///      turns away, objects go dark for both.
    ///   2. There is only one distance reference point, so the second boat always
    ///      ends up at or beyond the edge of the distance bands.
    ///
    /// IMPORTANT, what must not be done: nulling targetCamera. Without a camera
    /// CullingGroup.IsVisible returns false FOR EVERYTHING — there is no frustum to
    /// test against — and ProcessCullable turns off the whole world, fishing spots included.
    ///
    /// The proper fix:
    ///   * targetCamera stays as is, so the CullingGroup machinery stays alive
    ///     and keeps sending events;
    ///   * the ForceVisible flag makes a prefix on ProcessCullable replace
    ///     isVisible with true, so culling becomes purely distance-based;
    ///   * the reference point is an anchor halfway between the boats, and the bands are widened
    ///     by half the distance between them.
    ///
    /// The widening is correct: either boat is at most
    /// separation/2 from the anchor, so an object in band k from the anchor is guaranteed
    /// to be no farther than band k from each boat.
    ///
    /// But the band margin is limited (MaxExtra): the boats drifted ~800 m apart — and the world
    /// around both went dark, fishing spots included. So the deciding
    /// band is computed on our own — from the nearest boat (DistanceBand); the anchor and
    /// widened bands are only needed so CullingGroup keeps sending events.
    /// </summary>
    internal static class CoopCulling
    {
        private const float RefreshThreshold = 10f;   // meters of separation change
        private const float Margin = 5f;              // band margin
        private const float MaxExtra = 120f;          // band widening cap
        private const float SweepIntervalSec = 0.2f;  // own sweep over Cullable

        private static float _nextSweep;

        private static GameObject _anchor;
        private static readonly Dictionary<object, float[]> OriginalDistances =
            new Dictionary<object, float[]>();
        private static float _appliedSeparation = -1f;
        private static bool _active;

        public static bool IsActive => _active;

        /// <summary>
        /// While true, a prefix on CullingBrain.ProcessCullable replaces isVisible
        /// with its own test: the first camera's frustum no longer decides for both.
        /// </summary>
        public static bool ForceVisible => _active;

        // --- visibility by two frustums ---------------------------------
        //
        // Disabling the frustum entirely (isVisible = true for everything) is correct but
        // expensive: the whole world is drawn around both boats, and with two cameras
        // that shows in the frame rate. So the test is computed ourselves, but against BOTH
        // cameras, not one.
        //
        // The planes are recomputed once per frame: ProcessCullable is called within one
        // QueryAllCullables pass as many times as there are Cullables in the scene.

        private static readonly Plane[] Planes1 = new Plane[6];
        private static readonly Plane[] Planes2 = new Plane[6];
        private static int _planesFrame = -1;
        // Compiled access: the sweep goes over all Cullables five times per second.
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
                return true;   // when in doubt, better to show than to turn off the world
            }
        }

        private static readonly AccessTools.FieldRef<Cullable, CullingGroupType> GroupType =
            AccessTools.FieldRefAccess<Cullable, CullingGroupType>("cullingGroupType");
        private static readonly AccessTools.FieldRef<CullingBrain, Dictionary<CullingGroupType, float[]>> Bounds =
            AccessTools.FieldRefAccess<CullingBrain, Dictionary<CullingGroupType, float[]>>("boundingDistances");

        /// <summary>Distance band from the nearest boat by the game's original thresholds (CoopRules.CullBand).</summary>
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
                    // Do NOT touch targetCamera — see the class comment.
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

            // CullingGroup events only arrive on a state change, so
            // everything turned off before enabling must be recomputed manually.
            Requery("enable");
        }

        public static void Tick()
        {
            if (!_active || _anchor == null) return;
            if (!CoopBoat.IsActive || CoopBoat.Primary == null || CoopBoat.Secondary == null) return;

            Vector3 a = CoopBoat.Primary.transform.position;
            Vector3 b = CoopBoat.Secondary.transform.position;
            _anchor.transform.position = (a + b) * 0.5f;

            // CullingGroup sends events only when ITS OWN state changes, i.e.
            // by the first camera's frustum. An object that left its field of view but
            // stayed in the second one's would otherwise wait for a recompute until the
            // next change for the first. So we run our own sweep.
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

            CoopTrace.Note("culling", $"separation={separation:F1}, bands widened by {extra:F1}");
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
        /// Runs CullingBrain.QueryAllCullables: recomputes the activity
        /// of all objects immediately, without waiting for a CullingGroup state change.
        /// </summary>
        private static void Requery(string reason)
        {
            try
            {
                var brain = GameManager.Instance?.CullingBrain;
                if (brain == null) return;
                AccessTools.Method(typeof(CullingBrain), "QueryAllCullables")?.Invoke(brain, null);
                if (reason != null)
                    CoopTrace.Note("culling", $"requeried all cullables ({reason})");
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
