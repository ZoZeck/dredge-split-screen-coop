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
        private void CoopAutoStart()
        {
            if (!CoopSaves.IsCoop || CoopSession.Current != CoopSession.Players.Both || CoopSession.AutoStarted || CoopBoat.IsActive) return;
            var gm = GameManager.Instance;
            if (gm == null || gm.Player == null || !gm.IsPlaying) return;
            // Новая игра начинается со вступительного разговора — кооп после него.
            var runner = gm.DialogueRunner;
            if (runner != null && runner.IsDialogueRunning) return;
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
