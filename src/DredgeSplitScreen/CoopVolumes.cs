using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Post-processing effects are per camera.
    ///
    /// One player's spyglass drew the lens vignette in both halves. The spyglass
    /// effect comes from the CinemachineVolumeSettings extension on the spyglass
    /// camera: CinemachineVolumeSettings.GetDynamicBrainVolumes(brain, n) creates
    /// a HIDDEN object under the camera (HideAndDontSave, invisible to normal search)
    /// with global Volumes and gives it a layer: the lowest bit of the camera's
    /// volumeLayerMask. Both cameras have mask 0x1, so both cameras' spyglass
    /// effects landed on layer 0 and affected both.
    ///
    /// Same with HasteVolume on each boat's Player VCam: global, layer 0, so
    /// one player's boost darkened the edges for the other.
    ///
    /// Fix: each camera gets its own effects layer (the player's virtual camera
    /// layers are used; those objects have no renderers). Camera mask is
    /// "original + own layer". A postfix on GetDynamicBrainVolumes moves the
    /// camera's hidden effects to its layer; the boat's Volumes go to its player's
    /// layer. The scene (shared PostProcessing, local region effects) stays on
    /// layer 0 and is visible to both.
    /// </summary>
    internal static class CoopVolumes
    {
        private static readonly Dictionary<GameObject, int> BrainLayer = new Dictionary<GameObject, int>();
        private static readonly List<KeyValuePair<Component, int>> MaskBackup = new List<KeyValuePair<Component, int>>();
        private static readonly List<KeyValuePair<GameObject, int>> LayerBackup = new List<KeyValuePair<GameObject, int>>();
        private static bool _patched;

        private static Type _camDataType, _volumeType;
        private static PropertyInfo _maskProp;

        public static void Setup(Camera cam1, int layer1, GameObject p1Root, Camera cam2, int layer2, GameObject p2Root)
        {
            _camDataType = FindType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData");
            _volumeType = FindType("UnityEngine.Rendering.Volume");
            _maskProp = _camDataType?.GetProperty("volumeLayerMask");
            if (_camDataType == null || _volumeType == null || _maskProp == null)
            {
                WinchCore.Log.Warn("[SplitScreen] volumes: URP types not found — skipped");
                return;
            }

            PatchOnce();

            BrainLayer.Clear();
            BrainLayer[cam1.gameObject] = layer1;
            BrainLayer[cam2.gameObject] = layer2;

            SetMask(cam1, layer1, layer2);
            SetMask(cam2, layer2, layer1);

            int moved = MoveVolumes(p1Root, layer1) + MoveVolumes(p2Root, layer2);
            // hidden effects already created before co-op started
            moved += MoveVolumes(cam1.gameObject, layer1) + MoveVolumes(cam2.gameObject, layer2);

            WinchCore.Log.Info($"[SplitScreen] volumes: camera volume layers P1={layer1} P2={layer2}, {moved} volumes moved");
        }

        public static void Teardown()
        {
            foreach (var kv in MaskBackup)
                if (kv.Key != null) _maskProp?.SetValue(kv.Key, (LayerMask)kv.Value);
            MaskBackup.Clear();
            foreach (var kv in LayerBackup)
                if (kv.Key != null) kv.Key.layer = kv.Value;
            LayerBackup.Clear();
            BrainLayer.Clear();
        }

        private static void SetMask(Camera cam, int own, int other)
        {
            var data = cam.GetComponent(_camDataType);
            if (data == null) return;
            int mask = ((LayerMask)_maskProp.GetValue(data)).value;
            MaskBackup.Add(new KeyValuePair<Component, int>(data, mask));
            mask = (mask | (1 << own)) & ~(1 << other);
            _maskProp.SetValue(data, (LayerMask)mask);
        }

        /// <summary>Move objects with a Volume (and no renderers) to the layer.</summary>
        private static int MoveVolumes(GameObject root, int layer)
        {
            if (root == null) return 0;
            int n = 0;
            // Resources, to also see Cinemachine's hidden child objects.
            foreach (var v in Resources.FindObjectsOfTypeAll(_volumeType).OfType<Component>())
            {
                if (v == null || !v.gameObject.scene.IsValid()) continue;
                if (!v.transform.IsChildOf(root.transform)) continue;
                if (v.GetComponent<Renderer>() != null) continue;
                if (v.gameObject.layer == layer) continue;
                LayerBackup.Add(new KeyValuePair<GameObject, int>(v.gameObject, v.gameObject.layer));
                v.gameObject.layer = layer;
                n++;
            }
            return n;
        }

        private static void PatchOnce()
        {
            if (_patched) return;
            _patched = true;
            var t = FindType("Cinemachine.PostFX.CinemachineVolumeSettings");
            var m = t == null ? null : AccessTools.Method(t, "GetDynamicBrainVolumes");
            if (m == null) { WinchCore.Log.Warn("[SplitScreen] volumes: GetDynamicBrainVolumes not found"); return; }
            Loader.HarmonyInstance.Patch(m, postfix: new HarmonyMethod(typeof(CoopVolumes), nameof(DynamicVolumesPostfix)));
            WinchCore.Log.Info("[SplitScreen] volumes: CinemachineVolumeSettings.GetDynamicBrainVolumes patched");
        }

        /// <summary>Camera's hidden effects go to its own layer (CM has just set the mask's lowest bit).</summary>
        private static void DynamicVolumesPostfix(Component __0, IList __result)
        {
            if (__0 == null || __result == null || !BrainLayer.TryGetValue(__0.gameObject, out int layer)) return;
            foreach (var o in __result)
                if (o is Component v && v != null && v.gameObject.layer != layer)
                    v.gameObject.layer = layer;
        }

        private static Type FindType(string fullName) =>
            AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(fullName, false)).FirstOrDefault(x => x != null);
    }
}
