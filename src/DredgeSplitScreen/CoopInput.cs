using System.Collections.Generic;
using InControl;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// A second binding set, tied to gamepad #2.
    ///
    /// Relies on DredgeControlBindings inheriting InControl.PlayerActionSet, whose
    /// constructor registers itself via InputManager.AttachPlayerActionSet, so
    /// the second instance gets updated every frame without our involvement.
    ///
    /// Devices are split like this:
    ///   player 1 (vanilla set) - ExcludeDevices = { gamepad 2 }
    ///   player 2 (our set)     - IncludeDevices = { gamepad 2 }
    /// Player 1 keeps the keyboard and gamepad 1.
    /// </summary>
    internal static class CoopInput
    {
        public static DredgeControlBindings Player2Bindings { get; private set; }
        public static InputDevice Player2Device { get; private set; }
        public static InputDevice Player1Device { get; private set; }

        public static bool IsReady => Player2Bindings != null;

        private static readonly HarmonyLib.AccessTools.FieldRef<DredgeInputManager, DredgeControlBindings> ControlsField =
            HarmonyLib.AccessTools.FieldRefAccess<DredgeInputManager, DredgeControlBindings>("controls");

        /// <summary>
        /// The vanilla binding set, bypassing the context-aware getter: in P2's
        /// context GameManager.Input.Controls returns the second gamepad's set.
        /// </summary>
        public static DredgeControlBindings Vanilla
        {
            get
            {
                // The controls field is swapped on seat change (CoopFields), so
                // inside a P2 scope it holds the second gamepad's set. The vanilla
                // set is P1's seat value.
                if (CoopFields.Active && CoopFields.ValueFor("Controls", Seat.P1) is DredgeControlBindings v1)
                    return v1;
                var im = GameManager.Instance?.Input;
                return im == null ? null : ControlsField(im);
            }
        }

        /// <summary>Who currently owns the shared full-screen UI: null or "P2".</summary>
        public static string FocusHolder { get; private set; }

        public static bool P2HasFocus => FocusHolder != null;

        /// <summary>Tries to split input. Returns true once everything is ready.</summary>
        public static bool TrySetup()
        {
            if (IsReady) return true;

            var vanilla = Vanilla;
            if (vanilla == null) return false;

            var devices = InputManager.Devices;
            if (devices == null || devices.Count < 2) return false;

            var p1Device = devices[0];
            var p2Device = devices[1];

#if COOPTEST
            // In test mode the players are the tester's virtual gamepads.
            if (CoopTest.Active)
            {
                if (CoopTest.Pad1 == null || CoopTest.Pad2 == null) return false;
                p1Device = CoopTest.Pad1;
                p2Device = CoopTest.Pad2;
            }
#endif

            DredgeControlBindings p2;
            try
            {
                p2 = new DredgeControlBindings();
            }
            catch (System.Exception e)
            {
                WinchCore.Log.Error($"[SplitScreen] failed to construct second DredgeControlBindings: {e}");
                return false;
            }

            // IncludeDevices/ExcludeDevices setters are private, but the getter returns
            // the list itself, so edit it in place.
            p2.IncludeDevices.Clear();
            p2.IncludeDevices.Add(p2Device);
            p2.Enabled = true;

            // Player 1 ignores gamepad 2 but keeps the keyboard and gamepad 1.
            if (!vanilla.ExcludeDevices.Contains(p2Device))
                vanilla.ExcludeDevices.Add(p2Device);

            Player2Bindings = p2;
            Player2Device = p2Device;
            Player1Device = p1Device;

            WinchCore.Log.Info(
                $"[SplitScreen] input split done\n" +
                $"    P1 device: \"{p1Device.Name}\" (style={p1Device.DeviceStyle})\n" +
                $"    P2 device: \"{p2Device.Name}\" (style={p2Device.DeviceStyle})\n" +
                $"    P1 set excludes P2 device; P2 set includes only it.");
            return true;
        }

        public static void Teardown()
        {
            if (Player2Bindings == null) return;
            ReleaseFocus("teardown");
            try
            {
                var vanilla = Vanilla;
                if (vanilla != null && Player2Device != null)
                    vanilla.ExcludeDevices.Remove(Player2Device);
                Player2Bindings.Destroy();
            }
            catch (System.Exception e)
            {
                WinchCore.Log.Error($"[SplitScreen] teardown failed: {e}");
            }
            Player2Bindings = null;
            Player2Device = null;
            WinchCore.Log.Info("[SplitScreen] input split torn down");
        }

        // ---------------------------------------------------- shared UI focus

        /// <summary>
        /// Hands the vanilla binding set to the second player's gamepad.
        ///
        /// Why. Full-screen UIs (the catch grid, the ability radial menu) live not
        /// in the boat hierarchy but in a shared Canvas, and read input directly
        /// from GameManager.Input.Controls. CoopRebind can't reach them since there
        /// is nothing to rebind: one instance serves both. So while the second
        /// player has such a UI open, the vanilla set listens to their gamepad.
        ///
        /// Deliberate side effect: while the second player has focus, the first
        /// can't steer their boat.
        /// </summary>
        public static void GrantFocusToP2(string reason)
        {
            if (!IsReady || P2HasFocus) return;

            var vanilla = Vanilla;
            if (vanilla == null) return;

            vanilla.ExcludeDevices.Remove(Player2Device);
            if (Player1Device != null && !vanilla.ExcludeDevices.Contains(Player1Device))
                vanilla.ExcludeDevices.Add(Player1Device);

            FocusHolder = reason;
            CoopFields.Reapply();
            CoopEventSystems.OnFocusChanged();
            WinchCore.Log.Info($"[SplitScreen] focus -> P2 ({reason})");
        }

        public static void ReleaseFocus(string reason)
        {
            if (!IsReady || !P2HasFocus) return;

            var vanilla = Vanilla;
            if (vanilla != null)
            {
                if (Player1Device != null) vanilla.ExcludeDevices.Remove(Player1Device);
                if (!vanilla.ExcludeDevices.Contains(Player2Device))
                    vanilla.ExcludeDevices.Add(Player2Device);
            }

            WinchCore.Log.Info($"[SplitScreen] focus -> P1 (released: {reason})");
            FocusHolder = null;
            CoopFields.Reapply();
            CoopEventSystems.OnFocusChanged();
        }

        public static Vector2 GetP1Move()
        {
            var c = Vanilla;
            return c == null ? Vector2.zero : c.Move.Value;
        }

        public static Vector2 GetP2Move()
        {
            return Player2Bindings == null ? Vector2.zero : Player2Bindings.Move.Value;
        }
    }
}
