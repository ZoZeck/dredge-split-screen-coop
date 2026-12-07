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
        private static int _unpausedFrame = -10, _grantedFrame;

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
                // Нажатие P2: отдаём ему ванильный набор и зовём тот же обработчик
                // игры от его имени. Ввод остаётся у P2 ещё ~15 кадров, даже если игра
                // паузу не поставила (у P2 открыто окно): если то же нажатие потом
                // обработает ванильный слушатель, пауза запишется за P2. Раньше ввод
                // возвращался P1 сразу — и пауза ставилась «от P1» (игра владельца).
                if (p2 != null && p2.Pause.WasPressed && UnityEngine.Time.frameCount - _unpausedFrame > 2 && gm.CanPause && !CoopInput.P2HasFocus && gm.PauseListener != null)
                {
                    CoopInput.GrantFocusToP2("pause");
                    _grantedForPause = true;
                    _grantedFrame = UnityEngine.Time.frameCount;
                    using (CoopContext.As(Seat.P2)) PausePressed(gm.PauseListener);
                }
                else if (_grantedForPause && !PausedBy.HasValue && UnityEngine.Time.frameCount - _grantedFrame > 15)
                {
                    // Игра паузу не поставила (например, нажатие закрыло окно) — ввод обратно P1.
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
            SettingsShown = false;
            _grantedForSettings = false;
        }

        // ------------------------------------------------ экран настроек

        /// <summary>
        /// Открыт экран настроек (SettingsDialog) — общий, на весь экран. Открывается он
        /// не только паузой: игра показывает его и без паузы (игровой тест 2026-12-07 —
        /// две рамки выбора и две подсказки «Режим игры», листали оба). Пока он открыт,
        /// своя система выбора P2 выключена, как на паузе; если открыл P2 — общее меню
        /// ведёт его геймпад.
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
