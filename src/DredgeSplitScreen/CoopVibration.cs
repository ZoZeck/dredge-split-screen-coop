using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using InControl;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Вибрация — только на геймпад того, с кем это случилось (замечание владельца 2026-12-08:
    /// «геймпад P1 вибрирует от действий P2 и наоборот, вибрации складываются»).
    ///
    /// В игре VibrationManager один, и вибрирует он InputManager.ActiveDevice — геймпад,
    /// которым пользовались последним. В коопе:
    ///   * у P2 свой VibrationManager (поле GameManager._vibrationManager подменяется по
    ///     местам, как PlayerStats): код игры от имени P2 вибрирует через него, и текущая
    ///     «перекрывающая» вибрация у каждого своя — вибрации игроков не мешают друг другу;
    ///   * в VibrationManager.DoVibrate вызов ActiveDevice заменён на геймпад владельца
    ///     этого менеджера (P1 — первый геймпад, P2 — второй). Без коопа — как в игре.
    /// </summary>
    internal static class CoopVibration
    {
        public static VibrationManager P2 { get; private set; }
        private static GameObject _object;

        public static void Setup()
        {
            if (P2 != null) return;
            _object = new GameObject("VibrationManager_P2");
            Object.DontDestroyOnLoad(_object);
            P2 = _object.AddComponent<VibrationManager>();
            try { AccessTools.Method(typeof(VibrationManager), "Init")?.Invoke(P2, null); }
            catch (System.Exception e) { WinchCore.Log.Warn($"[SplitScreen] vibration: P2 Init failed: {e.InnerException?.Message ?? e.Message}"); }
            WinchCore.Log.Info("[SplitScreen] vibration: P2 has its own VibrationManager");
        }

        public static void Teardown()
        {
            if (_object != null) Object.Destroy(_object);
            _object = null; P2 = null;
        }

        /// <summary>Геймпад для вибрации менеджера: P2 — второй, P1 — первый; без коопа — как в игре.</summary>
        public static InputDevice DeviceFor(VibrationManager manager)
        {
            if (!CoopInput.IsReady) return InputManager.ActiveDevice;
            var dev = manager != null && ReferenceEquals(manager, P2) ? CoopInput.Player2Device : CoopInput.Player1Device;
            return dev ?? InputManager.ActiveDevice;
        }

        public static int Patched { get; private set; }

        /// <summary>DoVibrate — async: правится MoveNext его конечного автомата.</summary>
        public static void Install(Harmony harmony)
        {
            var sm = typeof(VibrationManager).GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
                .FirstOrDefault(t => t.Name.StartsWith("<DoVibrate>"));
            var moveNext = sm == null ? null : AccessTools.Method(sm, "MoveNext");
            if (moveNext == null) { WinchCore.Log.Warn("[SplitScreen] vibration: DoVibrate state machine not found"); return; }
            harmony.Patch(moveNext, transpiler: new HarmonyMethod(typeof(CoopVibration), nameof(Transpiler)));
            WinchCore.Log.Info($"[SplitScreen] vibration: {Patched} ActiveDevice call(s) in DoVibrate routed to the owner's gamepad");
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code, MethodBase original)
        {
            var active = AccessTools.PropertyGetter(typeof(InputManager), nameof(InputManager.ActiveDevice));
            var self = AccessTools.Field(original.DeclaringType, "<>4__this");
            var deviceFor = AccessTools.Method(typeof(CoopVibration), nameof(DeviceFor));
            foreach (var ins in code)
            {
                if (self != null && ins.Calls(active))
                {
                    // InputManager.ActiveDevice -> CoopVibration.DeviceFor(this)
                    yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(ins);
                    yield return new CodeInstruction(OpCodes.Ldfld, self);
                    yield return new CodeInstruction(OpCodes.Call, deviceFor);
                    Patched++;
                    continue;
                }
                yield return ins;
            }
        }
    }
}
