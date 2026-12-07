using System;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Сон в коопе (решение владельца 2026-12-06): спят, только когда ОБА у
    /// причала (любых) и ОБА выбрали сон.
    ///
    /// В игре сон — пункт «Отдых» у причала: RestDestinationUI.ShowMainUI
    /// показывает экран отдыха и зовёт TimeController.ForcefullyPassTime до
    /// 6 утра (сообщение "feedback.pass-time-rest"); экран закрывается, когда
    /// ускорение времени кончится (OnTimeForcefullyPassingChanged).
    ///
    /// Здесь это «рукопожатие»:
    ///  - выбравший сон первым ждёт: время не ускоряется, экран отдыха открыт;
    ///    ему — уведомление «второй игрок должен быть у причала» или «ждём,
    ///    пока второй выберет сон», напарнику — приглашение; напоминания раз
    ///    в 10 с;
    ///  - когда второй тоже выбирает сон и оба у причалов, время ускоряется —
    ///    экраны отдыха обоих закроются по его окончании (событие общее);
    ///  - «Уйти» с экрана отдыха отменяет ожидание.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopSleep
    {
        public const string RestMessage = "feedback.pass-time-rest";
        public static readonly bool[] Wants = new bool[2];
        private static readonly float[] NextReminder = new float[2];
        private static Seat? _restSeat;
        // ночь идёт от сна вдвоём (а не от другого ускорения времени)
        private static bool _night;
        private static readonly bool[] _wasDown = new bool[2];

        /// <summary>Кто последним разбудил обоих (диагностика теста).</summary>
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

        // Экран отдыха — от имени его владельца (половина P1 или P2).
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

        /// <summary>Каждый кадр: напоминание ждущему раз в 10 с; ожидание снимается, если он ушёл от причала.</summary>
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
        /// Экран сна вдвоём общий; «Проснуться» (B) игра слушает только на геймпаде
        /// того, кто лёг вторым. Решение владельца 2026-12-07: сон останавливает
        /// любой из двоих, не важно, кто лёг первым. Пока идёт ночь от сна вдвоём,
        /// B слушается на обоих геймпадах.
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
                    // будим по ОТПУСКАНИЮ B: по нажатию та же B доходила до «Отчалить» на
                    // появившемся экране причала, и лодка уходила в море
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
