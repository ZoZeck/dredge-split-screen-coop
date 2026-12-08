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
    /// Vibration goes only to the gamepad of the player it happened to (reported by the project owner, 2026-12-08:
    /// "P1's gamepad vibrates from P2's actions and vice versa, vibrations add up").
    ///
    /// The game has one VibrationManager, and it vibrates InputManager.ActiveDevice — the gamepad
    /// used last. In co-op:
    ///   * P2 has its own VibrationManager (the GameManager._vibrationManager field is swapped per
    ///     seat, like PlayerStats): game code running as P2 vibrates through it, and the current
    ///     "overriding" vibration is per player — the players' vibrations don't interfere;
    ///   * in VibrationManager.DoVibrate the ActiveDevice call is replaced with the gamepad of the owner
    ///     of that manager (P1 — first gamepad, P2 — second). Without co-op — as in the game.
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

        /// <summary>Gamepad for the manager's vibration: P2 — second, P1 — first; without co-op — as in the game.</summary>
        public static InputDevice DeviceFor(VibrationManager manager)
        {
            if (!CoopInput.IsReady) return InputManager.ActiveDevice;
            var dev = manager != null && ReferenceEquals(manager, P2) ? CoopInput.Player2Device : CoopInput.Player1Device;
            return dev ?? InputManager.ActiveDevice;
        }

        public static int Patched { get; private set; }

        /// <summary>DoVibrate is async: the MoveNext of its state machine is patched.</summary>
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
