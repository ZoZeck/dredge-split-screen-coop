using System;
using System.Reflection;
using HarmonyLib;
using InControl;
using UnityEngine;
using UnityEngine.EventSystems;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Each player has their own EventSystem for UI navigation.
    ///
    /// The inventory grid and other windows move via the EventSystem's selected
    /// object (GridCell.OnSelectUpdate -> SetSelectedGameObject), fed by
    /// InControlInputModule. The game gives the module no device or actions:
    /// it reads InputManager.ActiveDevice, the last gamepad that pressed anything.
    /// So P2 touching the stick made their gamepad active and moved the cursor
    /// in P1's inventory.
    ///
    /// What is done:
    ///   * each module gets its own navigation action set (CoopUiActions),
    ///     bound to its player's devices: P1 = keyboard and all gamepads
    ///     except the second; P2 = only the second gamepad;
    ///   * a second EventSystem with its own module, on an object under
    ///     UIController_P2, i.e. owned by P2;
    ///   * EventSystem.current is swapped per seat (CoopFields): P2's UI code
    ///     sees its own EventSystem and its own selected object;
    ///   * EventSystem.Update runs on behalf of its owner (patch below), so the
    ///     second EventSystem becomes current in its own Update and handles
    ///     input; the first works as in vanilla.
    /// </summary>
    internal static class CoopEventSystems
    {
        public static EventSystem P1 { get; private set; }
        public static EventSystem P2 { get; private set; }

        private static InControlInputModule _m1;
        private static CoopUiActions _a1, _a2;
        private static GameObject _p2Object;
        private static bool _patched;

        public static void Setup(Transform p2Parent)
        {
            P1 = EventSystem.current != null ? EventSystem.current : Object.FindObjectOfType<EventSystem>();
            if (P1 == null) { WinchCore.Log.Warn("[SplitScreen] eventsystems: no EventSystem in scene"); return; }
            _m1 = P1.GetComponent<InControlInputModule>();
            if (_m1 == null) { WinchCore.Log.Warn($"[SplitScreen] eventsystems: \"{P1.name}\" has no InControlInputModule"); return; }

            PatchOnce();

            // P1: everything except the second gamepad, plus keyboard
            _a1 = new CoopUiActions(keyboard: true);
            if (CoopInput.Player2Device != null) _a1.ExcludeDevices.Add(CoopInput.Player2Device);
            Apply(_m1, _a1);

            // P2: only the second gamepad
            _a2 = new CoopUiActions(keyboard: false);
            if (CoopInput.Player2Device != null) { _a2.IncludeDevices.Clear(); _a2.IncludeDevices.Add(CoopInput.Player2Device); }

            _p2Object = new GameObject("EventSystem_P2");
            _p2Object.SetActive(false);
            _p2Object.transform.SetParent(p2Parent, false);
            P2 = _p2Object.AddComponent<EventSystem>();
            P2.sendNavigationEvents = P1.sendNavigationEvents;
            P2.pixelDragThreshold = P1.pixelDragThreshold;
            var m2 = _p2Object.AddComponent<InControlInputModule>();
            m2.analogMoveThreshold = _m1.analogMoveThreshold;
            m2.moveRepeatFirstDuration = _m1.moveRepeatFirstDuration;
            m2.moveRepeatDelayDuration = _m1.moveRepeatDelayDuration;
            m2.allowMouseInput = false;      // the mouse belongs to the first player
            m2.allowTouchInput = false;
            m2.focusOnMouseHover = false;
            m2.forceModuleActive = true;
            Apply(m2, _a2);
            _p2Object.SetActive(true);

            // EventSystem.current is per seat
            CoopFields.AddSlot("EventSystem.current",
                () => EventSystem.current,
                v => { if (v is EventSystem es && es != null && es.isActiveAndEnabled) EventSystem.current = es; },
                () => P2);

            WinchCore.Log.Info($"[SplitScreen] eventsystems: P1 \"{P1.name}\" navigation bound to P1 devices, P2 EventSystem created");
        }

        private static void Apply(InControlInputModule m, CoopUiActions a)
        {
            m.MoveAction = a.Move;
            m.SubmitAction = a.Submit;
            m.CancelAction = a.Cancel;
        }

        public static void Teardown()
        {
            if (_m1 != null) { _m1.MoveAction = null; _m1.SubmitAction = null; _m1.CancelAction = null; }
            if (P1 != null && P1.isActiveAndEnabled) EventSystem.current = P1;
            if (_p2Object != null) Object.Destroy(_p2Object);
            _a1?.Destroy(); _a2?.Destroy();
            _a1 = null; _a2 = null; _m1 = null; _p2Object = null; P1 = null; P2 = null;
        }

        // ------------------------------------------------------------ patch

        private static void PatchOnce()
        {
            if (_patched) return;
            _patched = true;
            var m = AccessTools.Method(typeof(EventSystem), "Update");
            if (m == null) { WinchCore.Log.Warn("[SplitScreen] eventsystems: EventSystem.Update not found"); return; }
            Loader.HarmonyInstance.Patch(m,
                prefix: new HarmonyMethod(typeof(CoopEventSystems), nameof(UpdatePrefix)),
                finalizer: new HarmonyMethod(typeof(CoopEventSystems), nameof(UpdateFinalizer)));
        }

        /// <summary>
        /// Shared UI (the pause menu) is navigated only by whoever opened it
        /// (reported by the project owner (2026-12-07)). While P2 has focus, P1's
        /// event system (which drives the shared UI) listens to P2's gamepad;
        /// while the game is paused, P2's own event system doesn't run.
        /// </summary>
        public static void OnFocusChanged()
        {
            if (_m1 == null || _a1 == null || _a2 == null) return;
            Apply(_m1, CoopRules.SharedUiPad(CoopInput.P2HasFocus) == 1 ? _a2 : _a1);
        }

        private static bool SharedUiOwnedElsewhere(EventSystem es)
        {
            if (!ReferenceEquals(es, P2)) return false;
            var gm = GameManager.Instance;
            // the settings screen is shared and unpaused, treat it as paused (CoopPause.SettingsShown)
            return !CoopRules.OwnEventSystemRuns(1, gm != null && (gm.IsPaused || CoopPause.SettingsShown), CoopInput.P2HasFocus);
        }

        private static bool UpdatePrefix(EventSystem __instance)
        {
            bool skip = CoopBoat.IsActive && SharedUiOwnedElsewhere(__instance);
            UpdatePrefixScope(__instance);
            return !skip;
        }

        private static void UpdatePrefixScope(EventSystem __instance)
        {
            // Each player's event system runs explicitly on their behalf. Otherwise
            // windows opened by P1's UI buttons (map, journal...) raise unowned
            // events that reach P2, hiding P2's UI and locking their input.
            // Shared UI handed to P2 (pause) is driven by P2, so on P2's behalf.
            Seat? seat = null;
            if (CoopBoat.IsActive)
            {
                if (ReferenceEquals(__instance, P2)) seat = Seat.P2;
                else if (ReferenceEquals(__instance, P1)) seat = CoopInput.P2HasFocus ? Seat.P2 : Seat.P1;
            }
            CoopContext.Enter(seat);
        }

        private static Exception UpdateFinalizer(Exception __exception)
        {
            CoopContext.Exit();
            return __exception;
        }
    }

    /// <summary>
    /// UI navigation actions for one player: gamepad d-pad and left stick, plus
    /// arrows and WASD for P1; submit is A / Enter, cancel is B / Escape.
    /// The player's devices are set via the set's IncludeDevices /
    /// ExcludeDevices.
    /// </summary>
    internal class CoopUiActions : PlayerActionSet
    {
        public readonly PlayerAction Left, Right, Up, Down, Submit, Cancel;
        public readonly PlayerTwoAxisAction Move;

        public CoopUiActions(bool keyboard)
        {
            Left = CreatePlayerAction("CoopUiLeft");
            Right = CreatePlayerAction("CoopUiRight");
            Up = CreatePlayerAction("CoopUiUp");
            Down = CreatePlayerAction("CoopUiDown");
            Submit = CreatePlayerAction("CoopUiSubmit");
            Cancel = CreatePlayerAction("CoopUiCancel");
            Move = CreateTwoAxisPlayerAction(Left, Right, Down, Up);

            Left.AddDefaultBinding(InputControlType.DPadLeft);   Left.AddDefaultBinding(InputControlType.LeftStickLeft);
            Right.AddDefaultBinding(InputControlType.DPadRight); Right.AddDefaultBinding(InputControlType.LeftStickRight);
            Up.AddDefaultBinding(InputControlType.DPadUp);       Up.AddDefaultBinding(InputControlType.LeftStickUp);
            Down.AddDefaultBinding(InputControlType.DPadDown);   Down.AddDefaultBinding(InputControlType.LeftStickDown);
            Submit.AddDefaultBinding(InputControlType.Action1);
            Cancel.AddDefaultBinding(InputControlType.Action2);

            if (keyboard)
            {
                Left.AddDefaultBinding(Key.LeftArrow);   Left.AddDefaultBinding(Key.A);
                Right.AddDefaultBinding(Key.RightArrow); Right.AddDefaultBinding(Key.D);
                Up.AddDefaultBinding(Key.UpArrow);       Up.AddDefaultBinding(Key.W);
                Down.AddDefaultBinding(Key.DownArrow);   Down.AddDefaultBinding(Key.S);
                Submit.AddDefaultBinding(Key.Return);
                Cancel.AddDefaultBinding(Key.Escape);
            }
        }
    }
}
