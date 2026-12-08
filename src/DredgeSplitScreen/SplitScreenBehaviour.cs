using System;
using Object = UnityEngine.Object;
using System.Text;
using InControl;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Stage 1 diagnostics: splits input between two gamepads and shows in the log
    /// that the sticks of the two binding sets are read independently.
    /// </summary>
    public class SplitScreenBehaviour : MonoBehaviour
    {
        private const float LogIntervalSec = 0.5f;

        private int _lastDeviceCount = -1;
        private float _nextLogTime;
        private bool _loggedSetupFailure;

#if COOPTEST
        private static float _dumpAt = -1f;
        private static string _dumpReason;

        /// <summary>Take a scene dump in delaySec seconds.</summary>
        public static void RequestDump(string reason, float delaySec)
        {
            _dumpAt = Time.unscaledTime + delaySec;
            _dumpReason = reason;
        }

#endif

        private void Awake()
        {
            WinchCore.Log.Info("[SplitScreen] SplitScreenBehaviour.Awake()");
        }

        // Quitting the game: Application.quitting doesn't arrive in DREDGE — the trace is closed here.
        private void OnApplicationQuit() => CoopTrace.Close();

        private void OnDestroy()
        {
            CoopInput.Teardown();
        }

#if COOPTEST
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

#endif

        private float _padHintAt = -1f;

        /// <summary>A "together" co-op save — co-op turns on by itself, without F10.</summary>
        private float _readySince = -1f;

        private static readonly HarmonyLib.AccessTools.FieldRef<DockUI, bool> DockShowPending =
            HarmonyLib.AccessTools.FieldRefAccess<DockUI, bool>("isShowPending");
        private static readonly HarmonyLib.AccessTools.FieldRef<DockUI, System.Collections.Generic.List<GameObject>> DockButtons =
            HarmonyLib.AccessTools.FieldRefAccess<DockUI, System.Collections.Generic.List<GameObject>>("destinationButtonObjects");

        /// <summary>The game has "settled": the cutscene and intro conversation are over, dock buttons are visible.</summary>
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
            // New game: a cutscene, then the dock's intro conversation. Co-op starts only
            // when all that is over and has held for half a second in a row: co-op assembled in
            // the middle of the intro copied the hidden compass and panic eye to P2 and started
            // the intro for P2 too (2026-12-07).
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
#if COOPTEST
            // Debug keys — only in the test build (-c Test).
            // F8  — compare the two boats by all thrust multipliers and rig state.
            // F9  — take a scene dump manually.
            // F10 — turn co-op on (second boat + split screen).
            // F11 — turn co-op off.
            if (UnityEngine.Input.GetKeyDown(KeyCode.F8))
            {
                WinchCore.Log.Info("[SplitScreen] compare (F8): " + CoopBoat.CompareBoats());
                WinchCore.Log.Info("[SplitScreen] rigs (F8): " + CoopBoat.DescribeRigs());
                WinchCore.Log.Info("[SplitScreen] context (F8): " + CoopContext.Stats.Snapshot());
            }
            if (UnityEngine.Input.GetKeyDown(KeyCode.F9)) RequestDump("F9", 0f);
            // F7 — on-screen FPS counter (average over half a second and the worst frame).
            if (UnityEngine.Input.GetKeyDown(KeyCode.F7)) _showFps = !_showFps;
            FpsSample();
            // F10/F11 are for debugging only: a single-player game is always single-player, co-op
            // turns on by itself when a co-op save loads (project owner's decision, 2026-12-07).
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

#endif
            CoopAutoStart();
            CoopBoat.Tick();
            CoopSaveBanner.Tick();
            CoopUi.Tick();
            CoopOwnership.Tick();
            CoopDockRefresh.Tick();
            CoopSolo.Tick();
#if COOPTEST
            CoopAutorun.Tick();
#endif
            CoopPause.Tick();
            if (CoopBoat.IsActive) CoopBoatCollision.Tick();
            CoopSleep.Tick();
#if COOPTEST
            CoopTest.Tick();
#endif
            TrackDevices();
            LogContextPeriodically();
            CoopTrace.Tick();

            if (!CoopInput.IsReady)
            {
                if (CoopInput.TrySetup()) _loggedSetupFailure = false;
                return;
            }

            LogSticks();
        }

        private float _nextContextLog;

        /// <summary>
        /// Every 10 seconds while co-op is active — context counters (into CoopTrace). They
        /// show whether the singleton swap fires from game code and whether
        /// the scope stack leaks (depth must be 0 between frames).
        /// </summary>
        private void LogContextPeriodically()
        {
            if (!CoopBoat.IsActive || Time.unscaledTime < _nextContextLog) return;
            _nextContextLog = Time.unscaledTime + 10f;
            CoopTrace.Note("context", CoopContext.Stats.Snapshot() + " | " + CoopEvents.Snapshot());
        }

        private void TrackDevices()
        {
            int count = InputManager.Devices?.Count ?? 0;
            if (count == _lastDeviceCount) return;
            _lastDeviceCount = count;
            LogDevices();

            // A device dropped off — the routing must be rebuilt.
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

        /// <summary>
        /// Both sticks pushed nearly all the way — a moment when the two boats can be compared
        /// directly: thrust multipliers and rigs go to the CoopTrace log (repeats are collapsed).
        /// CoopTrace itself logs P2's sticks and input path every 0.25 s.
        /// </summary>
        private void LogSticks()
        {
            if (Time.unscaledTime < _nextLogTime || !CoopBoat.IsActive) return;
            _nextLogTime = Time.unscaledTime + LogIntervalSec;
            Vector2 p1 = CoopInput.GetP1Move();
            Vector2 p2 = CoopInput.GetP2Move();
            if (p1.magnitude >= 0.9f && p2.magnitude >= 0.9f)
            {
                CoopTrace.Note("sticks", CoopBoat.CompareBoats());
                CoopTrace.Note("rigs", CoopBoat.DescribeRigs());
            }
        }
    }
}
