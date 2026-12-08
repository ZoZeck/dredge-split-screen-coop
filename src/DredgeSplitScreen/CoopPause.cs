using System;
using HarmonyLib;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// One shared pause (project owner's decision, 2026-12-06): either player pauses —
    /// both are paused, there is one pause menu; only the player who paused
    /// can unpause.
    ///
    /// The game has a single PauseListener; its pause/unpause actions are
    /// built on the vanilla binding set (P1's gamepad). Therefore:
    ///  - P1 pauses as in the original; the vanilla set stays with P1 —
    ///    only P1 navigates the menu and unpauses, P2's gamepad is not part of it;
    ///  - P2 presses "pause" on their gamepad — the mod gives P2 the vanilla
    ///    set (CoopInput.GrantFocusToP2, P1's gamepad is excluded) and calls
    ///    the same PauseListener.OnPausePressComplete. Only P2 navigates the menu
    ///    and unpauses. After unpausing, the set goes back to P1.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopPause
    {
        /// <summary>Who paused; null — not paused.</summary>
        public static Seat? PausedBy { get; private set; }
        private static bool _grantedForPause;
        private static int _unpausedFrame = -10, _grantedFrame;

        private static readonly Action<PauseListener> PausePressed =
            AccessTools.MethodDelegate<Action<PauseListener>>(AccessTools.Method(typeof(PauseListener), "OnPausePressComplete"), virtualCall: true);

        /// <summary>Every frame, from SplitScreenBehaviour.</summary>
        public static void Tick()
        {
            if (!CoopBoat.IsActive || !CoopInput.IsReady) return;
            var gm = GameManager.Instance;
            if (gm == null) return;

            if (!gm.IsPaused)
            {
                if (PausedBy.HasValue) OnUnpaused();
                var p2 = CoopInput.Player2Bindings;
                // P2's press: give P2 the vanilla set and call the same game handler
                // as P2. Input stays with P2 for ~15 more frames even if the game
                // didn't pause (P2 has a window open): if the vanilla listener handles
                // the same press later, the pause is still credited to P2, not P1.
                if (p2 != null && p2.Pause.WasPressed && UnityEngine.Time.frameCount - _unpausedFrame > 2 && gm.CanPause && !CoopInput.P2HasFocus && gm.PauseListener != null)
                {
                    CoopInput.GrantFocusToP2("pause");
                    _grantedForPause = true;
                    _grantedFrame = UnityEngine.Time.frameCount;
                    using (CoopContext.As(Seat.P2)) PausePressed(gm.PauseListener);
                }
                else if (_grantedForPause && !PausedBy.HasValue && UnityEngine.Time.frameCount - _grantedFrame > 15)
                {
                    // The game didn't pause (e.g. the press closed a window) — input back to P1.
                    _grantedForPause = false;
                    CoopInput.ReleaseFocus("pause not taken");
                }
            }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(GameManager), nameof(GameManager.PauseAndShowSettings))]
        private static void Paused()
        {
            if (!CoopBoat.IsActive || !GameManager.Instance.IsPaused || PausedBy.HasValue) return;
            PausedBy = CoopInput.P2HasFocus ? Seat.P2 : Seat.P1;
            WinchCore.Log.Info($"[SplitScreen] pause by {PausedBy}");
        }

        [HarmonyPostfix, HarmonyPatch(typeof(GameManager), nameof(GameManager.UnpauseAndDismissSettings))]
        private static void Unpaused()
        {
            if (CoopBoat.IsActive && !GameManager.Instance.IsPaused) OnUnpaused();
        }

        private static void OnUnpaused()
        {
            if (!PausedBy.HasValue) return;
            WinchCore.Log.Info($"[SplitScreen] unpause by {PausedBy}");
            PausedBy = null;
            // The same "pause" press in the unpause frame must not pause again.
            _unpausedFrame = UnityEngine.Time.frameCount;
            if (_grantedForPause)
            {
                _grantedForPause = false;
                CoopInput.ReleaseFocus("pause over");
            }
        }

        public static void Reset()
        {
            PausedBy = null;
            _grantedForPause = false;
            SettingsShown = false;
            _grantedForSettings = false;
        }

        // ------------------------------------------------ settings screen

        /// <summary>
        /// The settings screen (SettingsDialog) is open — shared, full screen. It opens
        /// not only from pause: the game shows it without pausing too (playtest 2026-12-07 —
        /// two selection frames and two "Game mode" tooltips, both players navigated). While it's open,
        /// P2's own selection system is off, as on pause; if P2 opened it, P2's gamepad
        /// drives the shared menu.
        /// </summary>
        public static bool SettingsShown { get; private set; }
        private static bool _grantedForSettings;

        [HarmonyPostfix, HarmonyPatch(typeof(SettingsDialog), "OnToggleSettings")]
        private static void SettingsToggled(bool __0)
        {
            if (!CoopBoat.IsActive) { SettingsShown = false; return; }
            if (__0 == SettingsShown) return;
            SettingsShown = __0;
            if (__0)
            {
                bool byP2 = CoopContext.IsExplicit && CoopContext.Current == Seat.P2;
                WinchCore.Log.Info($"[SplitScreen] settings shown by {(byP2 ? "P2" : "P1")} (paused={GameManager.Instance.IsPaused})");
                if (byP2 && !CoopInput.P2HasFocus) { CoopInput.GrantFocusToP2("settings"); _grantedForSettings = true; }
            }
            else
            {
                WinchCore.Log.Info("[SplitScreen] settings hidden");
                if (_grantedForSettings && !PausedBy.HasValue) CoopInput.ReleaseFocus("settings closed");
                _grantedForSettings = false;
            }
            CoopEventSystems.OnFocusChanged();
        }
    }
}
