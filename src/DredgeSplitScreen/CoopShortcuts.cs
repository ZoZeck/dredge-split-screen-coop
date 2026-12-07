using System;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Быстрые действия крестовиной (карта, журнал, энциклопедия, сообщения) — свои у P2.
    ///
    /// В игре их слушает один ShortcutResponder: в Awake он берёт окна из
    /// GameManager.UI и кнопки из GameManager.Input.Controls, в OnEnable вешает
    /// действия на ввод. Он создан от имени P1 — крестовина второго геймпада до
    /// него не доходила (замечание 18, 2026-12-07). У P2 — свой экземпляр,
    /// включённый от имени P2: окна — его копии (CoopPopups), кнопки — его
    /// геймпада, действия — на его вводе.
    /// </summary>
    internal static class CoopShortcuts
    {
        private static GameObject _p2;

        public static void Setup()
        {
            try
            {
                var p1 = Object.FindObjectOfType<ShortcutResponder>(true);
                if (p1 == null) { WinchCore.Log.Warn("[SplitScreen] shortcuts: no ShortcutResponder"); return; }
                if (CoopUi.P2Logic == null) { WinchCore.Log.Warn("[SplitScreen] shortcuts: no P2 interface"); return; }

                _p2 = new GameObject("ShortcutResponder_P2");
                _p2.SetActive(false);
                _p2.transform.SetParent(CoopUi.P2Logic.transform, false);
                var r = _p2.AddComponent<ShortcutResponder>();
                var abil = AccessTools.Field(typeof(ShortcutResponder), "cameraAbilityData");
                abil.SetValue(r, abil.GetValue(p1));
                CoopContext.SetOwner(p1, Seat.P1);
                CoopContext.SetOwner(r, Seat.P2);
                CoopContext.AddRoot(_p2.transform, Seat.P2);
                using (CoopContext.As(Seat.P2))
                    _p2.SetActive(true);
                WinchCore.Log.Info("[SplitScreen] shortcuts: P2 responder created");
            }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] shortcuts setup failed: {e}"); }
        }

        public static void Teardown()
        {
            if (_p2 == null) return;
            // OnDisable снимает действия с ввода P2 — от его имени.
            using (CoopContext.As(Seat.P2))
                _p2.SetActive(false);
            Object.Destroy(_p2);
            _p2 = null;
        }
    }
}
