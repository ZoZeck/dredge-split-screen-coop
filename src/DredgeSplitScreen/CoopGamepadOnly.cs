using HarmonyLib;
using InControl;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Co-op is gamepad-only (project owner's decision (2026-12-06)).
    ///
    /// DredgeInputManager.Update takes the "current input source" from
    /// controls.LastInputType: move the mouse or press a key and both players'
    /// control prompts switch to keyboard icons, and the grid cursor starts
    /// following the mouse (GridManager / CursorProxy check IsUsingController).
    /// In co-op the source is set to "device" before every Update, so icons and
    /// the cursor are always gamepad ones.
    /// </summary>
    [HarmonyPatch(typeof(DredgeInputManager), "Update")]
    internal static class CoopGamepadOnly
    {
        private static readonly AccessTools.FieldRef<DredgeInputManager, DredgeControlBindings> Controls =
            AccessTools.FieldRefAccess<DredgeInputManager, DredgeControlBindings>("controls");

        private static readonly AccessTools.FieldRef<DredgeInputManager, System.Action<BindingSourceType, InputDeviceStyle>> Changed =
            AccessTools.FieldRefAccess<DredgeInputManager, System.Action<BindingSourceType, InputDeviceStyle>>("OnInputChanged");

        /// <summary>
        /// On co-op start: P2's icons are copied from P1's UI (which may have had
        /// keyboard input), and "input changed" never reaches P2 on its own, since its
        /// source is already "device". Raise the event on behalf of each player.
        /// </summary>
        public static void Kick()
        {
            var im = GameManager.Instance != null ? GameManager.Instance.Input : null;
            if (im == null) return;
            foreach (var seat in new[] { Seat.P1, Seat.P2 })
                using (CoopContext.As(seat))
                {
                    var c = Controls(im);
                    var style = c != null && c.LastDeviceStyle != InputDeviceStyle.Unknown ? c.LastDeviceStyle : InputDeviceStyle.XboxOne;
                    if (c != null) { c.LastInputType = BindingSourceType.DeviceBindingSource; c.LastDeviceStyle = style; }
                    try { Changed(im)?.Invoke(BindingSourceType.DeviceBindingSource, style); }
                    catch (System.Exception e) { Winch.Core.WinchCore.Log.Warn($"[SplitScreen] gamepad-only kick {seat}: {e.Message}"); }
                }
        }

        private static void Prefix(DredgeInputManager __instance)
        {
            if (!CoopBoat.IsActive) return;
            var c = Controls(__instance);
            if (c == null) return;
            if (c.LastInputType != BindingSourceType.DeviceBindingSource)
                c.LastInputType = BindingSourceType.DeviceBindingSource;
            if (c.LastDeviceStyle == InputDeviceStyle.Unknown)
                c.LastDeviceStyle = InputDeviceStyle.XboxOne;
        }
    }
}
