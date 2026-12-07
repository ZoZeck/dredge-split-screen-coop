using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Значок над местом действия (якорь у причала, рыба у точки лова, осмотр…) —
    /// InteractPointUI, спрайт в мире. В игре он один, его берут через
    /// GameManager.UI.InteractPointUI: у P2 (копия UIController) — тот же самый
    /// объект. Его видели обе камеры (замечание 30, игровой тест 2026-12-07: якорь
    /// причала P2 в половине P1), а когда оба у разных мест — значок прыгал между
    /// ними. У P2 — свой экземпляр; перед отрисовкой камеры половины включены
    /// только рендереры значка её игрока. Слой значка не трогаем: игра рисует его
    /// особым проходом поверх лодки и воды, на другом слое он тонул под лодкой.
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

                // копия создаётся под выключенным держателем — Awake пройдёт уже от имени P2
                // и запишет значок в интерфейс P2 (GameManager.UI у P2 — его UIController)
                var holder = new GameObject("InteractPointUI_P2_holder");
                holder.SetActive(false);
                _p2 = Object.Instantiate(_p1.gameObject, holder.transform);
                _p2.name = "InteractPointUI_P2";
                CoopContext.AddRoot(_p2.transform, Seat.P2);
                _p2.transform.SetParent(_p1.transform.parent, true);
                Object.Destroy(holder);
                using (CoopContext.As(Seat.P2))
                    _p2.SetActive(true);

                // Awake копии пишет себя в GameManager.UI — на всякий случай расставляем явно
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

        /// <summary>Включить рендереры значка игрока этой камеры и выключить у напарника (другие камеры не трогаем).</summary>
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

        /// <summary>Значок игрока (диагностика теста).</summary>
        public static InteractPointUI For(Seat seat) =>
            seat == Seat.P2 ? (_p2 == null ? null : _p2.GetComponent<InteractPointUI>()) : _p1;
    }
}
