using System;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Sleep in co-op (project owner's decision, 2026-12-06): players sleep only when BOTH
    /// are docked (at any docks) and BOTH chose to sleep.
    ///
    /// In the game, sleep is the "Rest" option at a dock: RestDestinationUI.ShowMainUI
    /// shows the rest screen and calls TimeController.ForcefullyPassTime until
    /// 6 AM (message "feedback.pass-time-rest"); the screen closes when the
    /// time skip ends (OnTimeForcefullyPassingChanged).
    ///
    /// Here this becomes a "handshake":
    ///  - whoever chooses sleep first waits: time does not speed up, the rest screen stays open;
    ///    they get a notification "the other player must be at a dock" or "waiting
    ///    for the other player to choose sleep", the partner gets an invitation; reminders every
    ///    10 s;
    ///  - when the second player also chooses sleep and both are docked, time speeds up;
    ///    both rest screens close when it ends (the event is shared);
    ///  - "Leave" on the rest screen cancels the wait.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopSleep
    {
        public const string RestMessage = "feedback.pass-time-rest";
        public static readonly bool[] Wants = new bool[2];
        private static readonly float[] NextReminder = new float[2];
        private static Seat? _restSeat;
        // the night comes from sleeping together (not from some other time skip)
        private static bool _night;
        private static readonly bool[] _wasDown = new bool[2];

        /// <summary>Who last woke both players up (test diagnostics).</summary>
        public static string WokenBy = "";

        public static void Reset()
        {
            Wants[0] = Wants[1] = false;
            _restSeat = null;
            _night = false;
        }

        private static string PathOf(Transform t) => t == null ? "" : (t.parent == null ? t.name : PathOf(t.parent) + "/" + t.name);

        private static Player BoatOf(Seat s) => s == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
        private static Seat Other(Seat s) => s == Seat.P1 ? Seat.P2 : Seat.P1;
        private static bool Docked(Seat s) { var b = BoatOf(s); return b != null && b.IsDocked; }

        private static void Notify(Seat seat, NotificationType type, string text)
        {
            if (GameEvents.Instance == null) return;
            using (CoopContext.As(seat)) GameEvents.Instance.TriggerNotification(type, text);
        }

        // The rest screen runs on its owner's behalf (P1's or P2's half).
        [HarmonyPrefix, HarmonyPatch(typeof(RestDestinationUI), "ShowMainUI")]
        private static void ShowPrefix(RestDestinationUI __instance, out bool __state)
        {
            __state = CoopBoat.IsActive;
            if (!__state) return;
            _restSeat = CoopContext.OwnerOf(__instance) ?? CoopContext.Current;
            WinchCore.Log.Info($"[SplitScreen] sleep: rest screen {PathOf(__instance.transform)} owner={CoopContext.OwnerOf(__instance)} current={CoopContext.Current} -> {_restSeat}");
            CoopContext.Enter(_restSeat);
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(RestDestinationUI), "ShowMainUI")]
        private static Exception ShowFinalizer(Exception __exception, bool __state)
        {
            if (__state) { CoopContext.Exit(); _restSeat = null; }
            return __exception;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(TimeController), nameof(TimeController.ForcefullyPassTime))]
        private static bool PassTimePrefix(string __1)
        {
            if (!CoopBoat.IsActive || __1 != RestMessage) return true;
            var me = _restSeat ?? CoopContext.Current;
            var other = Other(me);
            if (CoopRules.SleepRequest((int)me, Wants, Docked(me), Docked(other)))
            {
                WinchCore.Log.Info($"[SplitScreen] sleep: both ready ({me} second) — night passes");
                _night = true;
                return true;
            }
            NextReminder[(int)me] = Time.unscaledTime + 10f;
            Remind(me);
            WinchCore.Log.Info($"[SplitScreen] sleep: {me} waits (partner docked={Docked(other)}, wants={Wants[(int)other]})");
            return false;
        }

        private static void Remind(Seat me)
        {
            var other = Other(me);
            if (!Docked(other))
            {
                Notify(me, NotificationType.ERROR, "Чтобы поспать, второй игрок должен быть у причала. Ждём его. Передумали — удерживайте B.");
                Notify(other, NotificationType.QUEST_UPDATED, "Напарник хочет спать: пришвартуйтесь у любого причала и выберите отдых.");
            }
            else
            {
                Notify(me, NotificationType.QUEST_UPDATED, "Ждём, пока второй игрок выберет отдых. Передумали — удерживайте B.");
                Notify(other, NotificationType.QUEST_UPDATED, "Напарник хочет спать: выберите отдых у причала.");
            }
        }

        [HarmonyPrefix, HarmonyPatch(typeof(RestDestinationUI), "OnLeavePressComplete")]
        private static void LeavePrefix(RestDestinationUI __instance)
        {
            if (!CoopBoat.IsActive) return;
            var seat = CoopContext.OwnerOf(__instance) ?? CoopContext.Current;
            if (Wants[(int)seat]) WinchCore.Log.Info($"[SplitScreen] sleep: {seat} left the rest screen — not waiting any more");
            Wants[(int)seat] = false;
        }

        /// <summary>Every frame: remind the waiting player every 10 s; the wait is cancelled if they leave the dock.</summary>
        public static void Tick()
        {
            if (!CoopBoat.IsActive) return;
            WakeTick();
            CoopRules.SleepTick(Wants, Docked(Seat.P1), Docked(Seat.P2));
            foreach (var s in new[] { Seat.P1, Seat.P2 })
            {
                int i = (int)s;
                if (!Wants[i]) continue;
                if (Time.unscaledTime >= NextReminder[i]) { NextReminder[i] = Time.unscaledTime + 10f; Remind(s); }
            }
        }

        /// <summary>
        /// The shared-sleep screen is shared; the game listens for "Wake up" (B) only on the gamepad
        /// of whoever went to bed second. Project owner's decision (2026-12-07): either player
        /// can stop the sleep, no matter who went to bed first. During a shared-sleep night,
        /// B is listened for on both gamepads.
        /// </summary>
        private static void WakeTick()
        {
            var gm = GameManager.Instance;
            if (!_night || gm == null || gm.Time == null) return;
            if (!gm.Time.IsTimePassingForcefully()) { _night = false; _wasDown[0] = _wasDown[1] = false; return; }
            foreach (var seat in new[] { Seat.P1, Seat.P2 })
            {
                bool pressed;
                using (CoopContext.As(seat))
                {
                    var a = gm.Input?.Controls?.GetPlayerAction(DredgeControlEnum.BACK);
                    // wake on B RELEASE: on press, the same B would reach "Cast off" on the
                    // dock screen that appears, and the boat would sail out to sea
                    bool down = a != null && (a.IsPressed || a.WasPressed);
                    pressed = !down && _wasDown[(int)seat];
                    _wasDown[(int)seat] = down;
                }
                if (!pressed) continue;
                _night = false;
                WokenBy = seat.ToString();
                WinchCore.Log.Info($"[SplitScreen] sleep: {seat} woke both up");
                using (CoopContext.As(seat)) gm.Time.StopForcefullyPassingTime();
                return;
            }
        }
    }
}
