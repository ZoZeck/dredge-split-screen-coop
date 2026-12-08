using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// The icon above an action spot (anchor at a dock, fish at a fishing spot, inspect…) is
    /// InteractPointUI, a world-space sprite. The game has one, accessed via
    /// GameManager.UI.InteractPointUI: for P2 (a copy of UIController) it is the same
    /// object. Both cameras saw it (playtest 2026-12-07: P2's dock
    /// anchor in P1's half), and when the players were at different spots the icon jumped between
    /// them. P2 gets its own instance; before a half's camera renders, only its player's
    /// icon renderers are enabled. The icon's layer is left alone: the game draws it
    /// in a special pass over the boat and water; on another layer it sank under the boat.
    /// </summary>
    internal static class CoopInteractPoint
    {
        private static GameObject _p2;
        private static InteractPointUI _p1;
        private static Renderer[] _r1 = new Renderer[0], _r2 = new Renderer[0];
        private static bool _hooked;

        public static void Setup()
        {
            try
            {
                _p1 = Object.FindObjectOfType<InteractPointUI>(true);
                if (_p1 == null) { WinchCore.Log.Warn("[SplitScreen] interact point: none in scene"); return; }
                CoopContext.SetOwner(_p1, Seat.P1);

                // the copy is created under a disabled holder — Awake then runs on behalf of P2
                // and registers the icon in P2's UI (GameManager.UI for P2 is P2's UIController)
                var holder = new GameObject("InteractPointUI_P2_holder");
                holder.SetActive(false);
                _p2 = Object.Instantiate(_p1.gameObject, holder.transform);
                _p2.name = "InteractPointUI_P2";
                CoopContext.AddRoot(_p2.transform, Seat.P2);
                _p2.transform.SetParent(_p1.transform.parent, true);
                Object.Destroy(holder);
                using (CoopContext.As(Seat.P2))
                    _p2.SetActive(true);

                // the copy's Awake writes itself into GameManager.UI — set both explicitly just in case
                var setter = HarmonyLib.AccessTools.PropertySetter(typeof(UIController), "InteractPointUI");
                var p1Ui = CoopSingletons.RawUiP1;
                bool p1Stolen = p1Ui != null && p1Ui.InteractPointUI != _p1;
                if (p1Ui != null) setter.Invoke(p1Ui, new object[] { _p1 });
                if (CoopUi.P2Ui != null) setter.Invoke(CoopUi.P2Ui, new object[] { _p2.GetComponent<InteractPointUI>() });
                if (p1Stolen) WinchCore.Log.Warn("[SplitScreen] interact point: copy's Awake took P1 interface slot (restored)");

                _r1 = _p1.GetComponentsInChildren<Renderer>(true);
                _r2 = _p2.GetComponentsInChildren<Renderer>(true);
                if (!_hooked) { RenderPipelineManager.beginCameraRendering += OnBeginCamera; _hooked = true; }
                bool ok;
                using (CoopContext.As(Seat.P2)) ok = GameManager.Instance.UI.InteractPointUI == _p2.GetComponent<InteractPointUI>();
                WinchCore.Log.Info($"[SplitScreen] interact point: P2 copy created (P2 UI bound={ok})");
            }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] interact point setup failed: {e}"); }
        }

        private static void OnBeginCamera(ScriptableRenderContext ctx, Camera cam) => ApplyFor(cam);

        /// <summary>Enable the icon renderers of this camera's player and disable the partner's (other cameras are left alone).</summary>
        public static void ApplyFor(Camera cam)
        {
            if (!CoopBoat.IsActive || cam == null) return;
            bool p1 = cam == CoopBoat.Cam1;
            if (!p1 && cam != CoopBoat.Cam2) return;
            foreach (var r in _r1) if (r != null) r.enabled = p1;
            foreach (var r in _r2) if (r != null) r.enabled = !p1;
        }

        public static void Teardown()
        {
            if (_hooked) { RenderPipelineManager.beginCameraRendering -= OnBeginCamera; _hooked = false; }
            foreach (var r in _r1) if (r != null) r.enabled = true;
            _r1 = new Renderer[0]; _r2 = new Renderer[0];
            if (_p2 != null)
            {
                using (CoopContext.As(Seat.P2)) _p2.SetActive(false);
                Object.Destroy(_p2);
            }
            _p2 = null; _p1 = null;
        }

        /// <summary>The player's icon (test diagnostics).</summary>
        public static InteractPointUI For(Seat seat) =>
            seat == Seat.P2 ? (_p2 == null ? null : _p2.GetComponent<InteractPointUI>()) : _p1;
    }
}
