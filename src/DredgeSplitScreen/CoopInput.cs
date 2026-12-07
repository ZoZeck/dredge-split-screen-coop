using System.Collections.Generic;
using InControl;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Этап 1: второй набор биндингов, привязанный к геймпаду №2.
    ///
    /// Опирается на то, что DredgeControlBindings наследует InControl.PlayerActionSet,
    /// а его конструктор сам регистрируется через InputManager.AttachPlayerActionSet —
    /// значит второй экземпляр начнёт обновляться каждый кадр без нашего участия.
    ///
    /// Устройства разводятся так:
    ///   игрок 1 (ванильный набор) — ExcludeDevices = { геймпад 2 }
    ///   игрок 2 (наш набор)       — IncludeDevices = { геймпад 2 }
    /// Игрок 1 при этом сохраняет клавиатуру и геймпад 1.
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
        /// Ванильный набор биндингов в обход контекстного геттера: в контексте
        /// P2 GameManager.Input.Controls отдаёт набор второго геймпада.
        /// </summary>
        public static DredgeControlBindings Vanilla
        {
            get
            {
                // Поле controls подменяется при смене места (CoopFields), поэтому
                // внутри области P2 в нём лежит набор второго геймпада. Ванильный
                // набор — значение места P1.
                if (CoopFields.Active && CoopFields.ValueFor("Controls", Seat.P1) is DredgeControlBindings v1)
                    return v1;
                var im = GameManager.Instance?.Input;
                return im == null ? null : ControlsField(im);
            }
        }

        /// <summary>Кто сейчас владеет общим полноэкранным UI: null или "P2".</summary>
        public static string FocusHolder { get; private set; }

        public static bool P2HasFocus => FocusHolder != null;

        /// <summary>Пытается развести ввод. Возвращает true, когда всё готово.</summary>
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
            // В режиме теста игроки — виртуальные геймпады тестера.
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

            // Сеттеры IncludeDevices/ExcludeDevices приватные, но геттер отдаёт сам список —
            // правим его на месте.
            p2.IncludeDevices.Clear();
            p2.IncludeDevices.Add(p2Device);
            p2.Enabled = true;

            // Игрок 1 перестаёт реагировать на геймпад 2, но клавиатуру и геймпад 1 сохраняет.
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

        // ---------------------------------------------------- фокус общего UI

        /// <summary>
        /// Передаёт ванильный набор биндингов геймпаду второго игрока.
        ///
        /// Зачем. Полноэкранные интерфейсы — сетка добычи, радиальное меню
        /// способностей — живут не в иерархии лодки, а в общем Canvas, и читают
        /// ввод напрямую из GameManager.Input.Controls. CoopRebind туда не
        /// достаёт, потому что перепривязывать там нечего: экземпляр один на
        /// двоих. Поэтому на время, пока такой интерфейс открыт вторым игроком,
        /// ванильный набор слушает его геймпад.
        ///
        /// Осознанный побочный эффект: пока фокус у второго, первый своей лодкой
        /// не управляет. Это предварительный вид будущей общей паузы.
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
