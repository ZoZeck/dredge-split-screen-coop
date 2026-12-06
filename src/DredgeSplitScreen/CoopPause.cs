using System;
using HarmonyLib;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Пауза одна на двоих (решение владельца 2026-12-06): любой игрок ставит
    /// паузу — она у обоих, меню паузы одно; снять её может только тот, кто
    /// поставил.
    ///
    /// В игре паузу слушает один PauseListener, его действия pause/unpause
    /// построены на ванильном наборе биндингов (геймпад P1). Поэтому:
    ///  - P1 ставит паузу как в оригинале; ванильный набор остаётся у него —
    ///    меню листает и паузу снимает только P1, геймпад P2 туда не входит;
    ///  - P2 нажимает «пауза» на своём геймпаде — мод отдаёт ему ванильный
    ///    набор (CoopInput.GrantFocusToP2, геймпад P1 исключается) и вызывает
    ///    тот же PauseListener.OnPausePressComplete. Меню листает и паузу
    ///    снимает только P2. После снятия паузы набор возвращается P1.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopPause
    {
        /// <summary>Кто поставил паузу; null — паузы нет.</summary>
        public static Seat? PausedBy { get; private set; }
        private static bool _grantedForPause;
        private static int _unpausedFrame = -10;

        private static readonly Action<PauseListener> PausePressed =
            AccessTools.MethodDelegate<Action<PauseListener>>(AccessTools.Method(typeof(PauseListener), "OnPausePressComplete"), virtualCall: true);

        /// <summary>Каждый кадр из SplitScreenBehaviour.</summary>
        public static void Tick()
        {
            if (!CoopBoat.IsActive || !CoopInput.IsReady) return;
            var gm = GameManager.Instance;
            if (gm == null) return;

            if (!gm.IsPaused)
            {
                if (PausedBy.HasValue) OnUnpaused();
                var p2 = CoopInput.Player2Bindings;
                if (p2 != null && p2.Pause.WasPressed && UnityEngine.Time.frameCount - _unpausedFrame > 2 && gm.CanPause && !CoopInput.P2HasFocus && gm.PauseListener != null)
                {
                    CoopInput.GrantFocusToP2("pause");
                    _grantedForPause = true;
                    using (CoopContext.As(Seat.P2)) PausePressed(gm.PauseListener);
                    if (!gm.IsPaused)
                    {
                        // Пауза сейчас невозможна (открыто окно и т.п.) — фокус обратно.
                        CoopInput.ReleaseFocus("pause refused");
                        _grantedForPause = false;
                    }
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
            // Та же кнопка «пауза» в кадре снятия не должна снова её ставить.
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
        }
    }
}
