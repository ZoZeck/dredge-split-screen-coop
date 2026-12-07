using System;
using Object = UnityEngine.Object;
using System.Text;
using InControl;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Диагностика этапа 1: разводит ввод по двум геймпадам и показывает в логе,
    /// что стики двух наборов биндингов читаются независимо.
    /// </summary>
    public class SplitScreenBehaviour : MonoBehaviour
    {
        private const float LogIntervalSec = 0.5f;
        private const float Deadzone = 0.15f;

        private int _lastDeviceCount = -1;
        private float _nextLogTime;
        private bool _loggedSetupFailure;

        private static float _dumpAt = -1f;
        private static string _dumpReason;

        /// <summary>Снять дамп сцены через delaySec секунд.</summary>
        public static void RequestDump(string reason, float delaySec)
        {
            _dumpAt = Time.unscaledTime + delaySec;
            _dumpReason = reason;
        }

        private void Awake()
        {
            WinchCore.Log.Info("[SplitScreen] SplitScreenBehaviour.Awake()");
        }

        private void OnDestroy()
        {
            CoopInput.Teardown();
        }

        private bool _showFps;
        private float _fpsAccum, _fpsWorst, _fpsShown, _fpsWorstShown;
        private int _fpsFrames;

        private void FpsSample()
        {
            float dt = Time.unscaledDeltaTime;
            _fpsAccum += dt; _fpsFrames++; _fpsWorst = Mathf.Max(_fpsWorst, dt);
            if (_fpsAccum < 0.5f) return;
            _fpsShown = _fpsFrames / _fpsAccum;
            _fpsWorstShown = _fpsWorst * 1000f;
            if (_showFps) WinchCore.Log.Info($"[SplitScreen] fps {_fpsShown:F0} worst {_fpsWorstShown:F0}ms switch {CoopFields.Transitions} focused={Application.isFocused}");
            _fpsAccum = 0f; _fpsFrames = 0; _fpsWorst = 0f;
        }

        private void OnGUI()
        {
            if (!_showFps) return;
            GUI.Label(new Rect(10, 10, 400, 30), $"FPS {_fpsShown:F0}  (худший кадр {_fpsWorstShown:F0} мс)");
        }

        private float _padHintAt = -1f;

        /// <summary>Кооп-сохранение «вдвоём» — кооп включается сам, без F10.</summary>
        private float _readySince = -1f;

        private static readonly HarmonyLib.AccessTools.FieldRef<DockUI, bool> DockShowPending =
            HarmonyLib.AccessTools.FieldRefAccess<DockUI, bool>("isShowPending");
        private static readonly HarmonyLib.AccessTools.FieldRef<DockUI, System.Collections.Generic.List<GameObject>> DockButtons =
            HarmonyLib.AccessTools.FieldRefAccess<DockUI, System.Collections.Generic.List<GameObject>>("destinationButtonObjects");

        /// <summary>Игра «устоялась»: ролик и вступительный разговор закончились, у причала видны кнопки.</summary>
        private static float _playingSince = -1f;

        private static bool CoopStartReady(GameManager gm)
        {
            if (_playingSince < 0f) _playingSince = Time.unscaledTime;
            try
            {
                bool introPlayed = gm.SaveData == null || gm.SaveData.GetBoolVariable("played-intro-cinematic", false);
                var intro = Object.FindObjectOfType<IntroCinematicLogic>();
                var director = intro != null ? HarmonyLib.AccessTools.Field(typeof(IntroCinematicLogic), "director").GetValue(intro) as UnityEngine.Playables.PlayableDirector : null;
                var brain = Camera.main != null ? Camera.main.GetComponent<Cinemachine.CinemachineBrain>() : null;
                var runner = gm.DialogueRunner;
                var dock = gm.Player.IsDocked ? Object.FindObjectOfType<DockUI>() : null;
                return CoopRules.CoopStartReady(
                    introPlayed,
                    director != null && director.state == UnityEngine.Playables.PlayState.Playing,
                    brain != null && brain.IsBlending,
                    runner != null && runner.IsDialogueRunning,
                    dock != null,
                    dock != null && DockShowPending(dock),
                    dock != null && DockButtons(dock) != null ? DockButtons(dock).Count : 0,
                    Time.unscaledTime - _playingSince);
            }
            catch (Exception e)
            {
                WinchCore.Log.Warn($"[SplitScreen] coop start check failed: {e.Message}");
                return true;
            }
        }

        private void CoopAutoStart()
        {
            if (!CoopSaves.IsCoop || CoopSession.Current != CoopSession.Players.Both || CoopSession.AutoStarted || CoopBoat.IsActive) return;
            var gm = GameManager.Instance;
            if (gm == null || gm.Player == null || !gm.IsPlaying) { _playingSince = -1f; return; }
            // Новая игра: ролик, затем вступительный разговор причала. Кооп — только
            // когда всё это позади и стоит полсекунды подряд: собранный посреди
            // вступления кооп копировал P2 скрытые компас и глаз паники и запускал
            // вступление и у P2 (замечания 19, 21, 2026-12-07).
            if (!CoopStartReady(gm)) { _readySince = -1f; return; }
            if (_readySince < 0f) _readySince = Time.unscaledTime;
            if (Time.unscaledTime - _readySince < 0.5f) return;
            if (!CoopInput.IsReady)
            {
                if (Time.unscaledTime > _padHintAt && GameEvents.Instance != null)
                {
                    _padHintAt = Time.unscaledTime + 10f;
                    GameEvents.Instance.TriggerNotification(NotificationType.ERROR, "Подключите второй геймпад — кооп начнётся сам.");
                }
                return;
            }
            CoopSession.AutoStarted = CoopBoat.TrySetup();
            WinchCore.Log.Info($"[SplitScreen] coop save: auto start -> {CoopSession.AutoStarted}");
        }

        private void Update()
        {
            // F8  — сравнить две лодки по всем множителям тяги и состоянию ригов.
            // F9  — снять дамп сцены вручную.
            // F10 — включить co-op (вторая лодка + разделённый экран).
            // F11 — выключить co-op.
            if (UnityEngine.Input.GetKeyDown(KeyCode.F8))
            {
                WinchCore.Log.Info("[SplitScreen] compare (F8): " + CoopBoat.CompareBoats());
                WinchCore.Log.Info("[SplitScreen] rigs (F8): " + CoopBoat.DescribeRigs());
                WinchCore.Log.Info("[SplitScreen] context (F8): " + CoopContext.Stats.Snapshot());
            }
            if (UnityEngine.Input.GetKeyDown(KeyCode.F9)) RequestDump("F9", 0f);
            // F7 — счётчик FPS на экране (средний за полсекунды и худший кадр).
            if (UnityEngine.Input.GetKeyDown(KeyCode.F7)) _showFps = !_showFps;
            FpsSample();
            // F10/F11 — только для отладки: одиночная игра всегда одиночная, кооп
            // включается сам при загрузке кооп-сохранения (решение владельца 2026-12-07).
            if (UnityEngine.Input.GetKeyDown(KeyCode.F10) && !CoopSaves.IsCoop && !CoopTest.Active)
                WinchCore.Log.Info("[SplitScreen] F10 ignored: single-player save");
            else if (UnityEngine.Input.GetKeyDown(KeyCode.F10))
            {
                WinchCore.Log.Info($"[SplitScreen] F10 pressed; {CoopBoat.Describe()}");
                CoopBoat.TrySetup();
            }
            if (UnityEngine.Input.GetKeyDown(KeyCode.F11) && CoopBoat.IsActive && CoopTest.Active)
            {
                CoopBoat.Teardown();
            }

            if (_dumpAt >= 0f && Time.unscaledTime >= _dumpAt)
            {
                _dumpAt = -1f;
                SceneDump.Dump(_dumpReason);
            }

            CoopAutoStart();
            CoopBoat.Tick();
            CoopSaveBanner.Tick();
            CoopUi.Tick();
            CoopOwnership.Tick();
            CoopDockRefresh.Tick();
            CoopSolo.Tick();
            CoopAutorun.Tick();
            CoopPause.Tick();
            if (CoopBoat.IsActive) CoopBoatCollision.Tick();
            CoopSleep.Tick();
            CoopTest.Tick();
            TrackDevices();
            LogContextPeriodically();

            if (!CoopInput.IsReady)
            {
                if (CoopInput.TrySetup()) _loggedSetupFailure = false;
                return;
            }

            LogSticks();
        }

        private float _nextContextLog;

        /// <summary>
        /// Раз в 10 секунд, пока co-op активен, — счётчики контекста. По ним
        /// видно, срабатывает ли подмена синглтонов из игрового кода и не
        /// протекает ли стек областей (depth должен быть 0 между кадрами).
        /// </summary>
        private void LogContextPeriodically()
        {
            if (!CoopBoat.IsActive || Time.unscaledTime < _nextContextLog) return;
            _nextContextLog = Time.unscaledTime + 10f;
            WinchCore.Log.Info("[SplitScreen] context: " + CoopContext.Stats.Snapshot() + " | " + CoopEvents.Snapshot());
        }

        private void TrackDevices()
        {
            int count = InputManager.Devices?.Count ?? 0;
            if (count == _lastDeviceCount) return;
            _lastDeviceCount = count;
            LogDevices();

            // Устройство отвалилось — разводку надо собрать заново.
            if (CoopInput.IsReady && (CoopInput.Player2Device == null || !CoopInput.Player2Device.IsAttached))
            {
                WinchCore.Log.Warn("[SplitScreen] P2 device detached, tearing down split");
                CoopInput.Teardown();
            }
        }

        private void LogDevices()
        {
            var devices = InputManager.Devices;
            if (devices == null)
            {
                WinchCore.Log.Warn("[SplitScreen] InputManager.Devices == null");
                return;
            }

            var sb = new StringBuilder();
            sb.Append($"[SplitScreen] input devices: {devices.Count}");
            for (int i = 0; i < devices.Count; i++)
            {
                var d = devices[i];
                sb.Append($"\n    [{i}] \"{d.Name}\" style={d.DeviceStyle} class={d.DeviceClass} " +
                          $"attached={d.IsAttached} active={(InputManager.ActiveDevice == d)}");
            }
            WinchCore.Log.Info(sb.ToString());

            if (devices.Count < 2 && !_loggedSetupFailure)
            {
                WinchCore.Log.Info("[SplitScreen] waiting for a second input device before splitting input");
                _loggedSetupFailure = true;
            }
        }

        private void LogSticks()
        {
            if (Time.unscaledTime < _nextLogTime) return;

            Vector2 p1 = CoopInput.GetP1Move();
            Vector2 p2 = CoopInput.GetP2Move();
            if (p1.magnitude < Deadzone && p2.magnitude < Deadzone) return;

            _nextLogTime = Time.unscaledTime + LogIntervalSec;
            WinchCore.Log.Info($"[SplitScreen] move  P1=({p1.x:F2},{p1.y:F2})  P2=({p2.x:F2},{p2.y:F2})");

            if (!CoopBoat.IsActive) return;

            // Когда второй игрок шевелит стиком — показываем весь путь ввода,
            // от стика до скорости Rigidbody.
            if (p2.magnitude >= Deadzone)
                WinchCore.Log.Info($"[SplitScreen] P2 path: {CoopBoat.DiagnoseP2()}");

            // Оба стика отклонены примерно одинаково — момент, когда две лодки
            // сравнимы напрямую. Именно это показывает, чем отличается тяга.
            if (p1.magnitude >= 0.9f && p2.magnitude >= 0.9f)
            {
                WinchCore.Log.Info($"[SplitScreen] both sticks: {CoopBoat.CompareBoats()}");
                WinchCore.Log.Info($"[SplitScreen] both sticks rigs: {CoopBoat.DescribeRigs()}");
            }
        }
    }
}
