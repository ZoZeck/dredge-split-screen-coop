using HarmonyLib;
using InControl;

namespace DredgeSplitScreen
{
    /// <summary>
    /// В коопе — только геймпады (решение пользователя 2026-12-06).
    ///
    /// DredgeInputManager.Update берёт «текущий источник ввода» из
    /// controls.LastInputType: стоит шевельнуть мышью или нажать клавишу —
    /// подсказки управления у обоих переключаются на значки клавиатуры, а курсор
    /// сетки начинает ходить за мышью (GridManager / CursorProxy смотрят
    /// IsUsingController). В коопе перед каждым Update источник выставляется в
    /// «устройство»: значки и курсор — всегда геймпадные.
    /// </summary>
    [HarmonyPatch(typeof(DredgeInputManager), "Update")]
    internal static class CoopGamepadOnly
    {
        private static readonly AccessTools.FieldRef<DredgeInputManager, DredgeControlBindings> Controls =
            AccessTools.FieldRefAccess<DredgeInputManager, DredgeControlBindings>("controls");

        private static readonly AccessTools.FieldRef<DredgeInputManager, System.Action<BindingSourceType, InputDeviceStyle>> Changed =
            AccessTools.FieldRefAccess<DredgeInputManager, System.Action<BindingSourceType, InputDeviceStyle>>("OnInputChanged");

        /// <summary>
        /// При запуске коопа: значки P2 скопированы с интерфейса P1 (там мог быть
        /// клавиатурный ввод), а «ввод сменился» до P2 сам не дойдёт — его источник
        /// и так «устройство». Рассылаем событие от имени каждого игрока.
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
