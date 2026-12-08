using System;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// D-pad shortcuts (map, journal, encyclopedia, messages) — P2 has its own.
    ///
    /// In the game they are handled by a single ShortcutResponder: in Awake it takes windows from
    /// GameManager.UI and buttons from GameManager.Input.Controls, in OnEnable it hooks
    /// the actions to input. It is created on behalf of P1, so the second gamepad's d-pad
    /// never reached it. P2 gets its own instance,
    /// enabled on behalf of P2: windows are its copies (CoopPopups), buttons are from its
    /// gamepad, actions are on its input.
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
            // OnDisable removes the actions from P2's input — so it runs on P2's behalf.
            using (CoopContext.As(Seat.P2))
                _p2.SetActive(false);
            Object.Destroy(_p2);
            _p2 = null;
        }
    }
}
