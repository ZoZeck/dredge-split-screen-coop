using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HarmonyLib;
using InControl;
using UnityEngine;
using UnityEngine.EventSystems;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Software InControl gamepad: the tester sets button and stick state,
    /// the device is attached via InputManager.AttachDevice and to the game
    /// is indistinguishable from a real one.
    /// </summary>
    internal class VirtualGamepad : InputDevice
    {
        public Vector2 StickL, StickR;
        private readonly HashSet<InputControlType> _held = new HashSet<InputControlType>();

        public static readonly InputControlType[] Buttons =
        {
            InputControlType.Action1, InputControlType.Action2, InputControlType.Action3, InputControlType.Action4,
            InputControlType.LeftBumper, InputControlType.RightBumper, InputControlType.LeftTrigger, InputControlType.RightTrigger,
            InputControlType.LeftStickButton, InputControlType.RightStickButton,
            InputControlType.DPadUp, InputControlType.DPadDown, InputControlType.DPadLeft, InputControlType.DPadRight,
            InputControlType.Start, InputControlType.Back, InputControlType.Menu, InputControlType.View,
            InputControlType.Select, InputControlType.Options,
        };

        public VirtualGamepad(string name) : base(name)
        {
            DeviceClass = InputDeviceClass.Controller;
            DeviceStyle = InputDeviceStyle.XboxOne;
            foreach (var t in new[] { InputControlType.LeftStickLeft, InputControlType.LeftStickRight, InputControlType.LeftStickUp,
                                      InputControlType.LeftStickDown, InputControlType.RightStickLeft, InputControlType.RightStickRight,
                                      InputControlType.RightStickUp, InputControlType.RightStickDown })
                AddControl(t, t.ToString());
            foreach (var b in Buttons) AddControl(b, b.ToString());
        }

        public void Set(InputControlType b, bool down) { if (down) _held.Add(b); else _held.Remove(b); }

        /// <summary>How many times the game turned on this gamepad's vibration (checks that the right one vibrates).</summary>
        public int Vibrations;
        public override void Vibrate(float leftMotor, float rightMotor)
        {
            if (leftMotor > 0f || rightMotor > 0f) Vibrations++;
            base.Vibrate(leftMotor, rightMotor);
        }
        public bool Held(InputControlType b) => _held.Contains(b);

        public override void Update(ulong updateTick, float deltaTime)
        {
            UpdateLeftStickWithValue(StickL, updateTick, deltaTime);
            UpdateRightStickWithValue(StickR, updateTick, deltaTime);
            foreach (var b in Buttons) UpdateWithState(b, _held.Contains(b), updateTick, deltaTime);
            Commit(updateTick, deltaTime);
        }
    }

    /// <summary>
    /// Co-op scenario tester: two virtual gamepads, commands from the
    /// autotest.txt file in the mod folder (the mod deletes it on start), screenshots,
    /// state snapshots, Unity error capture. Game saving is blocked in tests
    /// (SaveBlockPatch), so the user's save is not changed.
    ///
    /// Commands (one per line, # starts a comment):
    ///   wait S                     wait S seconds
    ///   coop                       enable co-op (F10)
    ///   stick P left|right X Y     stick position (held until the next command)
    ///   press P BTN [S]            press a button for S seconds (default 0.15)
    ///   hold P BTN / release P BTN
    ///   drive P poi|xz [X Z] T     autopilot to the nearest fishing spot / to a point, at most T s
    ///   shot LABEL                 screenshot to Logs/shots
    ///   state LABEL                state snapshot of both players to the log
    ///   dump LABEL / dumpfull LABEL   UiDump
    ///   bindings                   vanilla action bindings
    ///   log TEXT
    /// P is p1 or p2. BTN is A B X Y LB RB LT RT LS RS UP DOWN LEFT RIGHT START BACK MENU VIEW.
    /// </summary>
    internal static class CoopTest
    {
        public static bool Active { get; private set; }

        /// <summary>In tests the game writes saves (only to the -dssaves test folder).</summary>
        public static bool WritesOn;
        public static VirtualGamepad Pad1 { get; private set; }
        public static VirtualGamepad Pad2 { get; private set; }

        private static readonly List<string> Script = new List<string>();
        private static int _line;
        private static float _waitUntil = -1f;
        private static int _shotN;
        private static string _shotsDir;
        private static readonly Dictionary<string, float> ReleaseAt = new Dictionary<string, float>();

        // waiting for a condition
        private static Func<bool> _waitCond;
        private static string _waitName;
        private static float _waitCondUntil;

        // autopilot
        private static VirtualGamepad _drivePad;
        private static Player _driveBoat;
        private static Vector3 _driveTarget;
        private static float _driveUntil = -1f;

        // live mode: commands from live.txt in the mod folder until "end" arrives
        private static bool _live;
        private static float _nextLivePoll;

        /// <summary>Non-blocking boat autopilot: one per player (the go command).</summary>
        private sealed class Nav { public VirtualGamepad Pad; public Player Boat; public Vector3 Target; public float Until = -1f; public string Label; public float Radius = 6f; public Vector3 LastPos; public float LastMoveAt; public float ReverseUntil; public float NextLog; public List<Vector3> Path; public int PathIdx; public float NextScan; public bool AllowDamaged; public int LeavePhase; public float PhaseUntil; }
        private static readonly Nav[] Navs = { new Nav(), new Nav() };

        /// <summary>"Fisher": fishes like a human with a gamepad (see FisherStep).</summary>
        private sealed class Fisher { public bool On; public float Next; public HarvestPOI Poi; public int PlaceTries; public bool Full; public int Caught; public float Until; public string Only; }
        private static readonly Fisher[] Fishers = { new Fisher(), new Fisher() };

        /// <summary>D-pad button picking: move the selection frame until it lands on a button with this label/path, then A.</summary>
        private sealed class Picker { public string Want; public int Tries; public float Next; public bool Press = true; }
        private static readonly Picker[] Pickers = { null, null };

        // talk: while the player is in a conversation, press A (continue / first option)
        private static readonly float[] TalkUntil = { -1f, -1f };
        private static readonly float[] TalkNext = { 0f, 0f };

        public static int UnityErrors { get; private set; }
        private static readonly HashSet<string> SeenErrors = new HashSet<string>();

        // ================================================================ init

        public static void Init()
        {
            try
            {
                string dir = Path.GetDirectoryName(typeof(CoopTest).Assembly.Location) ?? ".";
                string path = Path.Combine(dir, "autotest.txt");
                if (!File.Exists(path)) return;
                foreach (var raw in File.ReadAllLines(path))
                {
                    var l = raw.Trim();
                    if (l.Length == 0 || l.StartsWith("#")) continue;
                    Script.Add(l);
                }
                File.Delete(path);
                Active = true;

                _shotsDir = Path.Combine(Application.dataPath, "..", "Logs", "shots");
                if (Directory.Exists(_shotsDir)) foreach (var f in Directory.GetFiles(_shotsDir, "*.png")) File.Delete(f);
                Directory.CreateDirectory(_shotsDir);

                Application.logMessageReceived += OnUnityLog;
                WinchCore.Log.Info($"[SplitScreen] TEST: on, {Script.Count} commands, saving is blocked");
            }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] TEST init failed: {e}"); }
        }

        private static void OnUnityLog(string msg, string stack, LogType type)
        {
            if (msg.Contains("[SplitScreen]")) return;
            if (type == LogType.Log || type == LogType.Warning)
            {
                // Yarn logs conversation progress as regular messages; show them too
                if (msg.IndexOf("dialog", StringComparison.OrdinalIgnoreCase) >= 0 || msg.Contains("node") || msg.Contains("Yarn") || msg.Contains("command"))
                    WinchCore.Log.Info($"[SplitScreen] TEST UNITY {type}: {(msg.Length > 300 ? msg.Substring(0, 300) : msg)}");
                return;
            }
            // Known errors not from this mod, present without co-op too: the Winch mods menu
            // starts a coroutine on the hidden mods list when the pause menu opens.
            if (msg.Contains("game object 'ModsList' is inactive"))
            {
                WinchCore.Log.Info($"[SplitScreen] TEST UNITY known external {type}: {msg}");
                return;
            }
            if (Time.unscaledTime < _resetQuietUntil)
            {
                WinchCore.Log.Info($"[SplitScreen] TEST UNITY-RESET {type}: {(msg.Length > 300 ? msg.Substring(0, 300) : msg)}");
                return;
            }
            UnityErrors++;
            string key = msg.Length > 160 ? msg.Substring(0, 160) : msg;
            if (!SeenErrors.Add(key)) return;
            string st = stack == null ? "" : string.Join(" | ", stack.Split('\n').Take(6).Select(x => x.Trim()).ToArray());
            WinchCore.Log.Info($"[SplitScreen] TEST UNITY {type}: {msg} @@ {st}");
        }

        /// <summary>Virtual gamepads, as soon as InputManager is ready.</summary>
        private static void EnsurePads()
        {
            if (Pad1 != null || !InputManager.IsSetup) return;
            Pad1 = new VirtualGamepad("Virtual Pad P1");
            Pad2 = new VirtualGamepad("Virtual Pad P2");
            InputManager.AttachDevice(Pad1);
            InputManager.AttachDevice(Pad2);
            WinchCore.Log.Info($"[SplitScreen] TEST: virtual pads attached, devices now {InputManager.Devices.Count}");
        }

        // ================================================================ tick

        public static void Tick()
        {
            if (!Active) return;
            Application.runInBackground = true;
            // Release builds of the game disable the Unity logger; without this, engine
            // (and Yarn) errors never reach the handler and the test can't see them.
            if (!Debug.unityLogger.logEnabled)
            {
                Debug.unityLogger.logEnabled = true;
                WinchCore.Log.Info("[SplitScreen] TEST: Unity logger was disabled by the game, re-enabled");
            }
            NullWriteSaveStrategy.InstallIfNeeded();
            EnsurePads();
            PerfSample();

            float now = Time.unscaledTime;
            foreach (var key in ReleaseAt.Where(kv => now >= kv.Value).Select(kv => kv.Key).ToList())
            {
                var parts = key.Split(':');
                Pad(parts[0])?.Set((InputControlType)Enum.Parse(typeof(InputControlType), parts[1]), false);
                ReleaseAt.Remove(key);
            }

            AutoFish(Seat.P1, now);
            AutoFish(Seat.P2, now);
            NavStep(Navs[0], now);
            NavStep(Navs[1], now);
            TalkStep(0, now);
            TalkStep(1, now);
            FisherStep(0, now);
            FisherStep(1, now);
            CamTrackStep(0);
            CamTrackStep(1);
            PickerStep(0, now);
            PickerStep(1, now);
            PollLive(now);

            if (_driveUntil > 0f) { DriveStep(now); return; }
            if (_waitCond != null)
            {
                bool ok = false;
                try { ok = _waitCond(); } catch { }
                if (!ok && now < _waitCondUntil) return;
                if (_expecting)
                {
                    if (ok) _expectPass++; else _expectFail++;
                    WinchCore.Log.Info($"[SplitScreen] TEST EXPECT {_waitName}: {(ok ? "PASS" : "FAIL")}");
                }
                else WinchCore.Log.Info($"[SplitScreen] TEST waitfor {_waitName}: {(ok ? "ok" : "TIMEOUT")}");
                _waitCond = null;
            }
            if (_waitUntil > now) return;
            if (Pad1 == null) return;

            while (_line < Script.Count && _waitUntil <= Time.unscaledTime && _driveUntil < 0f && _waitCond == null)
            {
                var cmd = Script[_line++];
                try { Exec(cmd); }
                catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] TEST command \"{cmd}\" failed: {e.Message}"); }
            }
            if (!_live && _line >= Script.Count && _waitUntil <= now && _driveUntil < 0f && _waitCond == null && Script.Count > 0)
            {
                WinchCore.Log.Info($"[SplitScreen] TEST: script finished, unity errors={UnityErrors}, expect pass={ExpectPass} fail={ExpectFail}");
                Script.Clear();
            }
        }

        private static VirtualGamepad Pad(string p) => p == "p1" ? Pad1 : p == "p2" ? Pad2 : null;

        private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

        private static InputControlType Btn(string b)
        {
            switch (b.ToUpperInvariant())
            {
                case "A": return InputControlType.Action1;
                case "B": return InputControlType.Action2;
                case "X": return InputControlType.Action3;
                case "Y": return InputControlType.Action4;
                case "LB": return InputControlType.LeftBumper;
                case "RB": return InputControlType.RightBumper;
                case "LT": return InputControlType.LeftTrigger;
                case "RT": return InputControlType.RightTrigger;
                case "LS": return InputControlType.LeftStickButton;
                case "RS": return InputControlType.RightStickButton;
                case "UP": return InputControlType.DPadUp;
                case "DOWN": return InputControlType.DPadDown;
                case "LEFT": return InputControlType.DPadLeft;
                case "RIGHT": return InputControlType.DPadRight;
                case "START": return InputControlType.Start;
                case "BACK": return InputControlType.Back;
                case "MENU": return InputControlType.Menu;
                case "VIEW": return InputControlType.View;
                default: return (InputControlType)Enum.Parse(typeof(InputControlType), b, true);
            }
        }

        private static void Exec(string cmd)
        {
            var a = cmd.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string op = a[0].ToLowerInvariant();
            WinchCore.Log.Info($"[SplitScreen] TEST > {cmd}");
            switch (op)
            {
                case "wait": _waitUntil = Time.unscaledTime + F(a[1]); break;
                case "coop": CoopBoat.TrySetup(); break;
                case "continue":
                    _waitName = "continue button";
                    _waitCondUntil = Time.unscaledTime + 90f;
                    // The button must stay up for 4 s: a click the moment it appears closes
                    // the title screen, but loading does not start (verified).
                    float seen = -1f;
                    _waitCond = () =>
                    {
                        var btn = Object.FindObjectOfType<ContinueOrNewButton>();
                        if (btn == null || !btn.isActiveAndEnabled) { seen = -1f; return false; }
                        if (seen < 0f) seen = Time.unscaledTime;
                        if (Time.unscaledTime - seen < 4f) return false;
                        AccessTools.Method(typeof(ContinueOrNewButton), "OnClick")?.Invoke(btn, null);
                        return true;
                    };
                    break;
                case "waitfor": _expecting = false; StartWaitFor(a, 30f); break;
                case "expect": _expecting = true; StartWaitFor(a, 5f); break;
                case "stick":
                {
                    var pad = Pad(a[1]);
                    var v = new Vector2(F(a[3]), F(a[4]));
                    if (a[2] == "left") pad.StickL = v; else pad.StickR = v;
                    break;
                }
                case "press":
                {
                    var b = Btn(a[2]);
                    Pad(a[1]).Set(b, true);
                    ReleaseAt[a[1] + ":" + b] = Time.unscaledTime + (a.Length > 3 ? F(a[3]) : 0.15f);
                    break;
                }
                case "hold":
                    // hold p2 X [sec]: hold a button; with a time, release after that many seconds
                    Pad(a[1]).Set(Btn(a[2]), true);
                    if (a.Length > 3) ReleaseAt[a[1] + ":" + Btn(a[2])] = Time.unscaledTime + F(a[3]);
                    break;
                case "release": Pad(a[1]).Set(Btn(a[2]), false); break;
                case "drive": StartDrive(a); break;
                case "teleport":
                    {
                        // teleport [p1|p2] [place name]: without p1/p2, P1's boat
                        var tpSeat = Seat.P1;
                        if (a.Length > 1 && (a[1] == "p1" || a[1] == "p2")) { tpSeat = a[1] == "p2" ? Seat.P2 : Seat.P1; a = a.Where((_, i) => i != 1).ToArray(); }
                        using var tpCtx = CoopContext.As(tpSeat);
                        var boat = tpSeat == Seat.P2 && CoopBoat.Secondary != null ? CoopBoat.Secondary : GameManager.Instance.Player;
                        var pois = Object.FindObjectsOfType<HarvestPOI>().Where(h => h != null && h.isActiveAndEnabled)
                            .OrderBy(h => Vector3.Distance(h.transform.position, boat.transform.position)).ToList();
                        foreach (var h in pois.Take(8)) WinchCore.Log.Info($"[SplitScreen] TEST poi \"{h.name}\" d={Vector3.Distance(h.transform.position, boat.transform.position):F1}");
                        var poi = pois.FirstOrDefault(h => a.Length < 2 || h.name.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) >= 0);
                        if (poi == null) break;
                        var dir = (boat.transform.position - poi.transform.position); dir.y = 0; dir = dir.normalized;
                        var target = poi.transform.position + dir * 0.5f; target.y = boat.transform.position.y;
                        var rb = boat.GetComponentInChildren<Rigidbody>();
                        if (rb != null) { rb.position = target; rb.velocity = Vector3.zero; }
                        boat.transform.position = target;
                        WinchCore.Log.Info($"[SplitScreen] TEST teleport -> \"{poi.name}\"");
                        var hh = boat.GetComponentInChildren<HarvestPOIHandler>(true) ?? Object.FindObjectOfType<HarvestPOIHandler>();
                        if (hh != null) { AccessTools.Method(typeof(HarvestPOIHandler), "Activate")?.Invoke(hh, new object[] { poi }); WinchCore.Log.Info("[SplitScreen] TEST teleport: harvest handler activated"); }
                    }
                    break;
                case "upgradewin":
                    {
                        // ship upgrade window without the shipwright's dock (an early save has no such option)
                        var uSeat = a.Length > 1 && a[1] == "p2" ? Seat.P2 : Seat.P1;
                        var uw = Object.FindObjectsOfType<UpgradeWindow>(true).FirstOrDefault(w => (CoopContext.OwnerOf(w) ?? Seat.P1) == uSeat);
                        if (uw == null) { WinchCore.Log.Warn($"[SplitScreen] TEST upgradewin {uSeat}: none"); break; }
                        using (CoopContext.As(uSeat)) uw.Show();
                        WinchCore.Log.Info($"[SplitScreen] TEST upgradewin {uSeat}: shown {uw.name}");
                    }
                    break;
                case "autofish": _autoFish[a[1] == "p2" ? 1 : 0] = a.Length < 3 || a[2] != "off"; break;
                case "shot": Shot(a.Length > 1 ? a[1] : "shot"); break;
                case "record":
                    {
                        // record <name> <sec> [fps] [width]: screen frames (with UI) to Logs/rec/<name>/, for GIFs
                        var dir = Path.Combine(Application.dataPath, "..", "Logs", "rec", a[1]);
                        if (Directory.Exists(dir)) Directory.Delete(dir, true);
                        Directory.CreateDirectory(dir);
                        var rec = new GameObject("CoopTestRecorder").AddComponent<FrameRecorder>();
                        rec.Dir = dir; rec.Seconds = F(a[2]);
                        rec.Fps = a.Length > 3 ? F(a[3]) : 12f;
                        rec.Width = a.Length > 4 ? int.Parse(a[4]) : 960;
                        WinchCore.Log.Info($"[SplitScreen] TEST record {a[1]}: {rec.Seconds:F0} s at {rec.Fps:F0} fps, width {rec.Width}");
                    }
                    break;
                case "resolution":
                    {
                        // resolution W H [full]: W×H window (or borderless fullscreen), to check the layout
                        int w = int.Parse(a[1]), h = int.Parse(a[2]);
                        var mode = a.Length > 3 && a[3] == "full" ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed;
                        Screen.SetResolution(w, h, mode);
                        WinchCore.Log.Info($"[SplitScreen] TEST resolution -> {w}x{h} {mode} (was {Screen.width}x{Screen.height})");
                    }
                    break;
                case "screen":
                    WinchCore.Log.Info($"[SplitScreen] TEST SCREEN {(a.Length > 1 ? a[1] : "")} {Screen.width}x{Screen.height} mode={Screen.fullScreenMode} desktop={Screen.currentResolution.width}x{Screen.currentResolution.height}");
                    break;
                case "state": WinchCore.Log.Info($"[SplitScreen] TEST STATE {(a.Length > 1 ? a[1] : "")}\n{State()}"); break;
                case "dump": UiDump.Write("test: " + (a.Length > 1 ? a[1] : ""), false); break;
                case "dumpfull": UiDump.Write("test: " + (a.Length > 1 ? a[1] : ""), true); break;
                case "bindings": LogBindings(); break;
                case "actions": LogActions(); break;
                case "prompts": LogPrompts(); break;
                case "dlgprobe": DialogueProbe(); break;
                case "hudprobe": HudProbe(); break;
                case "scaleprobe": ScaleProbe(); break;
                case "call":
                    {
                        var type = AccessTools.TypeByName(a[1]);
                        var objs = type == null ? new Object[0] : Object.FindObjectsOfType(type);
                        var target = objs.OfType<Component>().FirstOrDefault(c => c.gameObject.activeInHierarchy && (a.Length < 4 || PathOf(c.transform).Contains(a[3])));
                        var m = type == null ? null : AccessTools.Method(type, a[2]);
                        if (target == null || m == null) { WinchCore.Log.Warn($"[SplitScreen] TEST call: {a[1]}.{a[2]} not found"); break; }
                        m.Invoke(target, null);
                        WinchCore.Log.Info($"[SplitScreen] TEST call {a[1]}.{a[2]} on {PathOf(target.transform)}");
                    }
                    break;
                case "events":
                    {
                        var dl = Object.FindObjectOfType<DataLoader>();
                        var list = dl == null ? null : AccessTools.Field(typeof(DataLoader), "allWorldEvents")?.GetValue(dl) as System.Collections.IEnumerable;
                        var names = new List<string>();
                        if (list != null) foreach (var e in list) if (e is Object o && o != null) names.Add(o.name);
                        WinchCore.Log.Info("[SplitScreen] TEST EVENTS " + string.Join(", ", names));
                    }
                    break;
                case "terminal":
                    {
                        var seat = a[1] == "p2" ? Seat.P2 : Seat.P1;
                        string tcmd = string.Join(" ", a.Skip(2));
                        var tt = AccessTools.TypeByName("CommandTerminal.Terminal");
                        var shell = tt == null ? null : AccessTools.Property(tt, "Shell")?.GetValue(null);
                        var run = shell == null ? null : AccessTools.Method(shell.GetType(), "RunCommand", new[] { typeof(string) });
                        if (run == null) { WinchCore.Log.Warn("[SplitScreen] TEST terminal: no CommandShell"); break; }
                        using (CoopContext.As(seat)) run.Invoke(shell, new object[] { tcmd });
                        WinchCore.Log.Info($"[SplitScreen] TEST terminal {seat}: {tcmd}");
                    }
                    break;
                case "near":
                    {
                        var sb = new StringBuilder();
                        var b1 = CoopBoat.Primary; var b2 = CoopBoat.Secondary;
                        foreach (var we in Object.FindObjectsOfType<WorldEvent>())
                        {
                            var p = we.transform.position;
                            float d1 = b1 == null ? -1 : Vector3.Distance(p, b1.transform.position);
                            float d2 = b2 == null ? -1 : Vector3.Distance(p, b2.transform.position);
                            sb.Append($" {we.GetType().Name}@({p.x:F0},{p.z:F0}) dP1={d1:F0} dP2={d2:F0};");
                        }
                        WinchCore.Log.Info($"[SplitScreen] TEST NEAR {(a.Length > 1 ? a[1] : "")}{sb} | P1 dmg={HullDamage(Seat.P1)} P2 dmg={HullDamage(Seat.P2)} P1@({b1?.transform.position.x:F0},{b1?.transform.position.z:F0}) P2@({b2?.transform.position.x:F0},{b2?.transform.position.z:F0})");
                    }
                    break;
                case "threats":
                    {
                        // Threat data dump: world events and night monsters (for co-op balance analysis).
                        var sb = new StringBuilder();
                        string Simple(object o)
                        {
                            var parts = new List<string>();
                            for (var ty = o.GetType(); ty != null && ty != typeof(Object) && ty != typeof(object); ty = ty.BaseType)
                                foreach (var f in ty.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                                {
                                    var v = f.GetValue(o);
                                    if (v == null) continue;
                                    var ft = f.FieldType;
                                    if (ft.IsPrimitive || ft.IsEnum || ft == typeof(string)) parts.Add(f.Name + "=" + v);
                                    else if (v is System.Collections.IDictionary d) parts.Add(f.Name + "={" + string.Join(",", d.Keys.Cast<object>().Select(k => k + ":" + d[k])) + "}");
                                    else if (v is Object uo && uo != null) parts.Add(f.Name + "=" + uo.name);
                                    else if (v is System.Collections.ICollection c) parts.Add(f.Name + "#" + c.Count);
                                }
                            return string.Join(" ", parts);
                        }
                        var gm = GameManager.Instance;
                        sb.AppendLine("WorldEventChance=" + gm.GameConfigData.WorldEventChance);
                        var wem = Object.FindObjectOfType<WorldEventManager>();
                        if (wem != null) sb.AppendLine("WEM " + Simple(wem));
                        foreach (var e in gm.DataLoader.allWorldEvents) sb.AppendLine("EVENT " + e.name + " " + Simple(e));
                        foreach (var mm in Object.FindObjectsOfType<MonsterManager>())
                        {
                            sb.AppendLine("MM " + Simple(mm));
                            var cfgs = AccessTools.Field(typeof(MonsterManager), "monsterConfigs").GetValue(mm) as MonsterConfig[];
                            if (cfgs != null) foreach (var c in cfgs) sb.AppendLine("  CFG max=" + c.maxSpawned + " path#" + (c.path?.Length ?? 0) + " DATA " + (c.monsterData == null ? "null" : c.monsterData.name + " " + Simple(c.monsterData)));
                        }
                        foreach (var t in new[] { "GCMonsterManager", "DSMonsterManager", "TwistedStrandMonsterManager", "IceMonsterSpawner", "DSLittleMonsterSpawner", "CrocodileSpawner" })
                        {
                            var ty = AccessTools.TypeByName(t);
                            if (ty == null) continue;
                            foreach (var o in Object.FindObjectsOfType(ty, true)) sb.AppendLine("MGR " + t + " " + PathOf(((Component)o).transform) + " " + Simple(o));
                        }
                        foreach (var we in Resources.FindObjectsOfTypeAll<WorldEvent>())
                            if (we.gameObject.scene.IsValid()) sb.AppendLine("SCENE-EVENT " + we.GetType().Name + " " + PathOf(we.transform) + " active=" + we.gameObject.activeInHierarchy);
                        WinchCore.Log.Info("[SplitScreen] TEST THREATS" + System.Environment.NewLine + sb);
                    }
                    break;
                case "hitprobe":
                    {
                        // A real "monster hit" on the player's boat: a trigger with PlayerDetector
                        // and VariablePlayerDamager (like the night fish, rays, serpent) right on the boat.
                        var seat = a.Length > 1 && a[1] == "p2" ? Seat.P2 : Seat.P1;
                        var boat = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
                        _hitBefore = new[] { HullDamage(Seat.P1), HullDamage(Seat.P2) };
                        _vibBefore = new[] { Pad1?.Vibrations ?? 0, Pad2?.Vibrations ?? 0 };
                        _hitSeat = seat;
                        var go = new GameObject("CoopTestHitProbe");
                        go.SetActive(false);
                        go.transform.position = boat.transform.position;
                        // a small "hit": docked boats are 4 m apart, an 8 m one touched both
                        var box = go.AddComponent<BoxCollider>(); box.isTrigger = true; box.size = new Vector3(2.5f, 4f, 2.5f);
                        var rb = go.AddComponent<Rigidbody>(); rb.isKinematic = true; rb.useGravity = false;
                        var det = go.AddComponent<PlayerDetector>();
                        var dmg = go.AddComponent<VariablePlayerDamager>();
                        AccessTools.Field(typeof(VariablePlayerDamager), "playerDetectors").SetValue(dmg, new List<PlayerDetector> { det });
                        // hitprobe p1 [damage] [one]: one is like monsters with requireOneHealthToKill
                        AccessTools.Field(typeof(VariablePlayerDamager), "damagePoints").SetValue(dmg, a.Length > 2 ? int.Parse(a[2]) : 1);
                        AccessTools.Field(typeof(VariablePlayerDamager), "requireOneHealthToKill").SetValue(dmg, a.Length > 3 && a[3] == "one");
                        AccessTools.Field(typeof(VariablePlayerDamager), "oneHitOnly").SetValue(dmg, true);
                        // hit vibration, as with monsters (the game's VibrationData)
                        var vib = Resources.FindObjectsOfTypeAll<VibrationData>().FirstOrDefault(v => v.name.Contains("Attack")) ?? Resources.FindObjectsOfTypeAll<VibrationData>().FirstOrDefault();
                        AccessTools.Field(typeof(VariablePlayerDamager), "hitVibration").SetValue(dmg, vib);
                        AccessTools.Field(typeof(VariablePlayerDamager), "automaticallyAddListeners").SetValue(dmg, true);
                        // Layer: as on the game's real detectors; otherwise any layer that collides with the boat layer.
                        var hull = boat.GetComponentsInChildren<Collider>(true).FirstOrDefault(x => x.CompareTag("Player"));
                        int boatLayer = hull != null ? hull.gameObject.layer : boat.gameObject.layer;
                        var real = Object.FindObjectsOfType<PlayerDetector>(true).FirstOrDefault(x => x.gameObject != go);
                        int layer = real != null ? real.gameObject.layer : 0;
                        if (Physics.GetIgnoreLayerCollision(layer, boatLayer))
                            for (int l = 0; l < 32; l++) if (!Physics.GetIgnoreLayerCollision(l, boatLayer)) { layer = l; break; }
                        go.layer = layer;
                        if (hull != null) go.transform.position = hull.bounds.center;
                        WinchCore.Log.Info($"[SplitScreen] TEST HITPROBE hull={(hull == null ? "none" : PathOf(hull.transform))} trigger={hull?.isTrigger} boatLayer={LayerMask.LayerToName(boatLayer)} probeLayer={LayerMask.LayerToName(layer)} realDetector={(real == null ? "none" : PathOf(real.transform))}");
                        go.SetActive(true);
                        Object.Destroy(go, 3f);
                        WinchCore.Log.Info($"[SplitScreen] TEST HITPROBE {seat} before P1={_hitBefore[0]} P2={_hitBefore[1]}");
                    }
                    break;
                case "edge":
                    {
                        // edge <p1|p2> <soft|hard|home>: move the boat past the soft / hard world edge, or back.
                        var seat = a[1] == "p2" ? Seat.P2 : Seat.P1;
                        var boat = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
                        var be = Object.FindObjectOfType<BoundaryEnforcer>();
                        if (be == null || boat == null) { WinchCore.Log.Warn("[SplitScreen] TEST edge: no enforcer/boat"); break; }
                        if (a[2] == "home") { if (_edgeHome.HasValue) MoveBoat(boat, _edgeHome.Value); }
                        else
                        {
                            if (!_edgeHome.HasValue) _edgeHome = boat.transform.position;
                            float soft = (float)AccessTools.Field(typeof(BoundaryEnforcer), "mainSoftBoundaryRadius").GetValue(be);
                            float hard = (float)AccessTools.Field(typeof(BoundaryEnforcer), "mainHardBoundaryRadius").GetValue(be);
                            float r = a[2] == "hard" ? hard + 30f : (soft + hard) / 2f;
                            var dir = boat.transform.position - be.transform.position; dir.y = 0;
                            dir = dir.sqrMagnitude < 1f ? Vector3.right : dir.normalized;
                            var target = be.transform.position + dir * r; target.y = boat.transform.position.y;
                            MoveBoat(boat, target);
                            WinchCore.Log.Info($"[SplitScreen] TEST EDGE {seat} {a[2]} soft={soft:F0} hard={hard:F0} -> r={r:F0}");
                        }
                    }
                    break;
                case "together":
                    {
                        // together p2: place the player's boat 15 m from the partner.
                        var seat = a.Length > 1 && a[1] == "p1" ? Seat.P1 : Seat.P2;
                        var me = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
                        var mate = seat == Seat.P2 ? CoopBoat.Primary : CoopBoat.Secondary;
                        var target = mate.transform.position + mate.transform.right * 15f; target.y = me.transform.position.y;
                        MoveBoat(me, target);
                    }
                    break;
                case "camshot":
                    {
                        // camshot p1: render the player's camera to a texture and save it (without screen composition)
                        var cam = a[1] == "p2" ? CoopBoat.Cam2 : CoopBoat.Cam1;
                        var rt = new RenderTexture(960, 1080, 24);
                        var prevT = cam.targetTexture; var prevR = cam.rect;
                        cam.targetTexture = rt; cam.rect = new Rect(0, 0, 1, 1);
                        cam.Render();
                        var prevA = RenderTexture.active; RenderTexture.active = rt;
                        var tex = new Texture2D(960, 1080, TextureFormat.RGB24, false);
                        tex.ReadPixels(new Rect(0, 0, 960, 1080), 0, 0); tex.Apply();
                        RenderTexture.active = prevA;
                        cam.targetTexture = prevT; cam.rect = prevR;
                        var file = Path.Combine(_shotsDir, $"{++_shotN:D2}-camshot-{a[1]}.png");
                        File.WriteAllBytes(file, tex.EncodeToPNG());
                        Object.Destroy(tex); rt.Release(); Object.Destroy(rt);
                        WinchCore.Log.Info($"[SplitScreen] TEST camshot {Path.GetFileName(file)}");
                    }
                    break;
                case "camgrab":
                    {
                        // camgrab: in a normal frame, read and save the screen right after the P1 and P2 cameras render
                        int left = 2;
                        System.Action<UnityEngine.Rendering.ScriptableRenderContext, Camera> h = null;
                        h = (ctx, cam) =>
                        {
                            if (cam != CoopBoat.Cam1 && cam != CoopBoat.Cam2) return;
                            var tex = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
                            tex.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0); tex.Apply();
                            var file = Path.Combine(_shotsDir, $"{++_shotN:D2}-camgrab-after-{(cam == CoopBoat.Cam1 ? "p1" : "p2")}.png");
                            File.WriteAllBytes(file, tex.EncodeToPNG()); Object.Destroy(tex);
                            WinchCore.Log.Info($"[SplitScreen] TEST camgrab {Path.GetFileName(file)}");
                            if (--left == 0) UnityEngine.Rendering.RenderPipelineManager.endCameraRendering -= h;
                        };
                        UnityEngine.Rendering.RenderPipelineManager.endCameraRendering += h;
                    }
                    break;
                case "eofgrab":
                    new GameObject("CoopTestEofGrab").AddComponent<EofGrab>().File = Path.Combine(_shotsDir, $"{++_shotN:D2}-eofgrab.png");
                    break;
                case "savewrites":
                    // savewrites on|off: allow the game to write saves (only to the -dssaves test folder)
                    WritesOn = a.Length > 1 && a[1] == "on" && CoopSaves.TestRoot != null;
                    WinchCore.Log.Info($"[SplitScreen] TEST savewrites {(WritesOn ? "on" : "off")}");
                    break;
                case "vcams":
                    WinchCore.Log.Info($"[SplitScreen] TEST vcams P1={ActiveVcam(CoopBoat.Cam1 != null ? CoopBoat.Cam1 : Camera.main)?.name} P2={ActiveVcam(CoopBoat.Cam2)?.name}");
                    break;
                case "tutorial":
                    {
                        // tutorial <step number>: show the tutorial window for that step (as TutorialManager does), with coordinates
                        int ti = a.Length > 1 ? int.Parse(a[1]) : 0;
                        foreach (var tm in Object.FindObjectsOfType<TutorialManager>())
                        {
                            var data = AccessTools.Field(typeof(TutorialManager), "tutorialData").GetValue(tm) as TutorialData;
                            var popup = AccessTools.Field(typeof(TutorialManager), "tutorialPopup").GetValue(tm) as TutorialPopup;
                            if (data == null || popup == null || ti >= data.tutorialSteps.Count) continue;
                            var step = data.tutorialSteps[ti];
                            using (CoopContext.As(CoopContext.OwnerOf(tm) ?? Seat.P1))
                            {
                                AccessTools.Method(typeof(TutorialManager), "FormatString").Invoke(tm, new object[] { step });
                                popup.Show(step);
                            }
                            var rt = (RectTransform)popup.transform;
                            var cs = new Vector3[4]; rt.GetWorldCorners(cs);
                            WinchCore.Log.Info($"[SplitScreen] TEST tutorial {ti} {step.stepId} owner={CoopContext.OwnerOf(tm)} path={PathOf(popup.transform)} pos={step.position} amin={step.anchorMin} amax={step.anchorMax} pivot={step.pivot} screen x={cs[0].x:F0}..{cs[2].x:F0} y={cs[0].y:F0}..{cs[2].y:F0}");
                        }
                    }
                    break;
                case "unvisit":
                    // unvisit <node>: remove a conversation node from the visited ones (to check it gets recorded again)
                    GameManager.Instance.SaveData.visitedNodes.Remove(a[1]);
                    WinchCore.Log.Info($"[SplitScreen] TEST unvisit {a[1]}");
                    break;
                case "findtype":
                    {
                        // findtype <type>: all objects of this type (inactive too) with paths
                        var ft = AccessTools.TypeByName(a[1]);
                        var sb2 = new StringBuilder();
                        if (ft != null)
                            foreach (var o in Object.FindObjectsOfType(ft, true))
                                if (o is Component fc) sb2.Append($" ||{PathOf(fc.transform)} act={fc.gameObject.activeInHierarchy} owner={CoopContext.OwnerOf(fc)}");
                        WinchCore.Log.Info($"[SplitScreen] TEST FINDTYPE {a[1]}:{sb2}");
                    }
                    break;
                case "objinfo":
                    {
                        // objinfo <path part>: object components and the persistent listeners of their UnityEvents
                        string q = string.Join(" ", a.Skip(1));
                        var sb = new StringBuilder();
                        foreach (var t in Object.FindObjectsOfType<Transform>(true))
                        {
                            var path = PathOf(t);
                            if (path.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            sb.Append($" ||{path} act={t.gameObject.activeInHierarchy} sib={t.GetSiblingIndex()} comps=");
                            foreach (var c in t.GetComponents<Component>())
                            {
                                if (c == null) continue;
                                sb.Append(c.GetType().Name + ",");
                                foreach (var f in c.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                                    if (typeof(UnityEngine.Events.UnityEventBase).IsAssignableFrom(f.FieldType) && f.GetValue(c) is UnityEngine.Events.UnityEventBase ev)
                                        for (int k = 0; k < ev.GetPersistentEventCount(); k++)
                                            sb.Append($"[{f.Name}->{(ev.GetPersistentTarget(k) as Object)?.name}.{ev.GetPersistentMethodName(k)}]");
                            }
                        }
                        WinchCore.Log.Info($"[SplitScreen] TEST OBJINFO {q}" + sb);
                    }
                    break;
                case "snap":
                case "snapdiff":
                    {
                        // on/off snapshot of all scene objects and components; snapdiff shows what changed
                        var cur = new System.Collections.Generic.Dictionary<string, string>();
                        foreach (var t in Object.FindObjectsOfType<Transform>(true))
                        {
                            var key = PathOf(t) + "#" + t.GetInstanceID();
                            var st = t.gameObject.activeSelf ? "1" : "0";
                            foreach (var c in t.GetComponents<Behaviour>()) if (c != null) st += c.enabled ? "1" : "0";
                            foreach (var c in t.GetComponents<Renderer>()) if (c != null) st += c.enabled ? "R" : "r";
                            var cgp = t.GetComponent<CanvasGroup>(); if (cgp != null) st += $" cg={cgp.alpha:F2}";
                            var gr = t.GetComponent<UnityEngine.UI.Graphic>(); if (gr != null) st += $" ga={gr.color.a:F2}/{gr.canvasRenderer.GetAlpha():F2}";
                            if (t.name == "Boat1" && t.GetComponent<Renderer>() is Renderer br && br.sharedMaterial is Material bm)
                                for (int pi = 0; pi < bm.shader.GetPropertyCount(); pi++)
                                    if (bm.shader.GetPropertyType(pi) == UnityEngine.Rendering.ShaderPropertyType.Float || bm.shader.GetPropertyType(pi) == UnityEngine.Rendering.ShaderPropertyType.Range)
                                        st += $" {bm.shader.GetPropertyName(pi)}={bm.GetFloat(bm.shader.GetPropertyName(pi)):F2}";
                            cur[key] = st + " owner=" + (CoopContext.OwnerOf(t) ?.ToString() ?? "-");
                        }
                        if (a[0] == "snap") _snap = cur;
                        else if (_snap != null)
                        {
                            var sb = new StringBuilder();
                            int n = 0;
                            foreach (var kv in cur)
                                if (_snap.TryGetValue(kv.Key, out var old) && old != kv.Value && n++ < 120) sb.Append($" ||{kv.Key}: {old} -> {kv.Value}");
                            WinchCore.Log.Info($"[SplitScreen] TEST SNAPDIFF {n}" + sb);
                        }
                    }
                    break;
                case "movefar":
                    {
                        // movefar p2 600: move the player's boat to the nearest fishing spot at least 600 m from the other boat
                        var me = a[1] == "p2" ? CoopBoat.Secondary : CoopBoat.Primary;
                        var other = a[1] == "p2" ? CoopBoat.Primary : CoopBoat.Secondary;
                        float min = F(a[2]);
                        var poi = Object.FindObjectsOfType<HarvestPOI>(true)
                            .Where(h => h != null && Vector3.Distance(h.transform.position, other.transform.position) >= min)
                            .OrderBy(h => Vector3.Distance(h.transform.position, other.transform.position)).FirstOrDefault();
                        if (poi == null) { WinchCore.Log.Warn($"[SplitScreen] TEST movefar: no POI {min} m away"); break; }
                        var to = poi.transform.position + new Vector3(6f, 0f, 6f);
                        MoveBoat(me, new Vector3(to.x, me.transform.position.y, to.z));
                        WinchCore.Log.Info($"[SplitScreen] TEST movefar {a[1]} -> \"{poi.name}\" {Vector3.Distance(me.transform.position, other.transform.position):F0} m from the other boat");
                    }
                    break;
                case "movenear":
                    {
                        // movenear p2 DSLittleMonsterSpawner 15: move the boat to the first object of this type, 15 m to the side
                        var me = a[1] == "p2" ? CoopBoat.Secondary : CoopBoat.Primary;
                        var tt = AccessTools.TypeByName(a[2]);
                        var target = tt == null ? null : Object.FindObjectsOfType(tt, true).OfType<Component>().FirstOrDefault();
                        if (target == null) { WinchCore.Log.Warn($"[SplitScreen] TEST movenear: no {a[2]}"); break; }
                        float off = a.Length > 3 ? F(a[3]) : 10f;
                        var to = target.transform.position + new Vector3(off, 0f, 0f);
                        MoveBoat(me, new Vector3(to.x, me.transform.position.y, to.z));
                        WinchCore.Log.Info($"[SplitScreen] TEST movenear {a[1]} -> {a[2]} \"{target.name}\" at {target.transform.position}");
                    }
                    break;
                case "dsdiag":
                    foreach (var m in Object.FindObjectsOfType<DSLittleMonster>())
                    {
                        var pl = AccessTools.Field(typeof(DSLittleMonster), "player").GetValue(m) as Player;
                        var det = AccessTools.Field(typeof(DSLittleMonster), "playerDetectTransform").GetValue(m) as Transform;
                        var st = AccessTools.Field(typeof(DSLittleMonster), "currentState").GetValue(m);
                        object F_(string n) => AccessTools.Field(typeof(DSLittleMonster), n).GetValue(m);
                        var home = F_("homeAnchor") as Transform;
                        float homeToDet = home != null && det != null ? Vector3.Distance(home.position, det.position) : -1f;
                        string ray = "?";
                        if (det != null)
                        {
                            var dir = (det.position - m.transform.position).normalized;
                            int mask = (LayerMask)F_("layerMask");
                            ray = Physics.Raycast(m.transform.position, dir, out var hit, (float)F_("viewDistance"), mask) ? $"{hit.transform.name}[{hit.transform.tag}]" : "miss";
                        }
                        WinchCore.Log.Info($"[SplitScreen] TEST ds \"{m.name}\" state={st} mode={F_("currentGameMode")} supp={F_("suppressionTimer")} player={(pl == CoopBoat.Secondary ? "P2" : pl == CoopBoat.Primary ? "P1" : "?")} detect={(det == null ? "null" : det.IsChildOf(CoopBoat.Secondary.transform) ? "P2" : det.IsChildOf(CoopBoat.Primary.transform) ? "P1" : det.name)} homeToDet={homeToDet:F0}/max {F_("maxRange")} view={F_("viewDistance")} ray={ray} dP1={Vector3.Distance(m.transform.position, CoopBoat.Primary.transform.position):F0} dP2={Vector3.Distance(m.transform.position, CoopBoat.Secondary.transform.position):F0}");
                    }
                    break;
                case "live":
                    // live: further commands come from live.txt in the mod folder (appended to the scenario), until "end"
                    _live = true;
                    WinchCore.Log.Info("[SplitScreen] TEST live: reading commands from live.txt");
                    break;
                case "end":
                    _live = false;
                    break;
                case "go":
                    {
                        // go p2 x z [sec] | go p2 poi [sec] | go p2 dock [sec]: autopilot, does not wait; the scenario continues
                        var nav = Navs[a[1] == "p2" ? 1 : 0];
                        var other = Navs[a[1] == "p2" ? 0 : 1];
                        if (other.Boat == null) other.Boat = a[1] == "p2" ? (CoopBoat.Primary ?? GameManager.Instance.Player) : CoopBoat.Secondary;
                        nav.Pad = Pad(a[1]);
                        nav.Boat = a[1] == "p2" ? CoopBoat.Secondary : (CoopBoat.Primary ?? GameManager.Instance.Player);
                        if (nav.Boat == null) break;
                        float tmo = 120f;
                        if (a[2] == "to")
                        {
                            // go p2 to old-fort [sec]: to a dock by part of its id (docks)
                            var dp = Object.FindObjectsOfType<DockPOI>(true).FirstOrDefault(d =>
                                (AccessTools.Field(typeof(DockPOI), "dock").GetValue(d) as Dock)?.Data?.Id?.Contains(a[3]) == true);
                            if (dp == null) { WinchCore.Log.Warn($"[SplitScreen] TEST go: no dock {a[3]}"); break; }
                            nav.Target = dp.transform.position; nav.Label = a[3]; nav.Radius = 12f;
                            if (a.Length > 4) tmo = F(a[4]);
                            if (a.Length > 5) nav.Radius = F(a[5]);
                        }
                        else if (a[2] == "poi" || a[2] == "dock")
                        {
                            Component best = null; float bd = float.MaxValue;
                            var pool = a[2] == "poi"
                                ? Object.FindObjectsOfType<HarvestPOI>().Where(h => h != null && h.isActiveAndEnabled
                                      && !h.IsDredgePOI && !h.IsCrabPotPOI && h.Stock >= 1f   // rod fish
                                      && CanFishHere(a[1] == "p2" ? Seat.P2 : Seat.P1, h)      // the player's gear fits, the time fits
                                      && Vector3.Distance(h.transform.position, nav.Boat.transform.position) > 8f
                                      // not where the partner is heading or standing: two boats on one spot get in each other's way
                                      && !(other.Until > 0f && Vector3.Distance(h.transform.position, other.Target) < 20f)
                                      && !(other.Boat != null && Vector3.Distance(h.transform.position, other.Boat.transform.position) < 20f)).Cast<Component>()
                                : Object.FindObjectsOfType<DockPOI>().Cast<Component>();
                            foreach (var c0 in pool) { float d = Vector3.Distance(c0.transform.position, nav.Boat.transform.position); if (d < bd) { bd = d; best = c0; } }
                            if (best == null) { WinchCore.Log.Warn($"[SplitScreen] TEST go: no {a[2]}"); break; }
                            nav.Target = best.transform.position; nav.Label = best.name; nav.Radius = a[2] == "poi" ? 2.5f : 6f;
                            if (a.Length > 3) tmo = F(a[3]);
                        }
                        else { nav.Target = new Vector3(F(a[2]), 0f, F(a[3])); nav.Label = $"({a[2]},{a[3]})"; nav.Radius = a.Length > 5 ? F(a[5]) : 6f; if (a.Length > 4) tmo = F(a[4]); }
                        nav.Until = Time.unscaledTime + tmo;
                        nav.LastPos = nav.Boat.transform.position; nav.LastMoveAt = Time.unscaledTime; nav.ReverseUntil = 0f;
                        nav.Path = WaterRoute(nav.Boat.transform.position, nav.Target); nav.PathIdx = 0;
                        nav.AllowDamaged = a.Contains("damaged");
                        nav.LeavePhase = a.Contains("leave") ? 1 : 0;   // "go p2 20 -4 30 6 leave": leave the dock berth
                        nav.PhaseUntil = Time.unscaledTime + 4f;   // "go p1 to greater-marrow 90 3.5 damaged": get to repairs
                        WinchCore.Log.Info($"[SplitScreen] TEST go {a[1]} -> {nav.Label}, {Vector3.Distance(nav.Target, nav.Boat.transform.position):F0} m");
                    }
                    break;
                case "camtrack":
                    {
                        // camtrack p1 on|off [gain]: the right stick turns the player's camera toward the partner's boat by itself
                        int ci = a[1] == "p2" ? 1 : 0;
                        CamTrack[ci] = a[2] == "on";
                        CamGain[ci] = a.Length > 3 ? F(a[3]) : 1f;
                        if (!CamTrack[ci]) { var pd = Pad(a[1]); if (pd != null) pd.StickR = Vector2.zero; }
                        WinchCore.Log.Info($"[SplitScreen] TEST camtrack {a[1]} {a[2]}");
                    }
                    break;
                case "uiselect":
                case "uifocus":
                    {
                        // uiselect p2 <label or path part>: D-pad to the button, then A; uifocus does it without A
                        int pi = a[1] == "p2" ? 1 : 0;
                        Pickers[pi] = new Picker { Want = string.Join(" ", a.Skip(2)), Press = a[0] == "uiselect" };
                    }
                    break;
                case "fisher":
                    {
                        // fisher p2 [sec] | fisher p2 off: fish with the gamepad until the hold is full / time runs out
                        var f = Fishers[a[1] == "p2" ? 1 : 0];
                        f.On = !(a.Length > 2 && a[2] == "off");
                        f.Full = false; f.PlaceTries = 0; f.Poi = null; f.Next = 0f;
                        f.Until = Time.unscaledTime + (a.Length > 2 && a[2] != "off" ? F(a[2]) : 600f);
                        f.Only = a.Length > 3 ? a[3] : null;   // only this species (part of the spot name)
                        _autoFish[a[1] == "p2" ? 1 : 0] = f.On;
                        WinchCore.Log.Info($"[SplitScreen] TEST fisher {a[1]} {(f.On ? "on" : "off")}");
                    }
                    break;
                case "talk":
                    {
                        // talk p1 [sec]: while the player is in a conversation, press A every 1.2 s (does not wait)
                        int ti = a[1] == "p2" ? 1 : 0;
                        TalkUntil[ti] = Time.unscaledTime + (a.Length > 2 ? F(a[2]) : 90f);
                        TalkNext[ti] = Time.unscaledTime + 0.5f;
                    }
                    break;
                case "pois":
                    {
                        // pois p2 [n]: nearest fishing spots suitable for the player's gear, with coordinates
                        var seat = a[1] == "p2" ? Seat.P2 : Seat.P1;
                        var boat = seat == Seat.P2 ? CoopBoat.Secondary : (CoopBoat.Primary ?? GameManager.Instance.Player);
                        int n = a.Length > 2 ? int.Parse(a[2]) : 6;
                        var list = Object.FindObjectsOfType<HarvestPOI>().Where(h => h != null && h.isActiveAndEnabled && !h.IsDredgePOI && !h.IsCrabPotPOI && h.Stock >= 1f && CanFishHere(seat, h))
                            .OrderBy(h => Vector3.Distance(h.transform.position, boat.transform.position)).Take(n)
                            .Select(h => $"{h.name} at ({h.transform.position.x:F0},{h.transform.position.z:F0}) {Vector3.Distance(h.transform.position, boat.transform.position):F0} m");
                        WinchCore.Log.Info($"[SplitScreen] TEST pois {a[1]}: " + string.Join(" | ", list));
                    }
                    break;
                case "settings":
                    {
                        // settings p2 on|off: the settings screen on the player's behalf (like the settings button, without pausing)
                        bool on = a.Length < 3 || a[2] != "off";
                        using (CoopContext.As(a[1] == "p2" ? Seat.P2 : Seat.P1))
                            ApplicationEvents.Instance.TriggerToggleSettings(on);
                    }
                    break;
                case "freediag":
                    {
                        var bb = a[1] == "p2" ? CoopBoat.Secondary : CoopBoat.Primary;
                        _freeDiag = true;
                        foreach (float off in new[] { 0f, 90f, 180f, 270f })
                        {
                            var dir = Quaternion.Euler(0f, off, 0f) * bb.transform.forward;
                            WinchCore.Log.Info($"[SplitScreen] TEST free {off}: {FreeDistance(bb, bb.transform.position + Vector3.up * 1.2f, dir, 18f):F1}");
                        }
                        _freeDiag = false;
                    }
                    break;
                case "asciimap":
                    {
                        // asciimap x0 z0 x1 z1 [step]: obstacle map for the boat ('#' land/rocks, '1'/'2' boats), north up
                        float x0 = F(a[1]), z0 = F(a[2]), x1 = F(a[3]), z1 = F(a[4]), st = a.Length > 5 ? F(a[5]) : 3f;
                        var bl = BoatLayer(CoopBoat.Primary);
                        var sb = new StringBuilder();
                        for (float z = z1; z >= z0; z -= st)
                        {
                            sb.Append($"{z,5:F0} ");
                            for (float x = x0; x <= x1; x += st)
                            {
                                char ch = '.';
                                if (CoopBoat.Primary != null && Flat(CoopBoat.Primary.transform.position - new Vector3(x, 0, z)) < st * 0.7f) ch = '1';
                                else if (CoopBoat.Secondary != null && Flat(CoopBoat.Secondary.transform.position - new Vector3(x, 0, z)) < st * 0.7f) ch = '2';
                                else
                                    foreach (var h in Physics.RaycastAll(new Vector3(x, 40f, z), Vector3.down, 80f, ~0, QueryTriggerInteraction.Ignore))
                                    {
                                        if (h.point.y < -0.8f || h.point.y > 30f) continue;
                                        if (Physics.GetIgnoreLayerCollision(bl, h.collider.gameObject.layer)) continue;
                                        if (h.collider.attachedRigidbody != null && h.collider.attachedRigidbody.GetComponentInParent<Player>() != null) continue;
                                        ch = '#'; break;
                                    }
                                sb.Append(ch);
                            }
                            sb.AppendLine();
                        }
                        WinchCore.Log.Info($"[SplitScreen] TEST ASCIIMAP x {x0}..{x1} step {st}" + System.Environment.NewLine + sb);
                    }
                    break;
                case "watermap":
                    {
                        // watermap: the autopilot water map as an image (land black, scanned gray, boats red)
                        BuildWaterGrid();
                        var tex = new Texture2D(GridN, GridN);
                        for (int i = 0; i < GridN; i++)
                            for (int j = 0; j < GridN; j++)
                                tex.SetPixel(i, j, _land[i, j] ? Color.black : !_water[i, j] ? new Color(0.4f, 0.3f, 0.2f) : _scanned[i, j] ? new Color(0.6f, 0.75f, 0.9f) : Color.white);
                        foreach (var b in new[] { CoopBoat.Primary, CoopBoat.Secondary }) if (b != null) { var c = Cell(b.transform.position); tex.SetPixel(c.Item1, c.Item2, Color.red); }
                        foreach (var dp in Object.FindObjectsOfType<DockPOI>(true)) { var c = Cell(dp.transform.position); tex.SetPixel(c.Item1, c.Item2, Color.green); }
                        tex.Apply();
                        File.WriteAllBytes(Path.Combine(_shotsDir, "watermap.png"), tex.EncodeToPNG());
                        WinchCore.Log.Info("[SplitScreen] TEST watermap written");
                    }
                    break;
                case "questinfo":
                    {
                        // questinfo <id>: offer conditions and quest steps (read only)
                        var qd = GameManager.Instance.QuestManager.GetQuestDataById(a[1]);
                        var sb = new StringBuilder();
                        string Dump(object o)
                        {
                            if (o == null) return "null";
                            var parts = new List<string>();
                            foreach (var f in o.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                            {
                                var v = f.GetValue(o);
                                string sv = v is Object uo ? (uo == null ? "null" : uo.name) : v is System.Collections.IEnumerable en && !(v is string) ? "[" + string.Join(",", en.Cast<object>().Select(x => x is Object ux ? ux?.name : x?.ToString())) + "]" : v?.ToString();
                                parts.Add($"{f.Name}={sv}");
                            }
                            return o.GetType().Name + "{" + string.Join(" ", parts) + "}";
                        }
                        if (qd != null)
                        {
                            sb.AppendLine("  offer: " + string.Join(" | ", (qd.offerConditions ?? new List<QuestStepCondition>()).Select(Dump)));
                            foreach (var st in qd.steps ?? new List<QuestStepData>())
                            {
                                string sh = "";
                                try { sh = st.shortActiveKey != null && !st.shortActiveKey.IsEmpty ? st.shortActiveKey.GetLocalizedString() : ""; } catch { }
                                sb.AppendLine($"  step {st.name}: {sh} :: " + string.Join(" | ", (st.completeConditions ?? new List<QuestStepCondition>()).Select(Dump)));
                            }
                        }
                        WinchCore.Log.Info($"[SplitScreen] TEST QUESTINFO {a[1]}" + System.Environment.NewLine + sb);
                    }
                    break;
                case "yarnnode":
                    {
                        // yarnnode <name part>: dialogue node instructions (conditions, variables), read only
                        var dr = GameManager.Instance.DialogueRunner;
                        object yp = AccessTools.Field(dr.GetType(), "yarnProject")?.GetValue(dr) ?? AccessTools.Property(dr.GetType(), "YarnProject")?.GetValue(dr);
                        object program = yp == null ? null : (AccessTools.Property(yp.GetType(), "Program")?.GetValue(yp) ?? AccessTools.Method(yp.GetType(), "GetProgram")?.Invoke(yp, null));
                        var nodes = program == null ? null : AccessTools.Property(program.GetType(), "Nodes")?.GetValue(program) as System.Collections.IDictionary;
                        var sb = new StringBuilder();
                        if (nodes != null)
                            foreach (System.Collections.DictionaryEntry e in nodes)
                            {
                                var name = e.Key.ToString();
                                if (name.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) < 0) continue;
                                sb.AppendLine("  NODE " + name);
                                var ins = AccessTools.Property(e.Value.GetType(), "Instructions")?.GetValue(e.Value) as System.Collections.IEnumerable;
                                if (ins != null) foreach (var i0 in ins) { var t = i0.ToString(); if (a.Length > 2 || t.Contains("Variable") || t.Contains("JUMP") || t.Contains("CALL") || t.Contains("RUN_COMMAND") || t.Contains("PUSH_STRING")) sb.AppendLine("    " + t.Replace("\"opcode\": ", "").Replace("\"operands\": ", "").Replace("\"stringValue\": ", "").Replace("\"floatValue\": ", "")); }
                            }
                        else sb.Append($" (no program: yp={yp?.GetType().Name} program={program?.GetType().Name})");
                        WinchCore.Log.Info($"[SplitScreen] TEST YARN {a[1]}" + System.Environment.NewLine + sb);
                    }
                    break;
                case "fishmap":
                    {
                        // fishmap [species]: all fishing spots in the world (including culled ones): species, area, stock
                        var sb = new StringBuilder();
                        foreach (var h in Object.FindObjectsOfType<HarvestPOI>(true).OrderBy(h => h.name))
                        {
                            if (a.Length > 1 && h.name.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) < 0) continue;
                            sb.AppendLine($"  {h.name} @({h.transform.position.x:F0},{h.transform.position.z:F0}) dredge={h.IsDredgePOI} pot={h.IsCrabPotPOI}");
                        }
                        WinchCore.Log.Info("[SplitScreen] TEST FISHMAP" + System.Environment.NewLine + sb);
                    }
                    break;
                case "docks":
                    {
                        // docks: all docks, name and coordinates (read only)
                        var sb = new StringBuilder();
                        foreach (var dp in Object.FindObjectsOfType<DockPOI>(true))
                        {
                            var dock = AccessTools.Field(typeof(DockPOI), "dock").GetValue(dp) as Dock;
                            string nm = "";
                            try { nm = dock != null && dock.Data != null ? dock.Data.DockNameKey.GetLocalizedString() : ""; } catch { }
                            sb.AppendLine($"  {dp.name} '{nm}' id={dock?.Data?.Id} @({dp.transform.position.x:F0},{dp.transform.position.z:F0})");
                        }
                        WinchCore.Log.Info("[SplitScreen] TEST DOCKS" + System.Environment.NewLine + sb);
                    }
                    break;
                case "questdump":
                    {
                        // questdump [part]: all game quests: id, name, state, steps (read only)
                        string q = a.Length > 1 ? string.Join(" ", a.Skip(1)) : "";
                        var qm = GameManager.Instance.QuestManager;
                        var all = AccessTools.Field(typeof(QuestManager), "allQuests").GetValue(qm) as System.Collections.IDictionary;
                        var sb = new StringBuilder();
                        if (all != null)
                            foreach (System.Collections.DictionaryEntry e in all)
                            {
                                var qd = e.Value as QuestData;
                                string title = "";
                                try { title = qd.titleKey != null && !qd.titleKey.IsEmpty ? qd.titleKey.GetLocalizedString() : ""; } catch { }
                                string summary = "";
                                try { summary = qd.summaryKey != null && !qd.summaryKey.IsEmpty ? qd.summaryKey.GetLocalizedString() : ""; } catch { }
                                string line = $"{e.Key} [{qm.GetQuestStateById((string)e.Key)}] {title} :: {summary}";
                                if (q.Length > 0 && line.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                                sb.AppendLine("  " + line.Replace("\n", " "));
                            }
                        WinchCore.Log.Info("[SplitScreen] TEST QUESTS\n" + sb);
                    }
                    break;
                case "monsters":
                    // monsters: night fish: where they are, whom they target, what the detector sees
                    foreach (var mm in Object.FindObjectsOfType<MarrowMonster>())
                    {
                        var t = typeof(MarrowMonster);
                        var pl = AccessTools.Field(t, "player").GetValue(mm) as Player;
                        var sensor = AccessTools.Field(t, "sensor").GetValue(mm) as Component;
                        string det = "-";
                        string cfg = "";
                        if (sensor != null)
                        {
                            try
                            {
                                var objs = AccessTools.Property(sensor.GetType(), "DetectedObjects")?.GetValue(sensor) as System.Collections.IEnumerable;
                                if (objs != null) det = string.Join(",", objs.Cast<object>().Select(o => o is GameObject g ? PathOf(g.transform) : o?.ToString()));
                                foreach (var fn in new[] { "SensorRange", "DetectsOnLayers", "DetectionMode", "TagFilter", "EnableTagFilter", "IgnoreList" })
                                {
                                    var f = AccessTools.Field(sensor.GetType(), fn);
                                    var v = f?.GetValue(sensor);
                                    if (v is LayerMask lm) v = "0x" + lm.value.ToString("X");
                                    if (v is System.Collections.IEnumerable en && !(v is string)) v = string.Join("|", en.Cast<object>());
                                    if (f != null) cfg += $" {fn}={v}";
                                }
                            }
                            catch (Exception e) { det = e.Message; }
                        }
                        var p1 = CoopBoat.Primary; var p2 = CoopBoat.Secondary;
                        WinchCore.Log.Info($"[SplitScreen] TEST MONSTER {mm.name} @({mm.transform.position.x:F0},{mm.transform.position.z:F0}) target={(pl == null ? "null" : pl == p2 ? "P2" : pl == p1 ? "P1" : pl.name)} dP1={(p1 == null ? -1 : Vector3.Distance(p1.transform.position, mm.transform.position)):F0} dP2={(p2 == null ? -1 : Vector3.Distance(p2.transform.position, mm.transform.position)):F0} seek={AccessTools.Field(t, "shouldSeekPlayer").GetValue(mm)} detects={AccessTools.Field(t, "detectsPlayer")?.GetValue(mm)} attacking={AccessTools.Field(t, "isAttacking").GetValue(mm)} sensorDetected=[{det}]{cfg}");
                    }
                    break;
                case "interactdiag":
                    foreach (var seat in new[] { Seat.P1, Seat.P2 })
                    {
                        var ip = CoopInteractPoint.For(seat);
                        if (ip == null) { WinchCore.Log.Info($"[SplitScreen] TEST interact {seat}: none"); continue; }
                        var poi = AccessTools.Field(typeof(InteractPointUI), "currentPOI").GetValue(ip) as POI;
                        var cont = AccessTools.Field(typeof(InteractPointUI), "container").GetValue(ip) as GameObject;
                        var sr = ip.GetComponentsInChildren<SpriteRenderer>(true);
                        WinchCore.Log.Info($"[SplitScreen] TEST interact {seat}: go={ip.gameObject.activeInHierarchy} container={(cont != null && cont.activeInHierarchy)} poi={(poi == null ? "-" : poi.name)} pos={ip.transform.position} sprites=[{string.Join(",", sr.Select(r => $"{r.name}:{r.gameObject.activeInHierarchy}/L{r.gameObject.layer}/{(r.sprite == null ? "-" : r.sprite.name)}"))}]");
                    }
                    break;
                case "tooltipdiag":
                    foreach (var tu in new[] { CoopTooltip.P1, CoopTooltip.P2 })
                    {
                        if (tu == null) continue;
                        var area = AccessTools.Field(typeof(TooltipUI), "tooltipShowArea").GetValue(tu) as RectTransform;
                        var cur = AccessTools.Field(typeof(TooltipUI), "cachedCursorRef").GetValue(tu) as RectTransform;
                        var cont = AccessTools.Field(typeof(TooltipUI), "containerRect").GetValue(tu) as RectTransform;
                        var c4 = new Vector3[4]; area?.GetWorldCorners(c4);
                        var k4 = new Vector3[4]; cont?.GetWorldCorners(k4);
                        WinchCore.Log.Info($"[SplitScreen] TEST tooltip {CoopContext.OwnerOf(tu)}: area x={c4[0].x:F0}..{c4[2].x:F0} cursor={(cur == null ? "null" : cur.name + " x=" + cur.position.x.ToString("F0"))} box x={k4[0].x:F0}..{k4[2].x:F0} pivot={cont?.pivot} lastSplit={CoopTooltip.LastSplit:F0}");
                    }
                    break;
                case "stop":
                    { var nav = Navs[a[1] == "p2" ? 1 : 0]; if (nav.Pad != null) nav.Pad.StickL = Vector2.zero; nav.Until = -1f; }
                    break;
                case "status":
                    WinchCore.Log.Info("[SplitScreen] TEST STATUS " + LiveStatus());
                    break;
                case "moveby":
                    {
                        // moveby p2 800 0: shift the player's boat by (dx, dz) from where it is
                        var me = a[1] == "p2" ? CoopBoat.Secondary : CoopBoat.Primary;
                        var at = me.transform.position;
                        MoveBoat(me, new Vector3(at.x + F(a[2]), at.y, at.z + F(a[3])));
                        WinchCore.Log.Info($"[SplitScreen] TEST moveby {a[1]} -> {me.transform.position}");
                    }
                    break;
                case "moveto":
                    {
                        // moveto p2 80 -100: move the player's boat to point (x, z) instantly
                        var me = a[1] == "p2" ? CoopBoat.Secondary : CoopBoat.Primary;
                        MoveBoat(me, new Vector3(F(a[2]), me.transform.position.y, F(a[3])));
                    }
                    break;
                case "pose":
                    {
                        // pose p2 x z heading: boat to point (x, z), bow along the heading (degrees, 0 is north, +z)
                        var me = a[1] == "p2" ? CoopBoat.Secondary : CoopBoat.Primary;
                        MoveBoat(me, new Vector3(F(a[2]), me.transform.position.y, F(a[3])));
                        var rot = Quaternion.Euler(0f, F(a[4]), 0f);
                        var rb = me.GetComponentInChildren<Rigidbody>();
                        if (rb != null) { rb.rotation = rot; rb.angularVelocity = Vector3.zero; }
                        me.transform.rotation = rot;
                    }
                    break;
                case "heroshot":
                    {
                        // heroshot <name> W H cx cy cz tx ty tz fov: world frame from P1's camera at point c looking at point t, no UI
                        var cam = CoopBoat.Cam1;
                        int w = int.Parse(a[2]), h = int.Parse(a[3]);
                        var c = new Vector3(F(a[4]), F(a[5]), F(a[6])); var t = new Vector3(F(a[7]), F(a[8]), F(a[9]));
                        var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
                        var prevT = cam.targetTexture; var prevR = cam.rect; var prevF = cam.fieldOfView;
                        var prevP = cam.transform.position; var prevQ = cam.transform.rotation;
                        cam.transform.position = c; cam.transform.LookAt(t);
                        cam.fieldOfView = F(a[10]);
                        cam.targetTexture = rt; cam.rect = new Rect(0, 0, 1, 1);
                        cam.Render();
                        var prevA = RenderTexture.active; RenderTexture.active = rt;
                        var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
                        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0); tex.Apply();
                        RenderTexture.active = prevA;
                        cam.targetTexture = prevT; cam.rect = prevR; cam.fieldOfView = prevF;
                        cam.transform.SetPositionAndRotation(prevP, prevQ);
                        var file = Path.Combine(_shotsDir, $"{++_shotN:D2}-hero-{a[1]}.png");
                        File.WriteAllBytes(file, tex.EncodeToPNG());
                        Object.Destroy(tex); rt.Release();
                        WinchCore.Log.Info($"[SplitScreen] TEST heroshot {Path.GetFileName(file)}");
                    }
                    break;
                case "spawnmarrow":
                    {
                        // spawnmarrow p2: a Marrows night fish 40 m from the player's boat, but targeting P1 (as in the original).
                        var seat = a.Length > 1 && a[1] == "p2" ? Seat.P2 : Seat.P1;
                        var boat = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
                        var mm = Object.FindObjectOfType<MonsterManager>();
                        var cfgs = AccessTools.Field(typeof(MonsterManager), "monsterConfigs").GetValue(mm) as MonsterConfig[];
                        var cfg = cfgs[0];
                        var pos = boat.transform.position + boat.transform.forward * 40f;
                        var go = Object.Instantiate(cfg.monsterData.prefab, pos, Quaternion.identity);
                        var mon = go.GetComponent<MarrowMonster>();
                        mon.Init(cfg.monsterData, CoopBoat.Primary, cfg.path);
                        WinchCore.Log.Info($"[SplitScreen] TEST SPAWNMARROW near {seat} at ({pos.x:F0},{pos.z:F0})");
                    }
                    break;
                case "sanity":
                    {
                        // sanity p2 0.1: the player's panic (0 is insanity, 1 is calm).
                        var seat = a[1] == "p2" ? Seat.P2 : Seat.P1;
                        var boat = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
                        float v = float.Parse(a[2], CultureInfo.InvariantCulture);
                        AccessTools.Field(typeof(PlayerSanity), "_sanity").SetValue(boat.Sanity, v);
                        WinchCore.Log.Info($"[SplitScreen] TEST SANITY {seat}={v}");
                    }
                    break;
                case "env":
                    foreach (var cam in Camera.allCameras)
                    {
                        var ad = cam.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
                        object P(string n) { try { return ad == null ? null : AccessTools.Property(ad.GetType(), n)?.GetValue(ad); } catch (Exception e) { return "err:" + e.GetType().Name; } }
                        var st = P("volumeStack") as UnityEngine.Rendering.VolumeStack;
                        var ca = st == null ? null : st.GetComponent<UnityEngine.Rendering.Universal.ChromaticAberration>();
                        WinchCore.Log.Info($"[SplitScreen] TEST CAM {cam.name} depth={cam.depth} rect={cam.rect} mode={P("volumeFrameworkUpdateMode")} requiresUpdate={P("requiresVolumeFrameworkUpdate")} stack={(st != null)} stackCA={(ca == null ? -1f : ca.intensity.value):F2} post={(ad == null ? false : ad.renderPostProcessing)}");
                    }
                    WinchCore.Log.Info($"[SplitScreen] TEST ENV renders={CoopEnvironment.Renders[0]}/{CoopEnvironment.Renders[1]} ocean P1@({CoopEnvironment.LastOcean[0].x:F0},{CoopEnvironment.LastOcean[0].z:F0}) P2@({CoopEnvironment.LastOcean[1].x:F0},{CoopEnvironment.LastOcean[1].z:F0}) aberration P1={CoopEnvironment.LastAberration[0]:F2} P2={CoopEnvironment.LastAberration[1]:F2} fog P1={CoopEnvironment.LastFogColor[0]} P2={CoopEnvironment.LastFogColor[1]}");
                    break;
                case "tomodifier":
                    {
                        // tomodifier p2 Fog|Water: boat to the center of a zone with its own fog / water color.
                        var seat = a[1] == "p2" ? Seat.P2 : Seat.P1;
                        var boat = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
                        var t = AccessTools.TypeByName(a[2] + "PropertyModifier");
                        var mods = Object.FindObjectsOfType(t).Cast<Component>()
                            .OrderBy(m => Vector3.Distance(m.transform.position, boat.transform.position)).ToList();
                        var strength = AccessTools.Method(t, "GetProportionStrengthForPoint");
                        Component pick = null;
                        foreach (var m in mods)
                        {
                            var p = m.transform.position; p.y = boat.transform.position.y;
                            if ((float)strength.Invoke(m, new object[] { p }) > 0.9f) { pick = m; break; }
                        }
                        if (pick == null) { WinchCore.Log.Warn("[SplitScreen] TEST tomodifier: none strong at center"); break; }
                        var target = pick.transform.position; target.y = boat.transform.position.y;
                        MoveBoat(boat, target);
                        WinchCore.Log.Info($"[SplitScreen] TEST TOMODIFIER {seat} -> {PathOf(pick.transform)} ({target.x:F0},{target.z:F0})");
                    }
                    break;
                case "toghostrock":
                    {
                        // toghostrock p2: boat to the middle of the spawn distance from the nearest ghost rock.
                        var seat = a[1] == "p2" ? Seat.P2 : Seat.P1;
                        var boat = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
                        var mgr = Object.FindObjectOfType<GhostRockManager>();
                        var cfg = AccessTools.Field(typeof(GhostRockManager), "ghostRockConfig").GetValue(mgr) as GhostRockConfig;
                        var rocks = Object.FindObjectsOfType<GhostRock>(true).OrderBy(r => Vector3.Distance(r.transform.position, boat.transform.position)).ToList();
                        if (rocks.Count == 0) { WinchCore.Log.Warn("[SplitScreen] TEST toghostrock: no rocks"); break; }
                        var rock = rocks[0];
                        float r = (cfg.minDistanceThreshold + cfg.maxDistanceThreshold) / 2f;
                        var target = rock.transform.position + Vector3.right * r; target.y = boat.transform.position.y;
                        MoveBoat(boat, target);
                        WinchCore.Log.Info($"[SplitScreen] TEST TOGHOSTROCK {seat} rocks={rocks.Count} min={cfg.minDistanceThreshold} max={cfg.maxDistanceThreshold} night={cfg.spawnStartTime}-{cfg.spawnEndTime} -> ({target.x:F0},{target.z:F0})");
                    }
                    break;
                case "ghostrocks":
                    {
                        var st = CoopGhostRocks.Stats();
                        WinchCore.Log.Info($"[SplitScreen] TEST GHOSTROCKS appeared={CoopGhostRocks.Appeared} closestAppear={CoopGhostRocks.ClosestAppear:F0} shown={st.shown} nearestP1={st.nearestToP1:F0} nearestP2={st.nearestToP2:F0} time={GameManager.Instance.Time.Time:F2} sanity P1={CoopBoat.Primary.Sanity.CurrentSanity:F2} P2={CoopBoat.Secondary.Sanity.CurrentSanity:F2}");
                    }
                    break;
                case "lights":
                    {
                        var sb = new StringBuilder();
                        foreach (var l in Object.FindObjectsOfType<Light>(true))
                        {
                            var owner = CoopContext.OwnerOf(l);
                            if (owner == null && l.type == LightType.Directional) { sb.AppendLine($"  DIR {PathOf(l.transform)} en={l.enabled}/{l.gameObject.activeInHierarchy} i={l.intensity:F2} mask={l.cullingMask}"); continue; }
                            if (owner == null) continue;
                            sb.AppendLine($"  {owner} {PathOf(l.transform)} {l.type} en={l.enabled}/{l.gameObject.activeInHierarchy} i={l.intensity:F2} range={l.range:F0} mask={l.cullingMask} layer={LayerMask.LayerToName(l.gameObject.layer)}");
                        }
                        foreach (var r in new[] { CoopBoat.Primary, CoopBoat.Secondary })
                        {
                            var rend = r.GetComponentsInChildren<Renderer>(true).Where(x => x.enabled && x.gameObject.activeInHierarchy).Take(4);
                            foreach (var x in rend) sb.AppendLine($"  REND {PathOf(x.transform)} layer={LayerMask.LayerToName(x.gameObject.layer)} mat={x.sharedMaterial?.name} shader={x.sharedMaterial?.shader?.name}");
                        }
                        foreach (var cam in Camera.allCameras) sb.AppendLine($"  CAM {cam.name} mask={cam.cullingMask}");
                        WinchCore.Log.Info("[SplitScreen] TEST LIGHTS" + System.Environment.NewLine + sb);
                    }
                    break;
                case "perf":
                    {
                        // perf <label> <seconds>: average FPS, worst frame, field and scope switches per frame.
                        _perfLabel = a.Length > 1 ? a[1] : "";
                        _perfUntil = Time.unscaledTime + (a.Length > 2 ? float.Parse(a[2], CultureInfo.InvariantCulture) : 5f);
                        _perfFrames = 0; _perfWorst = 0f; _perfStart = Time.unscaledTime;
                        _perfTransitions = CoopFields.Transitions;
                        _perfSwitchTicks = CoopFields.SwitchTicks;
                        _perfEnvTicks = CoopEnvironment.Ticks;
                        _perfScopes = CoopContext.Stats.EnteredP1 + CoopContext.Stats.EnteredP2 + CoopContext.Stats.EnteredNone;
                    }
                    break;
                case "givefish":
                    {
                        // givefish p2 3: put fish into the player's hold.
                        var seat = a[1] == "p2" ? Seat.P2 : Seat.P1;
                        int n = a.Length > 2 ? int.Parse(a[2]) : 1;
                        var fish = AnyFishData();
                        int added = 0;
                        using (CoopContext.As(seat))
                            for (int k = 0; k < n; k++)
                                if (GameManager.Instance.SaveData.Inventory.FindSpaceAndAddObjectToGridData(fish, true, out _, null)) added++;
                        WinchCore.Log.Info($"[SplitScreen] TEST GIVEFISH {seat} {fish?.name} x{added} -> fish P1={FishCount(Seat.P1)} P2={FishCount(Seat.P2)}");
                    }
                    break;
                case "sellall":
                    {
                        // sellall p2: "sell all" at the open merchant on the player's behalf.
                        var seat = a[1] == "p2" ? Seat.P2 : Seat.P1;
                        using (CoopContext.As(seat))
                        {
                            var gm = GameManager.Instance.GridManager;
                            var list = AccessTools.Field(typeof(GridManager), "activeActionHandlers").GetValue(gm) as System.Collections.IEnumerable;
                            var h = list?.Cast<object>().FirstOrDefault(x => x is SellModeActionHandler);
                            if (h == null) { WinchCore.Log.Warn($"[SplitScreen] TEST sellall {seat}: no sell handler (market not open?)"); break; }
                            AccessTools.Method(typeof(SellModeActionHandler), "OnSellAllPressed", Type.EmptyTypes).Invoke(h, null);
                        }
                        WinchCore.Log.Info($"[SplitScreen] TEST SELLALL {seat} -> fish P1={FishCount(Seat.P1)} P2={FishCount(Seat.P2)} funds={GameManager.Instance.SaveData.Funds}");
                    }
                    break;
                case "repairall":
                    {
                        // repairall p1: "repair all" on the player's behalf (like RepairActionHandler.RepairAll).
                        var seat = a[1] == "p2" ? Seat.P2 : Seat.P1;
                        using (CoopContext.As(seat))
                        {
                            GameManager.Instance.ItemManager.RepairHullDamage(true);
                            GameManager.Instance.ItemManager.RepairAllItemDurability();
                        }
                        WinchCore.Log.Info($"[SplitScreen] TEST REPAIRALL {seat} -> damage P1={HullDamage(Seat.P1)} P2={HullDamage(Seat.P2)}");
                    }
                    break;
                case "notes":
                    _notesMark = new[] { NotesShown(Seat.P1), NotesShown(Seat.P2) };
                    WinchCore.Log.Info($"[SplitScreen] TEST NOTES P1={_notesMark[0]} P2={_notesMark[1]}");
                    break;
                case "nearmate":
                    {
                        // nearmate p2 12: place the player's boat N m in front of the partner's bow, facing it.
                        var seat = a[1] == "p2" ? Seat.P2 : Seat.P1;
                        var me = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
                        var mate = seat == Seat.P2 ? CoopBoat.Primary : CoopBoat.Secondary;
                        float dist = a.Length > 2 ? F(a[2]) : 12f;
                        var target = mate.transform.position + mate.transform.forward * dist; target.y = me.transform.position.y;
                        MoveBoat(me, target);
                        me.transform.rotation = Quaternion.LookRotation(mate.transform.position - target);
                        WinchCore.Log.Info($"[SplitScreen] TEST NEARMATE {seat} -> ({target.x:F1},{target.z:F1}) mateDocked={mate.IsDocked}");
                    }
                    break;
                case "reflfix":
                    CoopReflections.Enabled = a.Length < 2 || a[1] != "off";
                    WinchCore.Log.Info($"[SplitScreen] TEST REFLFIX {CoopReflections.Enabled}");
                    break;
                case "weather":
                    {
                        var wc = Object.FindObjectOfType<WeatherController>();
                        if (wc == null) { WinchCore.Log.Warn("[SplitScreen] TEST weather: none"); break; }
                        var sb = new StringBuilder();
                        var cur = AccessTools.Field(typeof(WeatherController), "currentWeatherData").GetValue(wc) as WeatherData;
                        var fb = AccessTools.Field(typeof(WeatherController), "_fallbackWeather").GetValue(wc) as WeatherData;
                        sb.Append($"current={cur?.name} permitted={(cur == null ? "" : AccessTools.Field(typeof(WeatherData), "permittedZones").GetValue(cur))} fallback={fb?.name} ");
                        foreach (var seat in new[] { Seat.P1, Seat.P2 })
                            using (CoopContext.As(seat)) sb.Append($"{seat}zone={GameManager.Instance.Player.PlayerZoneDetector.GetCurrentZone()} ");
                        foreach (var fn in new[] { "rainParticles", "snowParticles", "lightningParticles" })
                        {
                            var ps = AccessTools.Field(typeof(WeatherController), fn).GetValue(wc) as ParticleSystem;
                            sb.Append($"| {fn}={(ps == null ? "none" : PathOf(ps.transform))} owner={(ps == null ? null : CoopContext.OwnerOf(ps))} rate={(ps == null ? 0 : ps.emission.rateOverTimeMultiplier):F1} alive={(ps == null ? 0 : ps.particleCount)} ");
                        }
                        foreach (var ps in Object.FindObjectsOfType<ParticleSystem>(true))
                            if (ps.name.ToLowerInvariant().Contains("rain") || ps.name.ToLowerInvariant().Contains("snow"))
                                sb.Append($"| PS {PathOf(ps.transform)} owner={CoopContext.OwnerOf(ps)} ");
                        var pc = CoopWeather.ParticleCounts();
                        sb.Append($"| particles P1={pc.p1} P2={pc.p2} permitted P1={CoopWeather.Permitted[0]} P2={CoopWeather.Permitted[1]} ");
                        foreach (var wd in Resources.FindObjectsOfTypeAll<WeatherData>()) sb.Append($"| {wd.name}:{wd.permittedZones} rain={wd.Parameters?.hasRain} snow={wd.Parameters?.hasSnow}");
                        WinchCore.Log.Info("[SplitScreen] TEST WEATHER " + sb);
                    }
                    break;
                case "boatcolliders":
                    {
                        var sb = new StringBuilder();
                        foreach (var seat in new[] { Seat.P1, Seat.P2 })
                        {
                            var b = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
                            foreach (var c in b.GetComponentsInChildren<Collider>(true))
                                sb.AppendLine($"  {seat} {PathOf(c.transform)} {c.GetType().Name} trigger={c.isTrigger} enabled={c.enabled}/{c.gameObject.activeInHierarchy} layer={LayerMask.LayerToName(c.gameObject.layer)}({c.gameObject.layer}) tag={c.tag} rb={(c.attachedRigidbody == null ? "none" : PathOf(c.attachedRigidbody.transform))}");
                        }
                        var layers = new HashSet<int>();
                        foreach (var b in new[] { CoopBoat.Primary, CoopBoat.Secondary })
                            foreach (var c in b.GetComponentsInChildren<Collider>(true)) if (!c.isTrigger) layers.Add(c.gameObject.layer);
                        foreach (var l1 in layers) foreach (var l2 in layers)
                            sb.AppendLine($"  matrix {LayerMask.LayerToName(l1)}-{LayerMask.LayerToName(l2)} ignore={Physics.GetIgnoreLayerCollision(l1, l2)}");
                        int playerLayer = LayerMask.NameToLayer("Player");
                        foreach (var c in Object.FindObjectsOfType<Collider>(true))
                            if (c.gameObject.layer == playerLayer && CoopContext.OwnerOf(c) == null && !c.transform.IsChildOf(CoopBoat.Primary.transform) && !c.transform.IsChildOf(CoopBoat.Secondary.transform))
                                sb.AppendLine($"  WORLD on Player layer: {PathOf(c.transform)} trigger={c.isTrigger} active={c.gameObject.activeInHierarchy}");
                        WinchCore.Log.Info("[SplitScreen] TEST BOATCOLLIDERS" + System.Environment.NewLine + sb);
                    }
                    break;
                case "markhull":
                    _hitBefore = new[] { HullDamage(Seat.P1), HullDamage(Seat.P2) };
                    WinchCore.Log.Info($"[SplitScreen] TEST MARKHULL P1={_hitBefore[0]} P2={_hitBefore[1]}");
                    break;
                case "toinspect":
                    {
                        // toinspect p2: the player's boat to the nearest inspection spot with a camera (a buoy, etc.).
                        var seat = a[1] == "p2" ? Seat.P2 : Seat.P1;
                        var boat = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
                        // inspection spots with their own camera (the buoy at Greater Marrow, etc.)
                        var trig = Object.FindObjectsOfType<ConversationPOI>()
                            .Where(t => t.VCam != null)
                            .OrderBy(t => Vector3.Distance(t.transform.position, boat.transform.position)).FirstOrDefault();
                        if (trig == null) { WinchCore.Log.Warn("[SplitScreen] TEST toinspect: none"); break; }
                        _inspectVcam = trig.VCam;
                        var dir = boat.transform.position - trig.transform.position; dir.y = 0f;
                        dir = dir.sqrMagnitude < 0.01f ? Vector3.right : dir.normalized;
                        var target = trig.transform.position + dir * 4f; target.y = boat.transform.position.y;
                        MoveBoat(boat, target);
                        WinchCore.Log.Info($"[SplitScreen] TEST TOINSPECT {seat} -> {PathOf(trig.transform)} vcam={_inspectVcam.name}");
                    }
                    break;
                case "ability":
                    {
                        // ability p1|p2 <name>: use an ability on the player's behalf (without unlocking it in the save)
                        var abSeat = a[1] == "p2" ? Seat.P2 : Seat.P1;
                        _posMark = new[] { CoopBoat.Primary.transform.position, CoopBoat.Secondary.transform.position };
                        using (CoopContext.As(abSeat))
                        {
                            var mgr = GameManager.Instance.PlayerAbilities;
                            var map = AccessTools.Field(typeof(PlayerAbilityManager), "abilityMap").GetValue(mgr) as System.Collections.Generic.Dictionary<string, Ability>;
                            var ab = map?.FirstOrDefault(kv => kv.Key.IndexOf(a[2], StringComparison.OrdinalIgnoreCase) >= 0).Value;
                            if (ab == null) { WinchCore.Log.Warn($"[SplitScreen] TEST ability {abSeat}: no \"{a[2]}\" in [{string.Join(", ", map?.Keys ?? Enumerable.Empty<string>())}]"); break; }
                            bool ok = ab.Activate();
                            WinchCore.Log.Info($"[SplitScreen] TEST ability {abSeat} {ab.name} owner={CoopContext.OwnerOf(ab)} -> {ok}");
                        }
                    }
                    break;
                case "vis":
                    {
                        var sb = new StringBuilder();
                        foreach (var b in new[] { CoopBoat.Primary, CoopBoat.Secondary })
                        {
                            var proxy = b.BoatModelProxy;
                            int on = b.GetComponentsInChildren<Renderer>(false).Count(r => r.enabled);
                            var cam = b == CoopBoat.Primary ? CoopBoat.Cam1 : CoopBoat.Cam2;
                            var hullR = b.GetComponentsInChildren<Renderer>(false).Where(r => r.enabled).Take(3).Select(r => $"{r.name}@{LayerMask.LayerToName(r.gameObject.layer)}:{(cam != null && (cam.cullingMask & (1 << r.gameObject.layer)) != 0)}");
                            sb.Append($" {CoopContext.OwnerOf(b)} pos={b.transform.position:F0} proxy={(proxy == null ? "null" : proxy.gameObject.activeInHierarchy.ToString())} rend={on} [{string.Join(",", hullR)}] cam={(cam == null ? "-" : cam.transform.position.ToString("F0") + " en=" + cam.enabled + " rect=" + cam.rect)} immune={b.IsImmuneModeEnabled} move={b.Controller?.IsMovementAllowed};");
                        }
                        foreach (var bar in Object.FindObjectsOfType<AbilityBarUI>(true))
                        {
                            var cg = bar.GetComponentInParent<CanvasGroup>();
                            sb.Append($" bar {CoopContext.OwnerOf(bar)} active={bar.gameObject.activeInHierarchy} alpha={(cg == null ? 1f : cg.alpha):F2} rect={Expect.ScreenRectOf((RectTransform)bar.transform)};");
                        }
                        foreach (var b in new[] { CoopBoat.Primary, CoopBoat.Secondary })
                        {
                            var r = b.GetComponentsInChildren<Renderer>(false).FirstOrDefault(x => x.name == "Boat1");
                            if (r != null) sb.Append($" ||{CoopContext.OwnerOf(b)} Boat1 vis={r.isVisible} off={r.forceRenderingOff} rlm={r.renderingLayerMask} mats={string.Join("|", r.sharedMaterials.Select(m => m == null ? "null" : m.name + ":" + m.shader.name + (m.HasProperty("_Dissolve") ? " dis=" + m.GetFloat("_Dissolve") : "")))} mpb={r.HasPropertyBlock()} scale={r.transform.lossyScale} at={r.transform.position:F1} bounds={r.bounds.center:F1}/{r.bounds.size:F1}");
                        }
                        foreach (var bar in Object.FindObjectsOfType<AbilityBarUI>(true))
                            foreach (var g in bar.GetComponentsInChildren<UnityEngine.UI.Graphic>(true).Take(6))
                                sb.Append($" ||bar {CoopContext.OwnerOf(bar)} {g.name} act={g.gameObject.activeInHierarchy} en={g.enabled} a={g.color.a:F2} cra={g.canvasRenderer.GetAlpha():F2} cull={g.canvasRenderer.cull} rect={Expect.ScreenRectOf(g.rectTransform)}");
                        foreach (var t in Object.FindObjectsOfType<Transform>(true).Where(x => x.name == "TeleportEffect"))
                            foreach (var r in t.GetComponentsInChildren<Renderer>(true))
                                sb.Append($" ||FX {CoopContext.OwnerOf(t)} {PathOf(r.transform)} act={r.gameObject.activeInHierarchy} type={r.GetType().Name} layer={LayerMask.LayerToName(r.gameObject.layer)} pos={r.transform.position:F1} bounds={r.bounds.size:F1} q={r.sharedMaterial?.renderQueue} mat={r.sharedMaterial?.name}:{r.sharedMaterial?.shader?.name} parent={t.parent?.name}");
                        foreach (var cam in Camera.allCameras) sb.Append($" ||CAM {cam.name} depth={cam.depth} rect={cam.rect} pos={cam.transform.position:F0} rot={cam.transform.eulerAngles:F0} near={cam.nearClipPlane:F2} far={cam.farClipPlane:F0} fov={cam.fieldOfView:F1} mask={cam.cullingMask}");
                        var probe = new Rect(20, 35, 85, 85);
                        foreach (var g in Object.FindObjectsOfType<UnityEngine.UI.Graphic>(true))
                        {
                            if (!g.name.Contains("Icon") && !g.name.Contains("Ability") && !PathOf(g.transform).Contains("Ability")) continue;
                            var r = Expect.ScreenRectOf(g.rectTransform);
                            if (!r.Overlaps(probe) && !(r.Overlaps(new Rect(980, 35, 85, 85)))) continue;
                            sb.Append($" ||ICON {CoopContext.OwnerOf(g)} {PathOf(g.transform)} act={g.gameObject.activeInHierarchy} en={g.enabled} a={g.color.a:F2}/{g.canvasRenderer.GetAlpha():F2} rect={r} sprite={(g is UnityEngine.UI.Image im && im.sprite != null ? im.sprite.name : "-")}");
                        }
                        foreach (var ri in Object.FindObjectsOfType<UnityEngine.UI.RawImage>().Where(x => x.isActiveAndEnabled))
                            sb.Append($" ||RAW {PathOf(ri.transform)} tex={(ri.texture == null ? "-" : ri.texture.name + " " + ri.texture.GetType().Name)} a={ri.color.a:F2} rect={Expect.ScreenRectOf(ri.rectTransform)} sort={ri.canvas?.sortingOrder}");
                        foreach (var cm in Object.FindObjectsOfType<Camera>(true))
                            sb.Append($" ||ALLCAM {PathOf(cm.transform)} en={cm.enabled}/{cm.gameObject.activeInHierarchy} rt={(cm.targetTexture == null ? "-" : cm.targetTexture.name)} rect={cm.rect} mask={cm.cullingMask}");
                        foreach (var cv in Object.FindObjectsOfType<Canvas>().Where(x => x.isRootCanvas)) sb.Append($" ||CANVAS {cv.name} mode={cv.renderMode} cam={(cv.worldCamera == null ? "-" : cv.worldCamera.name)} plane={cv.planeDistance:F2}");
                        using (CoopContext.As(Seat.P1)) sb.Append($" layerP1={GameManager.Instance.Input.GetActiveActionLayer()}");
                        using (CoopContext.As(Seat.P2)) sb.Append($" layerP2={GameManager.Instance.Input.GetActiveActionLayer()}");
                        WinchCore.Log.Info("[SplitScreen] TEST VIS" + sb);
                    }
                    break;
                case "lang":
                    {
                        // lang de | lang ja-JP: switch the game language (as the settings menu does)
                        var loc = UnityEngine.Localization.Settings.LocalizationSettings.AvailableLocales.Locales
                            .FirstOrDefault(l => string.Equals(l.Identifier.Code, a[1], StringComparison.OrdinalIgnoreCase))
                            ?? UnityEngine.Localization.Settings.LocalizationSettings.AvailableLocales.Locales
                            .FirstOrDefault(l => l.Identifier.Code.StartsWith(a[1], StringComparison.OrdinalIgnoreCase));
                        if (loc == null) { WinchCore.Log.Warn($"[SplitScreen] TEST lang {a[1]}: no such locale"); break; }
                        UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocale = loc;
                        WinchCore.Log.Info($"[SplitScreen] TEST lang -> {loc.Identifier.Code} (mod texts {CoopMenu.Language()})");
                    }
                    break;
                case "modnote":
                    {
                        // modnote <text key> [p1|p2]: show a mod notification in the current language
                        var seat = a.Length > 2 && a[2] == "p2" ? Seat.P2 : Seat.P1;
                        using (CoopContext.As(seat)) GameEvents.Instance.TriggerNotification(NotificationType.QUEST_UPDATED, CoopMenu.Text(a[1]));
                        WinchCore.Log.Info($"[SplitScreen] TEST modnote {a[1]} {seat}");
                    }
                    break;
                case "gameversion":
                    // gameversion 9.9.9 | gameversion off: override the game version to test CoopVersionGate
                    CoopVersionGate.Override = a[1] == "off" ? null : a[1];
                    WinchCore.Log.Info($"[SplitScreen] TEST gameversion -> {CoopVersionGate.Current} supported={CoopVersionGate.Supported}");
                    break;
                case "p2file":
                    {
                        // p2file newer|garbage: corrupt the boat 2 file of the current co-op slot, as if
                        // a newer mod version wrote it (version 99 and an extra field) or it is broken
                        _p2FileSlot = CoopSaves.ActiveSlot();
                        string path = CoopSaves.P2Path(_p2FileSlot);
                        if (a[1] == "garbage") File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
                        else
                        {
                            object[] payload;
                            var bf = new System.Runtime.Serialization.Formatters.Binary.BinaryFormatter();
                            using (var fs = File.OpenRead(path)) payload = (object[])bf.Deserialize(fs);
                            var list = payload.ToList(); list[0] = 99; list.Add("field from the future");
                            using (var fs = File.Create(path)) bf.Serialize(fs, list.ToArray());
                        }
                        WinchCore.Log.Info($"[SplitScreen] TEST P2FILE {a[1]} -> {path}");
                    }
                    break;
                case "mark":
                    _mark = new[] { FishCount(Seat.P1), FishCount(Seat.P2), HullDamage(Seat.P1), HullDamage(Seat.P2) };
                    WinchCore.Log.Info($"[SplitScreen] TEST MARK fish P1={_mark[0]} P2={_mark[1]} damage P1={_mark[2]} P2={_mark[3]}");
                    break;
                case "focus":
                    {
                        var ft = AccessTools.Field(typeof(UIFocusObject), "targetObject");
                        var t1 = CoopFocus.P1 == null ? null : ft.GetValue(CoopFocus.P1) as GameObject;
                        var t2 = CoopFocus.P2 == null ? null : ft.GetValue(CoopFocus.P2) as GameObject;
                        WinchCore.Log.Info($"[SplitScreen] TEST FOCUS P1={(t1 == null ? "none" : PathOf(t1.transform))} P2={(t2 == null ? "none" : PathOf(t2.transform))}");
                    }
                    break;
                case "findtext":
                    {
                        // findtext <text part>: where such text (TMP) is on screen.
                        string q = string.Join(" ", a.Skip(1));
                        var sb = new StringBuilder();
                        var cs = new Vector3[4];
                        foreach (var tx in Object.FindObjectsOfType<TMPro.TMP_Text>())
                        {
                            if (tx.text == null || tx.text.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            tx.rectTransform.GetWorldCorners(cs);
                            var canvas = tx.canvas;
                            sb.AppendLine($"  \"{tx.text}\" {PathOf(tx.transform)} x={cs[0].x:F0}..{cs[2].x:F0} y={Screen.height - cs[2].y:F0} canvas={(canvas == null ? "?" : canvas.rootCanvas.name)} owner={CoopContext.OwnerOf(tx)}");
                        }
                        foreach (var tx in Object.FindObjectsOfType<UnityEngine.UI.Text>())
                            if (tx.text != null && tx.text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                            { tx.rectTransform.GetWorldCorners(cs); sb.AppendLine($"  UI.Text \"{tx.text}\" {PathOf(tx.transform)} x={cs[0].x:F0}..{cs[2].x:F0}"); }
                        foreach (var tr in Object.FindObjectsOfType<RectTransform>())
                        {
                            var n = tr.name.ToLowerInvariant();
                            if (!(n.Contains("timepass") || n.Contains("hourglass") || n.Contains("sleep") || n.Contains("passtime") || n.Contains("rest"))) continue;
                            tr.GetWorldCorners(cs);
                            sb.AppendLine($"  OBJ {PathOf(tr)} x={cs[0].x:F0}..{cs[2].x:F0} y={Screen.height - cs[2].y:F0}..{Screen.height - cs[0].y:F0} owner={CoopContext.OwnerOf(tr)} comps={string.Join(",", tr.GetComponents<Component>().Select(x => x.GetType().Name))}");
                        }
                        WinchCore.Log.Info("[SplitScreen] TEST FINDTEXT " + q + System.Environment.NewLine + sb);
                    }
                    break;
                case "section":
                    // section <name>: start of a scenario in a combined run (tools/run-all-tests.sh).
                    WinchCore.Log.Info($"[SplitScreen] TEST SECTION {string.Join(" ", a.Skip(1))}");
                    break;
                case "reset":
                    {
                        // Reset between scenarios without restarting the game: co-op is turned off,
                        // the save is dropped from memory (writing to disk is blocked in tests, so
                        // the disk has the original), the game goes to the main menu; the next
                        // scenario presses "Continue" and loads the original state.
                        foreach (var key in ReleaseAt.Keys.ToList())
                        {
                            var parts = key.Split(':');
                            Pad(parts[0])?.Set((InputControlType)Enum.Parse(typeof(InputControlType), parts[1]), false);
                        }
                        ReleaseAt.Clear();
                        _driveUntil = -1f;
                        foreach (var pad in new[] { Pad1, Pad2 })
                            if (pad != null) foreach (InputControlType b in Enum.GetValues(typeof(InputControlType))) { try { pad.Set(b, false); } catch { } }
                        // at the title LoadTitleFromGame does not reload the scene: close what the scenario left open
                        foreach (var d in Object.FindObjectsOfType<PopupDialog>()) Object.Destroy(d.gameObject);
                        CoopMenu.HideSlotWindow();
                        if (CoopBoat.IsActive) CoopBoat.Teardown();
                        var gm = GameManager.Instance;
                        if (gm != null && gm.IsPaused) gm.UnpauseAndDismissSettings();
                        Time.timeScale = 1f;
                        var sm = gm?.SaveManager;
                        int slot = sm == null ? -1 : (int)(AccessTools.Field(typeof(SaveManager), "activeSaveSlot")?.GetValue(sm) ?? -1);
                        if (sm != null && slot >= 0) AccessTools.Method(typeof(SaveManager), "RemoveInMemorySaveDataForSlot")?.Invoke(sm, new object[] { slot });
                        _edgeHome = null; _mark = null; _hitBefore = null; _notesMark = null; _inspectVcam = null;
                        CoopGhostRocks.Appeared = 0; CoopGhostRocks.ClosestAppear = float.MaxValue;
                        // the scene is unloaded and reloaded; game errors during these seconds are not about the test
                        // (Winch clears the item registries right in LoadTitleFromGame)
                        _resetQuietUntil = Time.unscaledTime + 25f;
                        // Scenarios that wrote saves (savewrites on): roll the test folder back to the original.
                        WritesOn = false;
                        CoopSaves.RestoreTestFolder();
                        gm?.Loader?.LoadTitleFromGame();
                        WinchCore.Log.Info($"[SplitScreen] TEST RESET (save slot {slot} dropped from memory, loading title)");
                    }
                    break;
                case "eventsof":
                    WinchCore.Log.Info($"[SplitScreen] TEST EVENTSOF P1={NameOf(CoopWorldEvents.EventOf(Seat.P1))} P2={NameOf(CoopWorldEvents.EventOf(Seat.P2))} near={CoopWorldEvents.BoatsNear()}");
                    break;
                case "hull":
                    WinchCore.Log.Info($"[SplitScreen] TEST HULL {(a.Length > 1 ? a[1] : "")} P1 damage={HullDamage(Seat.P1)} health={Health(Seat.P1)} P2 damage={HullDamage(Seat.P2)} health={Health(Seat.P2)}");
                    break;
                case "listbuttons":
                    {
                        var sb = new StringBuilder();
                        foreach (var sel in Object.FindObjectsOfType<UnityEngine.UI.Selectable>())
                            if (sel.isActiveAndEnabled) sb.AppendLine("  " + PathOf(sel.transform) + " interactable=" + sel.interactable);
                        WinchCore.Log.Info("[SplitScreen] TEST BUTTONS" + System.Environment.NewLine + sb);
                    }
                    break;
                case "clicktext":
                    {
                        // clicktext [p1|p2] <label part>: click a button with this label (p1/p2: only in that player's UI)
                        Seat? only = a.Length > 2 && (a[1] == "p1" || a[1] == "p2") ? (a[1] == "p2" ? Seat.P2 : Seat.P1) : (Seat?)null;
                        string q = string.Join(" ", a.Skip(only.HasValue ? 2 : 1));
                        var tx = Object.FindObjectsOfType<TMPro.TMP_Text>()
                            .FirstOrDefault(t => t.isActiveAndEnabled && t.text != null && t.text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 && t.GetComponentInParent<UnityEngine.UI.Selectable>() != null
                                                 && (!only.HasValue || (CoopContext.OwnerOf(t) ?? Seat.P1) == only.Value));
                        var sel = tx == null ? null : tx.GetComponentInParent<UnityEngine.UI.Selectable>();
                        if (sel == null) { WinchCore.Log.Warn($"[SplitScreen] TEST clicktext: no button \"{q}\""); break; }
                        using (CoopContext.As(only ?? CoopContext.OwnerOf(sel) ?? Seat.P1))
                        {
                            var es = EventSystem.current;
                            es?.SetSelectedGameObject(sel.gameObject);
                            ExecuteEvents.Execute(sel.gameObject, new BaseEventData(es), ExecuteEvents.submitHandler);
                        }
                        WinchCore.Log.Info($"[SplitScreen] TEST clicktext \"{q}\" -> {PathOf(sel.transform)}");
                    }
                    break;
                case "click":
                    {
                        string q = string.Join(" ", a.Skip(1));
                        var sel = Object.FindObjectsOfType<UnityEngine.UI.Selectable>()
                            .Where(x => x.isActiveAndEnabled && PathOf(x.transform).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                            .FirstOrDefault();
                        if (sel == null) { WinchCore.Log.Warn($"[SplitScreen] TEST click: no button \"{q}\""); break; }
                        // The click runs on behalf of the button's owner, like its gamepad through its own event system.
                        using (CoopContext.As(CoopContext.OwnerOf(sel) ?? Seat.P1))
                        {
                            var es = EventSystem.current;
                            es?.SetSelectedGameObject(sel.gameObject);
                            ExecuteEvents.Execute(sel.gameObject, new BaseEventData(es), ExecuteEvents.submitHandler);
                        }
                        WinchCore.Log.Info($"[SplitScreen] TEST click {PathOf(sel.transform)} as {CoopContext.OwnerOf(sel)}");
                    }
                    break;
                case "minigame":
                    CoopTestMinigame.Forced = a[1] == "off" ? (HarvestMinigameType?)null : (HarvestMinigameType)Enum.Parse(typeof(HarvestMinigameType), a[1]);
                    WinchCore.Log.Info($"[SplitScreen] TEST minigame -> {CoopTestMinigame.Forced}");
                    break;
                case "worldcam": WorldCam(a.Length > 1 && a[1] == "on"); break;
                case "ui":
                    {
                        bool on = a.Length > 1 && a[1] == "on";
                        if (!on) { _uiHidden.Clear(); foreach (var cv in Object.FindObjectsOfType<Canvas>()) if (cv.enabled && cv.renderMode != RenderMode.WorldSpace) { cv.enabled = false; _uiHidden.Add(cv); } }   // nested canvases too: co-op halves, tooltips, sleep, pause
                        else { foreach (var cv in _uiHidden) if (cv != null) cv.enabled = true; _uiHidden.Clear(); }
                        WinchCore.Log.Info($"[SplitScreen] TEST ui {(on ? "on" : "off")}");
                    }
                    break;
                case "layoutdump": LayoutDump(a.Length > 1 ? a[1] : ""); break;
                case "layoutof": LayoutOf(string.Join(" ", a.Skip(1))); break;
                case "slotinfo": WinchCore.Log.Info("[SplitScreen] TEST SLOTINFO mine=" + CoopMenu.SlotWindowId + " " + string.Join(" | ", Object.FindObjectsOfType<SaveSlotWindow>(true).Select(w => $"{w.GetInstanceID()} act={w.gameObject.activeInHierarchy} showing={w.IsShowing} scene={w.gameObject.scene.name} path={PathOf(w.transform)}"))); break;
                case "dockslots":
                {
                    var sb = new StringBuilder();
                    var slotsF = AccessTools.Field(typeof(DockPOI), "dockSlots");
                    foreach (var poi in Object.FindObjectsOfType<DockPOI>())
                    {
                        if (!(slotsF.GetValue(poi) is Transform[] slots)) continue;
                        if (Vector3.Distance(poi.transform.position, GameManager.Instance.Player.transform.position) > 80f) continue;
                        for (int i = 0; i < slots.Length; i++)
                            sb.AppendLine($"  {poi.name} slot {i}: ({slots[i].position.x:F1},{slots[i].position.z:F1})");
                    }
                    var sd = GameManager.Instance.SaveData;
                    WinchCore.Log.Info($"[SplitScreen] TEST DOCKSLOTS saveData dockId={sd.dockId} slot={sd.dockSlotIndex}{System.Environment.NewLine}{sb}");
                    break;
                }
                case "log": break;
                case "drag":
                {
                    var pl = GameManager.Instance?.Player;
                    var rb = pl == null ? null : pl.GetComponent<Rigidbody>();
                    var ui = GameManager.Instance?.UI;
                    WinchCore.Log.Info($"[SplitScreen] TEST DRAG {(a.Length > 1 ? a[1] : "")}: drag={(rb == null ? -1 : rb.drag)} vel={(rb == null ? -1 : rb.velocity.magnitude):F2} docked={pl?.IsDocked} windows={(ui == null ? "?" : string.Join(",", ui.ShowingWindowTypes))}");
                    break;
                }
                default: WinchCore.Log.Warn($"[SplitScreen] TEST: unknown command {op}"); break;
            }
        }

        // =========================================================== snapshot

        private static readonly List<Canvas> _uiHidden = new List<Canvas>();
        private static readonly Dictionary<Camera, (int mask, CameraClearFlags flags, Color bg)> _camSaved = new Dictionary<Camera, (int, CameraClearFlags, Color)>();

        /// <summary>The world is not drawn (black background), the UI stays, for cutting out elements.</summary>
        private static void WorldCam(bool on)
        {
            if (on)
            {
                foreach (var kv in _camSaved)
                    if (kv.Key != null) { kv.Key.cullingMask = kv.Value.mask; kv.Key.clearFlags = kv.Value.flags; kv.Key.backgroundColor = kv.Value.bg; }
                _camSaved.Clear();
            }
            else
                foreach (var cam in Camera.allCameras)
                {
                    if (!_camSaved.ContainsKey(cam)) _camSaved[cam] = (cam.cullingMask, cam.clearFlags, cam.backgroundColor);
                    cam.cullingMask = 0; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = Color.black;
                }
            WinchCore.Log.Info($"[SplitScreen] TEST worldcam {(on ? "on" : "off")}");
        }

        private static void Shot(string label)
        {
            string file = Path.Combine(_shotsDir, $"{++_shotN:D2}-{label}.png");
            ScreenCapture.CaptureScreenshot(file);
            WinchCore.Log.Info($"[SplitScreen] TEST shot {Path.GetFileName(file)}");
        }

        public static string State()
        {
            var sb = new StringBuilder();
            var gm = GameManager.Instance;
            void Boat(string name, Seat seat, Player p, UIController ui, EventSystem es)
            {
                if (p == null) { sb.AppendLine($"  {name}: no boat"); return; }
                var c = p.Controller;
                var rb = c == null ? null : c.GetComponent<Rigidbody>();
                var windows = ui == null ? null : AccessTools.Field(typeof(UIController), "showingWindowTypes")?.GetValue(ui) as System.Collections.IList;
                var sel = es == null ? null : es.currentSelectedGameObject;
                bool docked = false;
                try { using (CoopContext.As(seat)) docked = p.IsDocked; } catch { }
                var hack = p.GetComponentInChildren<PlayerFreezePositionHack>(true);
                object locked = hack == null ? "?" : AccessTools.Field(typeof(PlayerFreezePositionHack), "isLocked")?.GetValue(hack);
                sb.AppendLine($"  {name}: body drag={(rb == null ? 0 : rb.drag):F2} constraints={(rb == null ? "?" : rb.constraints.ToString())} " +
                              $"kinematic={(rb == null ? "?" : rb.isKinematic.ToString())} freezeHack.isLocked={locked} " +
                              $"moveAllowed={(c == null ? "?" : c.IsMovementAllowed.ToString())} inputMag={(c == null ? 0 : c.InputMagnitude):F2}");
                string stats = "?";
                try
                {
                    using (CoopContext.As(seat))
                    {
                        var st = gm.PlayerStats;
                        var bm = AccessTools.Field(typeof(PlayerController), "_baseMovementModifier")?.GetValue(c);
                        stats = $"stats={(st == null ? "null" : (ReferenceEquals(st, CoopBoatData.P2Stats) ? "P2" : "P1"))} " +
                                $"moveMod={st?.MovementSpeedModifier} monster={st?.AttachedMonsterMovementSpeedFactor} " +
                                $"baseSpeed={gm.GameConfigData.BasePlayerSpeed} baseMove={bm} ability={c?.AbilitySpeedModifier} mass={(rb == null ? 0 : rb.mass):F1}";
                    }
                }
                catch (Exception e) { stats = "stats err " + e.Message; }
                sb.AppendLine($"  {name}: {stats}");
                var amt = AccessTools.Field(typeof(PlayerController), "autoMoveTarget")?.GetValue(c) as Transform;
                var har = AccessTools.Field(typeof(PlayerController), "hasAutoRotateTarget")?.GetValue(c);
                var drg = AccessTools.Field(typeof(PlayerController), "defaultDrag")?.GetValue(c);
                sb.AppendLine($"  {name}: autoMove={(amt == null ? "null" : amt.name)} autoRotate={har} defaultDrag={drg} " +
                              $"velVec={(rb == null ? Vector3.zero : rb.velocity)} fwd={p.transform.forward} angVel={(rb == null ? 0 : rb.angularVelocity.magnitude):F2} " +
                              $"maxAngVel={(rb == null ? 0 : rb.maxAngularVelocity):F1} interp={(rb == null ? "?" : rb.interpolation.ToString())} " +
                              $"timeScale={Time.timeScale:F2} fixedDt={Time.fixedDeltaTime:F4}");
                sb.AppendLine($"  {name}: pos=({p.transform.position.x:F1},{p.transform.position.z:F1}) vel={(rb == null ? 0 : rb.velocity.magnitude):F1} " +
                              $"docked={docked} layer={CoopFields.ValueFor("ActionLayer", seat) ?? "?"} " +
                              $"windows=[{(windows == null ? "?" : string.Join(",", windows.Cast<object>().Select(o => o.ToString()).ToArray()))}] " +
                              $"harvesting={(ui == null ? "?" : AccessTools.Property(typeof(UIController), "IsHarvesting")?.GetValue(ui))} " +
                              $"selected={(sel == null ? "none" : sel.name)} " +
                              $"hold={CoopBoatData.Describe(seat)}");
            }
            Boat("P1", Seat.P1, CoopBoat.Primary, CoopSingletons.RawUiP1, CoopEventSystems.P1);
            Boat("P2", Seat.P2, CoopBoat.Secondary, CoopUi.P2Ui, CoopEventSystems.P2);
            sb.AppendLine($"  timeDriver={CoopTime.LastDriver} " +
                          $"time={(gm?.Time == null ? "?" : gm.Time.Time.ToString("F3"))} paused={gm?.IsPaused} timeScale={Time.timeScale:F2} " +
                          $"fps={1f / Mathf.Max(Time.unscaledDeltaTime, 0.0001f):F0} unityErrors={UnityErrors}");
            sb.Append($"  {CoopContext.Stats.Snapshot()} | {CoopEvents.Snapshot()}");
            return sb.ToString();
        }

        private static void LogBindings()
        {
            var v = CoopInput.Vanilla;
            if (v == null) return;
            var sb = new StringBuilder("[SplitScreen] TEST bindings:\n");
            foreach (var f in typeof(DredgeControlBindings).GetFields())
            {
                if (!(f.GetValue(v) is PlayerAction pa)) continue;
                var b = string.Join(", ", pa.Bindings.Select(x => x.Name).ToArray());
                sb.AppendLine($"  {f.Name}: {b}");
            }
            WinchCore.Log.Info(sb.ToString());
        }

        private static bool _expecting;
        public static int ExpectPass => _expectPass;
        public static int ExpectFail => _expectFail;
        private static int _expectPass, _expectFail;

        private static void StartWaitFor(string[] a, float defaultTimeout)
        {
            string what = a[1].ToLowerInvariant();
            float timeout = a.Length > 2 ? F(a[2]) : defaultTimeout;
            var gm = GameManager.Instance;
            Func<bool> c;
            // visited:<node>: the conversation node is recorded as visited (node name is case-sensitive)
            if (what.StartsWith("visited:"))
            {
                var node = a[1].Substring("visited:".Length);
                what = a[1];
                c = () => GameManager.Instance.SaveData.visitedNodes.Contains(node);
            }
            else
            switch (what)
            {
                case "game": c = () => GameManager.Instance != null && GameManager.Instance.Player != null && GameManager.Instance.IsPlaying && CoopInput.IsReady; break;
                case "p1harvest": c = () => Harvesting(Seat.P1); break;
                case "p2harvest": c = () => Harvesting(Seat.P2); break;
                case "p1noharvest": c = () => !Harvesting(Seat.P1); break;
                case "p2noharvest": c = () => !Harvesting(Seat.P2); break;
                case "p1undocked": c = () => !Docked(Seat.P1); break;
                case "p2undocked": c = () => !Docked(Seat.P2); break;
                case "p2free": c = () => BoatFree(Seat.P2); break;
                case "p1free": c = () => BoatFree(Seat.P1); break;
                case "p1frozen": c = () => !BoatFree(Seat.P1); break;
                case "p1docked": c = () => Docked(Seat.P1); break;
                case "p2docked": c = () => Docked(Seat.P2); break;
                case "running": c = () => GameManager.Instance != null && !GameManager.Instance.IsPaused && Time.timeScale > 0.5f; break;
                case "gamepad": c = () => Expect.Gamepad(Seat.P1) && Expect.Gamepad(Seat.P2); break;
                case "p1map": c = () => Expect.MapShowing(Seat.P1); break;
                case "p2map": c = () => Expect.MapShowing(Seat.P2); break;
                case "p1research": c = () => Expect.PopupInHalf<ResearchWindow>(Seat.P1); break;
                case "p1noresearch": c = () => !Object.FindObjectsOfType<ResearchWindow>(true).Any(w => (CoopContext.OwnerOf(w) ?? Seat.P1) == Seat.P1 && w.IsShowing); break;
                case "p2noresearch": c = () => !Object.FindObjectsOfType<ResearchWindow>(true).Any(w => CoopContext.OwnerOf(w) == Seat.P2 && w.IsShowing); break;
                case "p2research": c = () => Expect.PopupInHalf<ResearchWindow>(Seat.P2); break;
                case "p1upgrade": c = () => Expect.PopupInHalf<UpgradeWindow>(Seat.P1); break;
                case "p2upgrade": c = () => Expect.PopupInHalf<UpgradeWindow>(Seat.P2); break;
                case "p1noupgrade": c = () => !Object.FindObjectsOfType<UpgradeWindow>(true).Any(w => (CoopContext.OwnerOf(w) ?? Seat.P1) == Seat.P1 && w.IsShowing); break;
                case "p2noupgrade": c = () => !Object.FindObjectsOfType<UpgradeWindow>(true).Any(w => CoopContext.OwnerOf(w) == Seat.P2 && w.IsShowing); break;
                case "p1nomap": c = () => !Expect.MapShowing(Seat.P1); break;
                case "p1mapscrim": c = () => Expect.MapScrimCoversHalf(Seat.P1); break;
                case "p2mapscrim": c = () => Expect.MapScrimCoversHalf(Seat.P2); break;
                case "p1tooltip": c = () => Expect.TooltipShowing(CoopTooltip.P1); break;
                case "p2tooltip": c = () => Expect.TooltipShowing(CoopTooltip.P2); break;
                case "p1notooltip": c = () => !Expect.TooltipShowing(CoopTooltip.P1); break;
                case "p2notooltip": c = () => !Expect.TooltipShowing(CoopTooltip.P2); break;
                case "p1tooltipclear": c = () => Expect.TooltipClearOfCursor(CoopTooltip.P1); break;
                case "p2tooltipclear": c = () => Expect.TooltipClearOfCursor(CoopTooltip.P2); break;
                case "p1focus": c = () => Expect.FocusIn(CoopFocus.P1, "CoopHalf_P1"); break;
                case "p2focus": c = () => Expect.FocusIn(CoopFocus.P2, "GameCanvas_P2"); break;
                case "clockcenter": c = Expect.ClockCentered; break;
                case "p2notesclear": c = Expect.P2NotesClearOfClock; break;
                case "hitonlytarget": c = HitOnlyTarget; break;
                case "vibrateonlytarget": c = () => _vibBefore != null && (_hitSeat == Seat.P1
                    ? Pad1.Vibrations > _vibBefore[0] && Pad2.Vibrations == _vibBefore[1]
                    : Pad2.Vibrations > _vibBefore[1] && Pad1.Vibrations == _vibBefore[0]); break;
                case "bothdamaged": c = () => _hitBefore != null && HullDamage(Seat.P1) > _hitBefore[0] && HullDamage(Seat.P2) > _hitBefore[1]; break;
                case "near": c = CoopWorldEvents.BoatsNear; break;
                case "p2kept-newer": c = () => P2Kept("newer"); break;
                case "p2kept-unreadable": c = () => P2Kept("unreadable"); break;
                case "p1fishkept": c = () => _mark != null && FishCount(Seat.P1) == _mark[0]; break;
                case "p2fishkept": c = () => _mark != null && FishCount(Seat.P2) == _mark[1]; break;
                case "p1hullkept": c = () => _mark != null && HullDamage(Seat.P1) == _mark[2]; break;
                case "p2hullkept": c = () => _mark != null && HullDamage(Seat.P2) == _mark[3]; break;
                case "sleeping": c = () => GameManager.Instance.Time.IsTimePassingForcefully(); break;
                case "notsleeping": c = () => !GameManager.Instance.Time.IsTimePassingForcefully(); break;
                case "p1waitssleep": c = () => CoopSleep.Wants[0]; break;
                case "p2waitssleep": c = () => CoopSleep.Wants[1]; break;
                case "p2spawnclear": c = () => SpawnClear(CoopBoat.Secondary); break;
                case "p2startdocked": c = () => CoopStartDock.DockedSlot >= 0 && Docked(Seat.P2) && Docked(Seat.P1) && Vector3.Distance(CoopBoat.Primary.transform.position, CoopBoat.Secondary.transform.position) > 3f; break;
                case "p1teleported": c = () => Moved(Seat.P1) > 50f && Moved(Seat.P2) < 5f; break;
                case "p2teleported": c = () => Moved(Seat.P2) > 50f && Moved(Seat.P1) < 5f; break;
                // the partner's camera stays at its own boat (does not follow the teleport)
                case "coopon": c = () => CoopBoat.IsActive; break;
                case "menufocus": c = () =>
                    {
                        var go = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
                        return go != null && go.activeInHierarchy && go.GetComponentInParent<SaveSlotWindow>() != null;
                    }; break;
                case "coopoff": c = () => !CoopBoat.IsActive; break;
                case "title": c = () =>
                    {
                        var b = CoopMenu.CoopButton;
                        var sel = b != null ? b.GetComponent<UnityEngine.UI.Selectable>() : null;
                        var cg = b != null ? b.GetComponentInParent<CanvasGroup>() : null;
                        return sel != null && sel.isActiveAndEnabled && sel.IsInteractable() && (cg == null || cg.interactable);
                    }; break;
                case "p2savedock": c = () => CoopBoatData.SavedDockId != null && CoopStartDock.DockedSlot >= 0; break;
                case "soloboat2": c = () => CoopSession.Current == CoopSession.Players.SoloP2 && CoopBoatData.Parked1 != null; break;
                case "parked": c = () => CoopSolo.Parked != null; break;
                case "bannerdock": c = () => CoopSaveBanner.Shown == "dock"; break;
                case "bannersaved": c = () => CoopSaveBanner.Shown == "saved"; break;
                case "bannernone": c = () => CoopSaveBanner.Shown == ""; break;
                case "coopsaves": c = () => CoopSaves.IsCoop; break;
                case "versionblocked": c = () => CoopVersionGate.LastShown; break;
                case "singlesaves": c = () => !CoopSaves.IsCoop; break;
                case "slotwindow": c = () => CoopMenu.SlotWindowShowing; break;
                case "noslotwindow": c = () => !CoopMenu.SlotWindowShowing; break;
                case "settingsrowfits": c = () => SettingsRowFits(); break;
                case "p2dockcam": c = () => { var v = ActiveVcam(CoopBoat.Cam2); return v != null && v.name.IndexOf("Dock", StringComparison.OrdinalIgnoreCase) >= 0; }; break;
                case "mapstampsync":
                case "mapstampsempty":
                    // each open map has as many markers on screen as in the save (empty: none at all)
                    bool wantEmpty = what == "mapstampsempty";
                    c = () =>
                    {
                        int want = GameManager.Instance.SaveData.mapStamps.Count;
                        var shown = Object.FindObjectsOfType<MapWindow>().Where(w => w.IsShowing).ToList();
                        if (shown.Count < 2) return false;
                        foreach (var w in shown)
                        {
                            int have = w.GetComponentsInChildren<MapStamp>(false).Length;
                            if (have != want) { LogOnce($"[SplitScreen] TEST map {CoopContext.OwnerOf(w)} stamps {have} / saved {want}"); return false; }
                        }
                        return wantEmpty ? want == 0 : want > 0;
                    };
                    break;
                case "tutorialinhalf":
                    c = () =>
                    {
                        foreach (var pp in Object.FindObjectsOfType<TutorialPopup>())
                        {
                            if (!pp.IsShowing) continue;
                            var cs = new Vector3[4]; ((RectTransform)pp.transform).GetWorldCorners(cs);
                            var seat = CoopContext.OwnerOf(pp) ?? Seat.P1;
                            float lo = seat == Seat.P1 ? 0f : Screen.width / 2f, hi = seat == Seat.P1 ? Screen.width / 2f : Screen.width;
                            if (cs[0].x < lo - 1f || cs[2].x > hi + 1f) { LogOnce($"[SplitScreen] TEST tutorial {seat} x={cs[0].x:F0}..{cs[2].x:F0} outside {lo}..{hi}"); return false; }
                            return true;
                        }
                        return false;
                    };
                    break;
                case "p2freshboat":
                    // boat 2 is new: no upgrades, tier 1 hull
                    c = () => CoopFields.ValueFor("Upgrades", Seat.P2) is List<string> ups && ups.Count == 0
                              && CoopBoat.Secondary != null && GameManager.Instance.SaveData != null;
                    break;
                case "p2nomap": c = () => !Expect.MapShowing(Seat.P2); break;
                case "p1nowindows": c = () => Expect.NoWindows(Seat.P1); break;
                case "p2nowindows": c = () => Expect.NoWindows(Seat.P2); break;
                case "p1noframestale": c = () => !Expect.FrameStale(CoopFocus.P1); break;
                case "p2noframestale": c = () => !Expect.FrameStale(CoopFocus.P2); break;
                case "p2dstarget":
                    // the Devil's Spine fire fish targets P2's boat: the player field and the look point are P2's
                    c = () => Object.FindObjectsOfType<DSLittleMonster>().Any(m =>
                        AccessTools.Field(typeof(DSLittleMonster), "player").GetValue(m) as Player == CoopBoat.Secondary &&
                        AccessTools.Field(typeof(DSLittleMonster), "playerDetectTransform").GetValue(m) is Transform t && t != null && t.IsChildOf(CoopBoat.Secondary.transform));
                    break;
                case "p1dsattached": c = () => { using (CoopContext.As(Seat.P1)) return GameManager.Instance.PlayerStats != null && GameManager.Instance.PlayerStats.AttachedMonsterCount > 0; }; break;
                case "p2dsattached": c = () => CoopBoatData.P2Stats != null && CoopBoatData.P2Stats.AttachedMonsterCount > 0; break;
                case "p2poiparticles": c = () => Expect.PoiParticles(CoopBoat.Secondary, LogOnce); break;
                case "settingsshown": c = () => CoopPause.SettingsShown; break;
                case "settingshidden": c = () => !CoopPause.SettingsShown; break;
                case "interactsplit": c = () => Expect.InteractSplit(LogOnce); break;
                case "bannerp2": c = () => CoopBanners.Last.StartsWith("P2"); break;
                case "p1poiparticles": c = () => Expect.PoiParticles(CoopBoat.Primary, LogOnce); break;
                case "p1nearvisible": c = () => Expect.NearVisible(CoopBoat.Primary, LogOnce); break;
                case "p2nearvisible": c = () => Expect.NearVisible(CoopBoat.Secondary, LogOnce); break;
                case "p1topui": c = () => CoopUi.TopVisible(Seat.P1); break;
                case "p2topui": c = () => CoopUi.TopVisible(Seat.P2); break;
                case "p1camhome": c = () => Vector3.Distance(CoopBoat.Cam1.transform.position, CoopBoat.Primary.transform.position) < 30f; break;
                case "p2camhome": c = () => Vector3.Distance(CoopBoat.Cam2.transform.position, CoopBoat.Secondary.transform.position) < 30f; break;
                case "boatsapart": c = () => { var d = CoopBoat.Primary.transform.position - CoopBoat.Secondary.transform.position; d.y = 0f; return d.magnitude >= CoopTeleport.MinGap - 1f; }; break;
                case "p2inspectcam": c = () => _inspectVcam != null && ActiveVcam(CoopBoat.Cam2) == (Object)_inspectVcam; break;
                case "p1notinspectcam": c = () => _inspectVcam != null && ActiveVcam(CoopBoat.Cam1) != (Object)_inspectVcam; break;
                case "p1loreglow": c = () => CoopLoreRocks.StrengthOf(Seat.P1) > 0.5f; break;
                case "p2loreglow": c = () => CoopLoreRocks.StrengthOf(Seat.P2) > 0.5f; break;
                case "p1lorequiet": c = () => CoopLoreRocks.StrengthOf(Seat.P1) < 0.2f; break;
                case "p2lorequiet": c = () => CoopLoreRocks.StrengthOf(Seat.P2) < 0.2f; break;
                case "p2rain": c = () => CoopWeather.ParticleCounts().p2 > 20; break;
                case "p1rain": c = () => CoopWeather.ParticleCounts().p1 > 20; break;
                case "dockedapart": c = () => Docked(Seat.P1) && Docked(Seat.P2) && Vector3.Distance(CoopBoat.Primary.transform.position, CoopBoat.Secondary.transform.position) > 4f; break;
                case "paused": c = () => GameManager.Instance != null && GameManager.Instance.IsPaused; break;
                case "pausedbyp1": c = () => CoopPause.PausedBy == Seat.P1 && GameManager.Instance.IsPaused; break;
                case "pausedbyp2": c = () => CoopPause.PausedBy == Seat.P2 && GameManager.Instance.IsPaused; break;
                case "notpausedbyp1": c = () => CoopPause.PausedBy != Seat.P1; break;
                case "p1notified": c = () => _notesMark != null && NotesShown(Seat.P1) > _notesMark[0]; break;
                case "p2notified": c = () => _notesMark != null && NotesShown(Seat.P2) > _notesMark[1]; break;
                case "p1quiet": c = () => _notesMark != null && NotesShown(Seat.P1) <= _notesMark[0]; break;
                case "p2quiet": c = () => _notesMark != null && NotesShown(Seat.P2) <= _notesMark[1]; break;
                case "ghostrocks": c = () => CoopGhostRocks.Stats().shown > 0; break;
                case "noghostrocks": c = () => CoopGhostRocks.Stats().shown == 0; break;
                case "ghostrocksappearfar": c = () => CoopGhostRocks.Appeared > 0 && CoopGhostRocks.ClosestAppear >= CoopGhostRocks.MinDistance(Object.FindObjectOfType<GhostRockManager>()); break;
                case "fogclearunderboats": c = () => FogClearUnder(Seat.P1) && FogClearUnder(Seat.P2); break;
                case "fogdiffers": c = () => CoopEnvironment.LastFogColor[0] != CoopEnvironment.LastFogColor[1]
                                          || Mathf.Abs(CoopEnvironment.LastFogDensity[0] - CoopEnvironment.LastFogDensity[1]) > 1e-4f
                                          || Mathf.Abs(CoopEnvironment.LastFogHeight[0] - CoopEnvironment.LastFogHeight[1]) > 1e-3f; break;
                case "seamclosed":
                    SeamProbe.Request();
                    c = () => SeamProbe.Closed == true;
                    break;
                case "oneleviathan": c = () => (IsLev(Seat.P1) ? 1 : 0) + (IsLev(Seat.P2) ? 1 : 0) == 1; break;
                case "oceanunderboats": c = () => OceanUnder(Seat.P1) && OceanUnder(Seat.P2); break;
                case "p2panicvisual": c = () => CoopEnvironment.LastAberration[1] > CoopEnvironment.LastAberration[0] + 0.05f; break;
                case "p1panicvisual": c = () => CoopEnvironment.LastAberration[0] > CoopEnvironment.LastAberration[1] + 0.05f; break;
                case "marrowtarget-p1": c = () => MarrowTarget() == CoopBoat.Primary; break;
                case "marrowtarget-p2": c = () => MarrowTarget() == CoopBoat.Secondary; break;
                case "p1warning": c = () => BoundaryWarning(Seat.P1); break;
                case "p2warning": c = () => BoundaryWarning(Seat.P2); break;
                case "p1nowarning": c = () => !BoundaryWarning(Seat.P1); break;
                case "p2nowarning": c = () => !BoundaryWarning(Seat.P2); break;
                case "p1tray": c = () => Expect.TrayBesideInventory(Seat.P1); break;
                case "p1fishwindow": c = () => Expect.FishWindowBesideInventory(Seat.P1); break;
                case "p2fishwindow": c = () => Expect.FishWindowBesideInventory(Seat.P2); break;
                default:
                    if ((what.StartsWith("p1fish-") || what.StartsWith("p2fish-") || what.StartsWith("p1hull-") || what.StartsWith("p2hull-")) && int.TryParse(what.Substring(what.IndexOf('-') + 1), out var wantN))
                    {
                        var seat = what.StartsWith("p1") ? Seat.P1 : Seat.P2;
                        bool fishQ = what.Contains("fish");
                        c = () => (fishQ ? FishCount(seat) : HullDamage(seat)) == wantN;
                        break;
                    }
                    if (what.StartsWith("p1event-") || what.StartsWith("p2event-"))
                    {
                        // p2event-LeviathanAttack: P2 has this event running (part of the name); p1event-none: P1 has no event.
                        var seat = what.StartsWith("p1") ? Seat.P1 : Seat.P2;
                        string want = what.Substring(8);
                        c = () =>
                        {
                            var ev = CoopWorldEvents.EventOf(seat);
                            if (want == "none") return ev == null;
                            return ev != null && NameOf(ev).IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0;
                        };
                        break;
                    }
                    if (what.StartsWith("p1dockat-") || what.StartsWith("p2dockat-"))
                    {
                        // p2dockat-little-marrow: the player's boat is at the dock with this id
                        var boatD = what.StartsWith("p1") ? CoopBoat.Primary : CoopBoat.Secondary;
                        string id = what.Substring(9);
                        c = () => boatD != null && boatD.IsDocked && boatD.CurrentDock != null && boatD.CurrentDock.Data != null && boatD.CurrentDock.Data.Id.Contains(id);
                        break;
                    }
                    if (what.StartsWith("p1window-") || what.StartsWith("p2window-"))
                    {
                        var seat = what.StartsWith("p1") ? Seat.P1 : Seat.P2;
                        var type = (UIWindowType)Enum.Parse(typeof(UIWindowType), what.Substring(9).ToUpperInvariant());
                        c = () => Expect.WindowShowing(seat, type);
                        break;
                    }
                    WinchCore.Log.Warn($"[SplitScreen] TEST: unknown waitfor {what}"); return;
            }
            _waitName = what;
            _waitCondUntil = Time.unscaledTime + timeout;
            _waitCond = c;
        }

        private static bool Harvesting(Seat s)
        {
            var ui = s == Seat.P1 ? CoopSingletons.RawUiP1 : CoopUi.P2Ui;
            return ui != null && AccessTools.Property(typeof(UIController), "IsHarvesting")?.GetValue(ui) is bool b && b;
        }

        private static bool Docked(Seat s)
        {
            var p = s == Seat.P1 ? CoopBoat.Primary : CoopBoat.Secondary;
            if (p == null) return false;
            using (CoopContext.As(s)) return p.IsDocked;
        }

        /// <summary>Each player's active action set: whose actions and whose handlers.</summary>
        private static void LogActions()
        {
            var listField = AccessTools.Field(typeof(DredgePlayerActionSet), "playerActions");
            var inner = AccessTools.Field(typeof(DredgePlayerActionBase), "playerAction");
            var prompt = AccessTools.Field(typeof(DredgePlayerActionBase), "promptString");
            var tip = AccessTools.Field(typeof(DredgePlayerActionBase), "showInTooltip");
            var onComplete = AccessTools.Field(typeof(DredgePlayerActionBase), "OnPressComplete");
            var onBegin = AccessTools.Field(typeof(DredgePlayerActionBase), "OnPressBegin");
            var p2ctl = new HashSet<object>();
            if (CoopInput.Player2Bindings != null)
                foreach (var f in typeof(DredgeControlBindings).GetFields())
                    if (f.GetValue(CoopInput.Player2Bindings) is object o) p2ctl.Add(o);
            var sb = new StringBuilder();
            foreach (var seat in new[] { Seat.P1, Seat.P2 })
            {
                var sets = CoopFields.ValueFor("ActionSets", seat) as DredgePlayerActionSet[];
                var layerObj = CoopFields.ValueFor("ActionLayer", seat);
                if (sets == null || layerObj == null) { sb.AppendLine($"  {seat}: no sets"); continue; }
                int layer = (int)layerObj;
                sb.AppendLine($"  {seat}: layer={(ActionLayer)layer}");
                if (!(listField.GetValue(sets[layer]) is System.Collections.IList list)) continue;
                foreach (DredgePlayerActionBase act in list)
                {
                    string owners = "";
                    foreach (var fld in new[] { onComplete, onBegin })
                        if (fld.GetValue(act) is Delegate d)
                            foreach (var h in d.GetInvocationList())
                            {
                                var comp = h.Target as Component;
                                var o = comp == null ? "-" : (CoopContext.OwnerOf(comp)?.ToString() ?? "none");
                                owners += $" {h.Target?.GetType().Name}.{h.Method.Name}[{o}]";
                            }
                    var ctl = inner.GetValue(act);
                    sb.AppendLine($"    #{act.GetHashCode():X} \"{prompt.GetValue(act)}\" pad={(p2ctl.Contains(ctl) ? "P2" : "P1")} tip={tip.GetValue(act)} handlers:{owners}");
                }
            }
            WinchCore.Log.Info("[SplitScreen] TEST ACTIONS" + System.Environment.NewLine + sb);
        }

        private static string PathOf(Transform t)
        {
            string p = t == null ? "null" : t.name;
            for (var x = t == null ? null : t.parent; x != null; x = x.parent) p = x.name + "/" + p;
            return p;
        }

        private static void HudProbe()
        {
            var sb = new StringBuilder();
            foreach (var canvas in new[] { CoopUi.P1Canvas, CoopUi.P2Canvas })
            {
                if (canvas == null) continue;
                foreach (var c in canvas.GetComponentsInChildren<Component>(true).Where(x => x is TimeOfDayUI || x is CompassUI))
                {
                    sb.AppendLine($"  {c.GetType().Name} {PathOf(c.transform)} activeInHierarchy={c.gameObject.activeInHierarchy}");
                    for (var t = c.transform; t != null && t != canvas.transform.parent; t = t.parent)
                    {
                        var cg = t.GetComponent<CanvasGroup>();
                        var rt = t as RectTransform;
                        sb.AppendLine($"      {t.name}: active={t.gameObject.activeSelf} cg={(cg == null ? "-" : cg.alpha.ToString("F2"))} pos={(rt == null ? "-" : rt.anchoredPosition.ToString())} comps=[{string.Join(",", t.GetComponents<Component>().Select(x => x.GetType().Name).Where(n => n != "RectTransform" && n != "CanvasRenderer"))}]");
                    }
                }
            }
            WinchCore.Log.Info("[SplitScreen] TEST HUDPROBE" + System.Environment.NewLine + sb);
        }

        private static void ScaleProbe()
        {
            var sb = new StringBuilder();
            var bf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            sb.AppendLine($"  HalfScale={CoopUi.HalfScale:F3} GameManager.ScaleFactor={GameManager.Instance.ScaleFactor:F3}");
            foreach (var cv in Object.FindObjectsOfType<Canvas>(false).Where(x => x.isRootCanvas && x.renderMode != RenderMode.WorldSpace))
                sb.AppendLine($"  Canvas {PathOf(cv.transform)} active={cv.isActiveAndEnabled} mode={cv.renderMode} cam={(cv.worldCamera == null ? "-" : cv.worldCamera.name)} plane={cv.planeDistance} order={cv.sortingOrder} layer={cv.sortingLayerName} scale={cv.transform.localScale.x:F3}");
            foreach (var cam in Camera.allCameras)
                sb.AppendLine($"  Camera {cam.name} depth={cam.depth} rect={cam.rect} near={cam.nearClipPlane} mask={cam.cullingMask:X}");
            foreach (var gm in Object.FindObjectsOfType<GridManager>(true))
            {
                var cell = gm.GetComponentsInChildren<GridCell>(false).FirstOrDefault();
                string real = "-";
                if (cell != null) { var rt = (RectTransform)cell.transform; var c = new Vector3[4]; rt.GetWorldCorners(c); real = (c[2].x - c[0].x).ToString("F2") + " @" + PathOf(cell.transform); }
                sb.AppendLine($"  GridManager {PathOf(gm.transform)} ScaledCellSize={gm.ScaledCellSize:F2} realCell={real}");
            }
            foreach (var f in Object.FindObjectsOfType<UIFocusObject>(true))
            {
                var cont = typeof(UIFocusObject).GetField("container", bf)?.GetValue(f) as RectTransform;
                var target = typeof(UIFocusObject).GetField("targetObject", bf)?.GetValue(f) as GameObject;
                sb.AppendLine($"  UIFocusObject {PathOf(f.transform)} active={f.isActiveAndEnabled} container={(cont == null ? "-" : PathOf(cont) + " lossy=" + cont.lossyScale.x.ToString("F3") + " size=" + cont.sizeDelta)} target={(target == null ? "-" : PathOf(target.transform) + " lossy=" + target.transform.lossyScale.x.ToString("F3"))}");
            }
            foreach (var d in Object.FindObjectsOfType<DockProgressUI>(true))
            {
                var rt = (RectTransform)d.transform; var c = new Vector3[4]; rt.GetWorldCorners(c);
                var cont = typeof(DockProgressUI).GetField("container", bf)?.GetValue(d) as GameObject;
                sb.AppendLine($"  DockProgressUI {PathOf(d.transform)} active={(cont != null && cont.activeInHierarchy)} anchored={rt.anchoredPosition} min={rt.anchorMin} max={rt.anchorMax} screen=({c[0].x:F0},{c[0].y:F0})-({c[2].x:F0},{c[2].y:F0})");
            }
            foreach (var v in Object.FindObjectsOfType<DredgeDialogueView>(true))
            {
                var pc = typeof(DredgeDialogueView).GetField("characterPortraitContainer", bf)?.GetValue(v) as GameObject;
                var last = typeof(DredgeDialogueView).GetField("lastSpeakerPortrait", bf)?.GetValue(v) as GameObject;
                sb.AppendLine($"  DialogueView {PathOf(v.transform)} portraitContainer={(pc == null ? "-" : PathOf(pc.transform) + " sib=" + SibPath(pc.transform))} last={(last == null ? "-" : PathOf(last.transform) + " active=" + last.activeInHierarchy)}");
                if (pc != null)
                    foreach (var cv in pc.GetComponentsInChildren<Canvas>(true).Concat(pc.GetComponentsInParent<Canvas>(true)))
                        sb.AppendLine($"     canvas {PathOf(cv.transform)} override={cv.overrideSorting} order={cv.sortingOrder} root={cv.isRootCanvas}");
            }
            foreach (var n in new[] { "PlayerSlidePanel" })
                foreach (var t in Object.FindObjectsOfType<RectTransform>(true).Where(x => x.name == n))
                    sb.AppendLine($"  {n} {PathOf(t)} sib={SibPath(t)} canvases=[{string.Join(",", t.GetComponentsInChildren<Canvas>(true).Select(c => c.name + ":" + c.overrideSorting + ":" + c.sortingOrder))}]");
            WinchCore.Log.Info("[SplitScreen] TEST SCALEPROBE" + System.Environment.NewLine + sb);
        }

        /// <summary>P1's GameCanvas window layout: on-screen rectangles (px) of active panels down to depth 4.</summary>
        /// <summary>The settings / pause menu bottom row: every active button is inside the row.</summary>
        private static bool SettingsRowFits()
        {
            var b = CoopReportBug.Button;
            if (b == null || !b.activeInHierarchy || !(b.transform.parent is RectTransform row)) return false;
            var c = new Vector3[4];
            row.GetWorldCorners(c);
            float left = c[0].x, right = c[2].x;
            int n = 0;
            foreach (RectTransform ch in row)
            {
                if (!ch.gameObject.activeInHierarchy) continue;
                ch.GetWorldCorners(c);
                if (c[0].x < left - 1f || c[2].x > right + 1f) return false;
                n++;
            }
            return n >= 3;
        }

        /// <summary>layoutof <name>: rectangles and layout settings of an object's parent and of its siblings.</summary>
        private static void LayoutOf(string name)
        {
            var t = Object.FindObjectsOfType<Transform>(true).FirstOrDefault(x => x.name == name && x.gameObject.activeInHierarchy)
                    ?? Object.FindObjectsOfType<Transform>(true).FirstOrDefault(x => x.name == name);
            if (t == null) { WinchCore.Log.Warn($"[SplitScreen] TEST layoutof {name}: not found"); return; }
            var sb = new StringBuilder();
            var corners = new Vector3[4];
            string Rect(Transform x)
            {
                if (!(x is RectTransform rt)) return "-";
                rt.GetWorldCorners(corners);
                return $"x={corners[0].x:F0}..{corners[2].x:F0} w={corners[2].x - corners[0].x:F0} size={rt.rect.width:F0}x{rt.rect.height:F0} anchor={rt.anchorMin}-{rt.anchorMax} pivot={rt.pivot} pos={rt.anchoredPosition} sizeDelta={rt.sizeDelta} scale={rt.localScale.x:F2}";
            }
            string Layout(Transform x)
            {
                var parts = new List<string>();
                foreach (var c in x.GetComponents<Component>())
                {
                    if (c is UnityEngine.UI.HorizontalOrVerticalLayoutGroup g)
                        parts.Add($"{c.GetType().Name}(pad={g.padding.left},{g.padding.right} spacing={g.spacing} align={g.childAlignment} ctrlW={g.childControlWidth} expandW={g.childForceExpandWidth} scaleW={g.childScaleWidth})");
                    else if (c is UnityEngine.UI.LayoutElement le)
                        parts.Add($"LayoutElement(ignore={le.ignoreLayout} min={le.minWidth} pref={le.preferredWidth} flex={le.flexibleWidth})");
                    else if (c is UnityEngine.UI.ContentSizeFitter f)
                        parts.Add($"ContentSizeFitter(h={f.horizontalFit})");
                    else if (c != null && !(c is RectTransform) && !(c is CanvasRenderer))
                        parts.Add(c.GetType().Name);
                }
                if (x is RectTransform r) parts.Add($"prefW={UnityEngine.UI.LayoutUtility.GetPreferredWidth(r):F0} minW={UnityEngine.UI.LayoutUtility.GetMinWidth(r):F0} flexW={UnityEngine.UI.LayoutUtility.GetFlexibleWidth(r):F0}");
                return string.Join(" ", parts);
            }
            var p = t.parent;
            for (var up = p != null ? p.parent : null; up != null && sb.Length < 4000; up = up.parent)
                sb.Append($" ||ancestor {up.name} {Rect(up)} [{Layout(up)}]");
            sb.Append($" ||PARENT {p?.name} {Rect(p)} [{Layout(p)}]");
            if (p != null)
                for (int i = 0; i < p.childCount; i++)
                {
                    var ch = p.GetChild(i);
                    var tmp = ch.GetComponentInChildren<TMPro.TMP_Text>(true);
                    sb.Append($" ||  #{i} {ch.name} act={ch.gameObject.activeSelf} {Rect(ch)} [{Layout(ch)}] text='{tmp?.text}' font={tmp?.fontSize:F1} auto={tmp?.enableAutoSizing}");
                }
            WinchCore.Log.Info($"[SplitScreen] TEST LAYOUTOF {name} screen={Screen.width}x{Screen.height}{sb}");
        }

        private static void LayoutDump(string tag)
        {
            var root = (CoopUi.P1Canvas != null ? CoopUi.P1Canvas : GameObject.Find("GameCanvases/GameCanvas"))?.transform;
            if (root == null) { WinchCore.Log.Warn("[SplitScreen] TEST layoutdump: no GameCanvas"); return; }
            var sb = new StringBuilder();
            var corners = new Vector3[4];
            void Walk(Transform t, int depth)
            {
                if (depth > 5 || !t.gameObject.activeInHierarchy) return;
                if (t is RectTransform rt && depth > 0)
                {
                    rt.GetWorldCorners(corners);
                    float w = corners[2].x - corners[0].x, h = corners[2].y - corners[0].y;
                    if (w >= 40 && h >= 20)
                    {
                        var cg = t.GetComponent<CanvasGroup>();
                        string comps = string.Join(",", t.GetComponents<Component>().Select(x => x.GetType().Name).Where(n => n != "RectTransform" && n != "CanvasRenderer"));
                        sb.AppendLine($"{new string(' ', depth * 2)}{t.name} x={corners[0].x:F0} y={Screen.height - corners[2].y:F0} w={w:F0} h={h:F0} anchor={rt.anchorMin}-{rt.anchorMax} pivot={rt.pivot} pos={rt.anchoredPosition} cg={(cg == null ? "-" : cg.alpha.ToString("F1"))} [{comps}]");
                    }
                }
                for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i), depth + 1);
            }
            Walk(root, 0);
            var dir = Path.Combine(Application.dataPath, "..", "Logs", "layout");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, tag + ".txt"), $"screen {Screen.width}x{Screen.height}{System.Environment.NewLine}{sb}");
            WinchCore.Log.Info($"[SplitScreen] TEST layoutdump {tag}: {sb.Length} chars");
        }

        /// <summary>How much damage (DAMAGE items) is in the player's hold.</summary>
        private static Vector3? _edgeHome;
        private static Vector3[] _posMark;
        private static System.Collections.Generic.Dictionary<string, string> _snap;

        private static float Moved(Seat seat)
        {
            if (_posMark == null) return 0f;
            var b = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
            var d = b.transform.position - _posMark[seat == Seat.P2 ? 1 : 0]; d.y = 0f;
            return d.magnitude;
        }
        private static float _resetQuietUntil = -1f;

        private static bool IsLev(Seat s)
        {
            var ev = CoopWorldEvents.EventOf(s);
            return ev != null && CoopRules.ThreatFamily(NameOf(ev)) == "Leviathan";
        }
        private static int[] _mark;

        /// <summary>The boat is in open water: nothing solid nearby, no land above.</summary>
        private static bool SpawnClear(Player b)
        {
            if (b == null) return false;
            int boatLayer = b.gameObject.layer;
            var p = b.transform.position;
            foreach (var c in Physics.OverlapSphere(p, 2.5f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (Physics.GetIgnoreLayerCollision(boatLayer, c.gameObject.layer)) continue;
                if (c.transform.IsChildOf(CoopBoat.Primary.transform.parent) || c.transform.IsChildOf(b.transform.parent)) continue;
                WinchCore.Log.Info($"[SplitScreen] TEST spawn overlaps {PathOf(c.transform)}");
                return false;
            }
            foreach (var hit in Physics.RaycastAll(p + Vector3.up * 500f, Vector3.down, 520f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.point.y <= p.y + 0.3f || Physics.GetIgnoreLayerCollision(boatLayer, hit.collider.gameObject.layer)) continue;
                if (hit.collider.transform.IsChildOf(b.transform.parent) || hit.collider.transform.IsChildOf(CoopBoat.Primary.transform.parent)) continue;
                WinchCore.Log.Info($"[SplitScreen] TEST spawn under {PathOf(hit.collider.transform)} y={hit.point.y:F1}");
                return false;
            }
            return true;
        }
        private static Cinemachine.CinemachineVirtualCamera _inspectVcam;

        private static string _lastOnce;
        /// <summary>A log line, if it differs from the previous one (checks run every frame).</summary>
        private static void LogOnce(string msg)
        {
            if (msg == _lastOnce) return;
            _lastOnce = msg;
            WinchCore.Log.Info(msg);
        }

        private static Object ActiveVcam(Camera cam)
        {
            var brain = cam == null ? null : cam.GetComponent<Cinemachine.CinemachineBrain>();
            var v = brain == null ? null : brain.ActiveVirtualCamera;
            return v == null ? null : v.VirtualCameraGameObject == null ? null : v.VirtualCameraGameObject.GetComponent<Cinemachine.CinemachineVirtualCamera>();
        }

        /// <summary>The boat is free: not docked, movement allowed, physics not frozen.</summary>
        private static bool BoatFree(Seat seat)
        {
            var b = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
            var rb = b == null ? null : b.Controller.GetComponent<Rigidbody>();
            return b != null && !b.IsDocked && b.Controller.IsMovementAllowed && rb != null && rb.constraints == RigidbodyConstraints.None;
        }
        private static int[] _notesMark;

        /// <summary>How many side notifications the player's half received (CoopTestNotes counter).</summary>
        private static int NotesShown(Seat seat) => CoopTestNotes.Received[seat == Seat.P2 ? 1 : 0];

        private static SpatialItemData AnyFishData()
        {
            // A small regular fish from the loaded game data.
            return Resources.FindObjectsOfTypeAll<FishItemData>()
                .Where(f => f != null && f.dimensions != null && f.dimensions.Count <= 2 && !f.name.ToLowerInvariant().Contains("aberr"))
                .OrderBy(f => f.dimensions.Count).ThenBy(f => f.name).FirstOrDefault();
        }

        public static int FishCount(Seat seat)
        {
            using (CoopContext.As(seat))
            {
                var inv = GameManager.Instance?.SaveData?.Inventory;
                if (inv == null) return -1;
                return inv.spatialItems.Count(it => it?.GetItemData<SpatialItemData>() is FishItemData);
            }
        }

        private static string _perfLabel;
        private static float _perfUntil = -1f, _perfStart, _perfWorst;
        private static int _perfFrames;
        private static long _perfTransitions, _perfScopes, _perfSwitchTicks, _perfEnvTicks;

        private static void PerfSample()
        {
            if (_perfUntil < 0f) return;
            _perfFrames++;
            _perfWorst = Mathf.Max(_perfWorst, Time.unscaledDeltaTime);
            if (Time.unscaledTime < _perfUntil) return;
            float secs = Time.unscaledTime - _perfStart;
            long scopes = CoopContext.Stats.EnteredP1 + CoopContext.Stats.EnteredP2 + CoopContext.Stats.EnteredNone - _perfScopes;
            WinchCore.Log.Info($"[SplitScreen] TEST PERF {_perfLabel}: fps={_perfFrames / secs:F1} worst={_perfWorst * 1000f:F0}ms " +
                               $"transitions/frame={(CoopFields.Transitions - _perfTransitions) / (float)_perfFrames:F1} " +
                               $"switch={(CoopFields.SwitchTicks - _perfSwitchTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / _perfFrames:F3}ms/frame " +
                               $"env={(CoopEnvironment.Ticks - _perfEnvTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / _perfFrames:F3}ms/frame scopes/frame={scopes / (float)_perfFrames:F0} " +
                               $"vsync={QualitySettings.vSyncCount} targetFps={Application.targetFrameRate} res={Screen.width}x{Screen.height} focused={Application.isFocused}");
            _perfUntil = -1f;
        }

        /// <summary>The fog in the player's half is cleared around their boat.</summary>
        private static bool FogClearUnder(Seat seat)
        {
            var boat = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
            var c = CoopEnvironment.LastFogCenter[seat == Seat.P2 ? 1 : 0];
            return new Vector2(c.x - boat.transform.position.x, c.z - boat.transform.position.z).magnitude < 20f;
        }

        /// <summary>The ocean drawn in the player's half is under their boat.</summary>
        private static bool OceanUnder(Seat seat)
        {
            var boat = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
            var o = CoopEnvironment.LastOcean[seat == Seat.P2 ? 1 : 0];
            var b = boat.transform.position;
            return new Vector2(o.x - b.x, o.z - b.z).magnitude < 150f;
        }

        private static Player MarrowTarget()
        {
            var m = Object.FindObjectOfType<MarrowMonster>();
            return m == null ? null : AccessTools.Field(typeof(MarrowMonster), "player").GetValue(m) as Player;
        }

        private static void MoveBoat(Player boat, Vector3 target)
        {
            var rb = boat.GetComponentInChildren<Rigidbody>();
            if (rb != null) { rb.position = target; rb.velocity = Vector3.zero; }
            boat.transform.position = target;
        }

        private static string NameOf(WorldEvent ev) =>
            ev == null ? "none" : (ev.worldEventData != null ? ev.worldEventData.name : ev.name);

        /// <summary>The "world edge" warning is visible in the player's half.</summary>
        private static bool BoundaryWarning(Seat seat)
        {
            var go = CoopFields.ValueFor("BE.outOfBoundsWarning", seat) as GameObject;
            return go != null && go.activeInHierarchy;
        }

        private static int _p2FileSlot;
        private static int[] _vibBefore;

        /// <summary>Next to the boat 2 file lies its copy with this mark (CoopRules.P2KeptCopyName).</summary>
        private static bool P2Kept(string why)
        {
            var dir = Path.GetDirectoryName(CoopSaves.P2Path(_p2FileSlot));
            return dir != null && Directory.GetFiles(dir, $"dredge-save{_p2FileSlot}-p2.{why}-*.bin").Length > 0;
        }

        private static int[] _hitBefore;
        private static Seat _hitSeat;

        /// <summary>After hitprobe: damage grew only on the boat that was hit.</summary>
        private static bool HitOnlyTarget()
        {
            if (_hitBefore == null) return false;
            int d1 = HullDamage(Seat.P1) - _hitBefore[0], d2 = HullDamage(Seat.P2) - _hitBefore[1];
            return _hitSeat == Seat.P1 ? d1 > 0 && d2 == 0 : d2 > 0 && d1 == 0;
        }

        /// <summary>The boat's remaining health (Player.RemainingHealth on the player's behalf).</summary>
        public static int Health(Seat seat)
        {
            try { using (CoopContext.As(seat)) return GameManager.Instance.Player.RemainingHealth; }
            catch { return -99; }
        }

        public static int HullDamage(Seat seat)
        {
            try
            {
                using (CoopContext.As(seat))
                {
                    var inv = GameManager.Instance?.SaveData?.Inventory;
                    if (inv == null) return -1;
                    int n = 0;
                    foreach (var it in System.Linq.Enumerable.Concat(inv.spatialItems, inv.spatialUnderlayItems))
                    {
                        var d = it?.GetItemData<SpatialItemData>();
                        if (d != null && d.itemType == ItemType.DAMAGE) n++;
                    }
                    return n;
                }
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] TEST hull {seat}: {e.Message}"); return -2; }
        }

        private static string SibPath(Transform t)
        {
            var parts = new List<string>();
            for (; t != null && t.GetComponent<Canvas>() == null; t = t.parent) parts.Add(t.GetSiblingIndex().ToString());
            parts.Reverse();
            return string.Join(".", parts);
        }

        private static void DialogueProbe()
        {
            var sb = new StringBuilder();
            foreach (var r in Object.FindObjectsOfType<Yarn.Unity.DialogueRunner>(true))
            {
                sb.AppendLine($"  runner {r.GetType().Name} at {PathOf(r.transform)} active={r.isActiveAndEnabled} comps=[{string.Join(",", r.GetComponents<Component>().Select(c => c.GetType().Name))}]");
                for (var t = r.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                    foreach (var f in t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                    {
                        object v; try { v = f.GetValue(r); } catch { continue; }
                        string d;
                        if (v is Component c) d = $"{c.GetType().Name}@{PathOf(c.transform)}";
                        else if (v is System.Collections.IEnumerable e && !(v is string))
                            d = "[" + string.Join(", ", e.Cast<object>().Take(8).Select(x => x is Component cc ? $"{cc.GetType().Name}@{PathOf(cc.transform)}" : x?.ToString())) + "]";
                        else d = v == null ? "null" : v.ToString();
                        if (d.Length > 200) d = d.Substring(0, 200);
                        sb.AppendLine($"    {t.Name}.{f.Name} = {d}");
                    }
            }
            foreach (var v in Object.FindObjectsOfType<Yarn.Unity.DialogueViewBase>(true))
                sb.AppendLine($"  view {v.GetType().Name} at {PathOf(v.transform)} active={v.isActiveAndEnabled}");
            WinchCore.Log.Info("[SplitScreen] TEST DLGPROBE" + System.Environment.NewLine + sb);
        }

        private static void LogPrompts()
        {
            var sb = new StringBuilder();
            var contF = AccessTools.Field(typeof(ControlPromptUI), "controlPromptEntryContainer");
            var listF = AccessTools.Field(typeof(ControlPromptUI), "controlPrompts");
            var modeF = AccessTools.Field(typeof(ControlPromptUI), "controlPromptMode");
            var ev = AccessTools.Field(typeof(DredgeInputManager), "OnPlayerActionSetChanged")?.GetValue(GameManager.Instance.Input) as Delegate;
            var subs = ev == null ? new object[0] : ev.GetInvocationList().Select(d => d.Target).ToArray();
            foreach (var ui in Object.FindObjectsOfType<ControlPromptUI>(true))
            {
                var cont = contF.GetValue(ui) as GameObject;
                int n = (listF.GetValue(ui) as System.Collections.IList)?.Count ?? -1;
                sb.AppendLine($"  {PathOf(ui.transform)} active={ui.isActiveAndEnabled} owner={CoopContext.OwnerOf(ui)?.ToString() ?? "none"} mode={modeF.GetValue(ui)} " +
                              $"container={PathOf(cont == null ? null : cont.transform)} children={(cont == null ? -1 : cont.transform.childCount)} entries={n} subscribed={subs.Contains(ui)}");
            }
            WinchCore.Log.Info("[SplitScreen] TEST PROMPTS" + System.Environment.NewLine + sb);
        }

        // ========================================================== auto-angler

        private static readonly bool[] _autoFish = new bool[2];
        private static readonly float[] _autoFishNext = new float[2];
        private static readonly int[] _autoFishHits = new int[2];

        /// <summary>
        /// Presses "Hook" (X) on the player's gamepad when the minigame arrow in their
        /// UI is over the target. The check is the game's own method
        /// FishMinigame.DoesHitTarget; the input itself goes the normal way through
        /// the virtual gamepad.
        /// </summary>
        private static void AutoFish(Seat seat, float now)
        {
            int i = (int)seat;
            if (!_autoFish[i] || now < _autoFishNext[i] || !CoopBoat.IsActive) return;
            var canvas = seat == Seat.P1 ? CoopUi.P1Canvas : CoopUi.P2Canvas;
            if (canvas == null) return;
            foreach (var mg in canvas.GetComponentsInChildren<HarvestMinigame>(false))
            {
                if (!(AccessTools.Field(typeof(HarvestMinigame), "isGameRunning")?.GetValue(mg) is bool run) || !run) continue;
                if (!(AccessTools.Field(typeof(HarvestMinigame), "inputEnabled")?.GetValue(mg) is bool inp) || !inp) continue;
                var targets = AccessTools.Field(mg.GetType(), "targetConfigs")?.GetValue(mg) as System.Collections.IList;
                var test = AccessTools.Method(mg.GetType(), "DoesHitTarget");
                if (targets == null || test == null) continue;
                foreach (var t in targets)
                {
                    if (!(test.Invoke(mg, new[] { t }) is bool hit) || !hit) continue;
                    var pad = seat == Seat.P1 ? Pad1 : Pad2;
                    pad.Set(InputControlType.Action3, true);
                    ReleaseAt[(seat == Seat.P1 ? "p1" : "p2") + ":" + InputControlType.Action3] = now + 0.08f;
                    _autoFishNext[i] = now + 0.3f;
                    _autoFishHits[i]++;
                    WinchCore.Log.Info($"[SplitScreen] TEST autofish {seat}: hit #{_autoFishHits[i]} ({mg.GetType().Name}, progress {AccessTools.Field(typeof(HarvestMinigame), "progress")?.GetValue(mg)})");
                    return;
                }
            }
        }

        // ========================================================== autopilot

        private static void StartDrive(string[] a)
        {
            _drivePad = Pad(a[1]);
            _driveBoat = a[1] == "p1" ? (CoopBoat.Primary ?? GameManager.Instance.Player) : CoopBoat.Secondary;
            float timeout;
            if (a[2] == "poi")
            {
                var poi = Object.FindObjectsOfType<HarvestPOI>()
                    .Where(h => h != null && h.isActiveAndEnabled)
                    .OrderBy(h => Vector3.Distance(h.transform.position, _driveBoat.transform.position))
                    .FirstOrDefault();
                if (poi == null) { WinchCore.Log.Warn("[SplitScreen] TEST drive: no harvest POI"); return; }
                _driveTarget = poi.transform.position;
                timeout = F(a[3]);
                WinchCore.Log.Info($"[SplitScreen] TEST drive {a[1]} -> POI \"{poi.name}\" at ({_driveTarget.x:F1},{_driveTarget.z:F1}), " +
                                   $"distance {Vector3.Distance(_driveTarget, _driveBoat.transform.position):F1}");
            }
            else
            {
                _driveTarget = new Vector3(F(a[3]), 0f, F(a[4]));
                timeout = F(a[5]);
            }
            _driveUntil = Time.unscaledTime + timeout;
        }

        private static bool CanFishHere(Seat seat, HarvestPOI h)
        {
            try
            {
                using (CoopContext.As(seat))
                {
                    var hv = h.Harvestable;
                    return hv != null && h.IsHarvestable == HarvestQueryEnum.VALID &&
                           GameManager.Instance.PlayerStats.GetHasEquipmentForHarvestType(hv.GetHarvestType(), hv.GetIsAdvancedHarvestType());
                }
            }
            catch { return false; }
        }

        private static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }

        // ------------------------------------------------ water map for the autopilot

        private const float GridCell = 12f, GridMin = -1000f;
        private const int GridN = 167;   // 2000 m / 12
        private static bool[,] _water;   // cell is passable (water with a margin from the shore)

        private static bool[,] _land;      // land found by scanning (rays only see active islands)
        private static bool[,] _scanned;

        /// <summary>
        /// The water map is built as you go: distant islands are culled and rays don't
        /// see them. Around each boat (250 m) cells are marked by rays from above: land is
        /// any non-trigger collider from 0.3 to 80 m (fishing zones, navigation planes,
        /// boats don't count). A cell is passable if it and its neighbors are not land.
        /// </summary>
        private static void BuildWaterGrid()
        {
            if (_land == null) { _land = new bool[GridN, GridN]; _scanned = new bool[GridN, GridN]; _water = new bool[GridN, GridN]; RebuildWater(); }
            foreach (var b in new[] { CoopBoat.Primary, CoopBoat.Secondary })
                if (b != null) ScanAround(b.transform.position, 250f);
        }

        private static void ScanAround(Vector3 center, float radius)
        {
            var boats = new[] { CoopBoat.Primary, CoopBoat.Secondary }.Where(b => b != null).Select(b => b.transform).ToArray();
            var c = Cell(center); int r = Mathf.CeilToInt(radius / GridCell); bool changed = false;
            for (int i = Math.Max(0, c.Item1 - r); i <= Math.Min(GridN - 1, c.Item1 + r); i++)
                for (int j = Math.Max(0, c.Item2 - r); j <= Math.Min(GridN - 1, c.Item2 + r); j++)
                {
                    if ((i - c.Item1) * (i - c.Item1) + (j - c.Item2) * (j - c.Item2) > r * r) continue;
                    var o = new Vector3(GridMin + (i + 0.5f) * GridCell, 300f, GridMin + (j + 0.5f) * GridCell);
                    bool land = false;
                    foreach (var h in Physics.RaycastAll(o, Vector3.down, 600f, ~0, QueryTriggerInteraction.Ignore))
                    {
                        if (h.point.y < 0.3f || h.point.y > 80f) continue;
                        int layer = h.collider.gameObject.layer;
                        if (CoopBoat.Primary != null && Physics.GetIgnoreLayerCollision(BoatLayer(CoopBoat.Primary), layer)) continue;
                        var rn = h.transform.root.name;
                        if (rn == "NavMesh" || rn == "Ocean" || rn == "FollowPlayer" || rn == "HarvestZones") continue;
                        if (boats.Any(bt => h.transform.IsChildOf(bt))) continue;
                        land = true; break;
                    }
                    _scanned[i, j] = true;
                    if (land && !_land[i, j]) { _land[i, j] = true; changed = true; }
                }
            if (changed) RebuildWater();
        }

        private static void RebuildWater()
        {
            for (int i = 0; i < GridN; i++)
                for (int j = 0; j < GridN; j++)
                {
                    bool ok = true;
                    for (int di = -1; di <= 1 && ok; di++)
                        for (int dj = -1; dj <= 1 && ok; dj++)
                        {
                            int x = i + di, y = j + dj;
                            if (x < 0 || y < 0 || x >= GridN || y >= GridN || _land[x, y]) ok = false;
                        }
                    _water[i, j] = ok;
                }
        }

        /// <summary>Whether the rest of the route is clear on the current map.</summary>
        private static bool RouteStillClear(Nav nav)
        {
            if (nav.Path == null || _water == null) return true;
            var from = Cell(nav.Boat.transform.position);
            for (int k = nav.PathIdx; k < nav.Path.Count; k++)
            {
                var to = Cell(nav.Path[k]);
                if (_water[to.Item1, to.Item2] && _water[from.Item1, from.Item2] && !LineClear(from, to)) return false;
                from = to;
            }
            return true;
        }

        private static void MarkBox(bool[,] land, float x0, float x1, float z0, float z1, ref int count)
        {
            var c0 = Cell(new Vector3(x0, 0f, z0)); var c1 = Cell(new Vector3(x1, 0f, z1));
            for (int i = c0.Item1; i <= c1.Item1; i++)
                for (int j = c0.Item2; j <= c1.Item2; j++)
                    if (!land[i, j]) { land[i, j] = true; count++; }
        }

        private static (int, int) Cell(Vector3 p) =>
            (Mathf.Clamp(Mathf.FloorToInt((p.x - GridMin) / GridCell), 0, GridN - 1), Mathf.Clamp(Mathf.FloorToInt((p.z - GridMin) / GridCell), 0, GridN - 1));

        private static Vector3 CellPos(int i, int j) => new Vector3(GridMin + (i + 0.5f) * GridCell, 0f, GridMin + (j + 0.5f) * GridCell);

        private static (int, int) NearestWater((int, int) c)
        {
            for (int r = 0; r < 12; r++)
                for (int di = -r; di <= r; di++)
                    for (int dj = -r; dj <= r; dj++)
                    {
                        if (Math.Max(Math.Abs(di), Math.Abs(dj)) != r) continue;
                        int x = c.Item1 + di, y = c.Item2 + dj;
                        if (x >= 0 && y >= 0 && x < GridN && y < GridN && _water[x, y]) return (x, y);
                    }
            return c;
        }

        private static bool LineClear((int, int) a, (int, int) b)
        {
            int steps = Math.Max(Math.Abs(b.Item1 - a.Item1), Math.Abs(b.Item2 - a.Item2)) * 2;
            for (int k = 0; k <= steps; k++)
            {
                float t = steps == 0 ? 0 : (float)k / steps;
                int x = Mathf.RoundToInt(Mathf.Lerp(a.Item1, b.Item1, t)), y = Mathf.RoundToInt(Mathf.Lerp(a.Item2, b.Item2, t));
                if (!_water[x, y]) return false;
            }
            return true;
        }

        /// <summary>Water route: A* over the water map, smoothed into straight segments; null if there is no path.</summary>
        private static List<Vector3> WaterRoute(Vector3 from, Vector3 to)
        {
            try
            {
                // short hop or start near the shore (harbor): no route, local steering
                if (Flat(to - from) < 100f) return null;
                BuildWaterGrid();
                var sc = Cell(from);
                if (!_water[sc.Item1, sc.Item2]) { WinchCore.Log.Info("[SplitScreen] TEST route: start near shore — local steering until open water"); return null; }
                var s0 = sc; var g = NearestWater(Cell(to));
                var open = new SortedSet<(float, int, int, int)>();
                var cost = new Dictionary<int, float>(); var prev = new Dictionary<int, int>();
                int Key(int x, int y) => x * GridN + y;
                int serial = 0;
                cost[Key(s0.Item1, s0.Item2)] = 0f;
                open.Add((0f, serial++, s0.Item1, s0.Item2));
                bool found = false;
                while (open.Count > 0)
                {
                    var cur = open.Min; open.Remove(cur);
                    int cx = cur.Item3, cy = cur.Item4;
                    if (cx == g.Item1 && cy == g.Item2) { found = true; break; }
                    float cc = cost[Key(cx, cy)];
                    for (int di = -1; di <= 1; di++)
                        for (int dj = -1; dj <= 1; dj++)
                        {
                            if (di == 0 && dj == 0) continue;
                            int nx = cx + di, ny = cy + dj;
                            if (nx < 0 || ny < 0 || nx >= GridN || ny >= GridN || !_water[nx, ny]) continue;
                            float nc = cc + ((di != 0 && dj != 0) ? 1.414f : 1f);
                            int k = Key(nx, ny);
                            if (cost.TryGetValue(k, out var old) && old <= nc) continue;
                            cost[k] = nc; prev[k] = Key(cx, cy);
                            float hcost = Mathf.Sqrt((nx - g.Item1) * (nx - g.Item1) + (ny - g.Item2) * (ny - g.Item2));
                            open.Add((nc + hcost, serial++, nx, ny));
                        }
                }
                if (!found) { WinchCore.Log.Info("[SplitScreen] TEST route: no water path"); return null; }
                var cells = new List<(int, int)>();
                for (int k = Key(g.Item1, g.Item2); ; k = prev[k]) { cells.Add((k / GridN, k % GridN)); if (!prev.ContainsKey(k)) break; }
                cells.Reverse();
                // smoothing: from the current point to the farthest one visible over water
                var pts = new List<Vector3>();
                int idx = 0;
                while (idx < cells.Count - 1)
                {
                    int far = idx + 1;
                    for (int t = cells.Count - 1; t > idx + 1; t--) if (LineClear(cells[idx], cells[t])) { far = t; break; }
                    pts.Add(CellPos(cells[far].Item1, cells[far].Item2));
                    idx = far;
                }
                pts.Add(to);
                WinchCore.Log.Info($"[SplitScreen] TEST route: {cells.Count} cells, {pts.Count} legs: {string.Join(" ", pts.Select(c => $"({c.x:F0},{c.z:F0})"))}");
                return pts;
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] TEST route: {e.Message}"); }
            return null;
        }

        private static void NavStep(Nav nav, float now)
        {
            if (nav.Until < 0f || nav.Boat == null || nav.Pad == null) return;
            // safety: two hull damages stop the boat until the player repairs (the third is death)
            var navSeat = nav == Navs[1] ? Seat.P2 : Seat.P1;
            if (HullDamage(navSeat) >= 2 && !nav.AllowDamaged)
            {
                nav.Pad.StickL = Vector2.zero; nav.Until = -1f;
                if (Fishers[(int)navSeat].On) { Fishers[(int)navSeat].On = false; _autoFish[(int)navSeat] = false; }
                WinchCore.Log.Warn($"[SplitScreen] TEST DANGER {navSeat}: hull damage {HullDamage(navSeat)} — autopilot stopped (repair first; go ... damaged to override)");
                return;
            }
            var to = nav.Target - nav.Boat.transform.position; to.y = 0f;
            float dist = to.magnitude;
            bool timeout = now > nav.Until;
            if (now > nav.NextScan && dist >= nav.Radius)
            {
                nav.NextScan = now + 4f;
                BuildWaterGrid();
                if (nav.Path == null && Flat(nav.Target - nav.Boat.transform.position) >= 100f)
                {
                    var bc = Cell(nav.Boat.transform.position);
                    if (_water[bc.Item1, bc.Item2]) { nav.Path = WaterRoute(nav.Boat.transform.position, nav.Target); nav.PathIdx = 0; }
                }
                else if (!RouteStillClear(nav))
                {
                    WinchCore.Log.Info($"[SplitScreen] TEST go {(nav == Navs[1] ? "p2" : "p1")}: land ahead — new route");
                    nav.Path = WaterRoute(nav.Boat.transform.position, nav.Target); nav.PathIdx = 0;
                }
            }
            // water route: steer toward the nearest next waypoint, not straight at the target
            if (nav.Path != null && dist >= nav.Radius)
            {
                var bp = nav.Boat.transform.position;
                while (nav.PathIdx < nav.Path.Count - 1 && Flat(nav.Path[nav.PathIdx] - bp) < 14f) nav.PathIdx++;
                var wp = nav.Path[nav.PathIdx] - bp; wp.y = 0f;
                if (nav.PathIdx < nav.Path.Count - 1 || wp.magnitude < dist) to = wp.magnitude > 0.1f ? wp.normalized * Mathf.Min(dist, Mathf.Max(wp.magnitude, 20f)) : to;
            }
            if (dist < nav.Radius || timeout)
            {
                nav.Pad.StickL = Vector2.zero;
                nav.Until = -1f;
                WinchCore.Log.Info($"[SplitScreen] TEST go done {(nav == Navs[1] ? "p2" : "p1")} -> {nav.Label}: {dist:F0} m left{(timeout && dist >= nav.Radius ? " (timeout)" : "")}");
                return;
            }
            var fwd = nav.Boat.transform.forward; fwd.y = 0f;
            // Leaving a dock berth: 1 - reverse while the bow points the wrong way and the stern is clear;
            // 2 - turn toward the target at low speed; then the normal path
            if (nav.LeavePhase > 0)
            {
                float ang = Vector3.SignedAngle(fwd, to, Vector3.up);
                var o = nav.Boat.transform.position + Vector3.up * 1.2f;
                if (nav.LeavePhase == 1)
                {
                    bool backFree = FreeDistance(nav.Boat, o, -fwd.normalized, 6f) > 3f;
                    if (Mathf.Abs(ang) > 70f && backFree && now < nav.PhaseUntil) { nav.Pad.StickL = new Vector2(0f, -0.8f); return; }
                    nav.LeavePhase = 2; nav.PhaseUntil = now + 7f;
                }
                if (nav.LeavePhase == 2)
                {
                    if (Mathf.Abs(ang) > 20f && now < nav.PhaseUntil) { nav.Pad.StickL = new Vector2(Mathf.Sign(ang), 0.15f); return; }
                    nav.LeavePhase = 0;
                    WinchCore.Log.Info($"[SplitScreen] TEST go {(nav == Navs[1] ? "p2" : "p1")}: out of the berth, heading {ang:F0}°");
                }
            }
            // Stuck: 2 s with almost no movement - back up while turning for 1.5 s.
            var here = nav.Boat.transform.position;
            if (Vector3.Distance(here, nav.LastPos) > 1f) { nav.LastPos = here; nav.LastMoveAt = now; }
            if (now < nav.ReverseUntil)
            {
                // reverse only if the stern is clear, otherwise stay and steer
                bool backFree = FreeDistance(nav.Boat, nav.Boat.transform.position + Vector3.up * 1.2f, -fwd.normalized, 8f) > 5f;
                nav.Pad.StickL = new Vector2(Vector3.SignedAngle(fwd, to, Vector3.up) > 0 ? -1f : 1f, backFree ? -1f : 0f);
                return;
            }
            if (now - nav.LastMoveAt > 2f)
            {
                nav.ReverseUntil = now + 1.5f; nav.LastMoveAt = now + 1.5f;
                WinchCore.Log.Info($"[SplitScreen] TEST go {(nav == Navs[1] ? "p2" : "p1")}: stuck, backing off");
                return;
            }
            // Avoidance: among directions around the course to the target, take the one that is clear the
            // farthest (shore, rocks, dock, other boat), preferring ones closer to the target.
            Vector3 want = to.normalized;
            Vector3 origin = nav.Boat.transform.position + Vector3.up * 1.2f;
            float bestScore = float.MinValue; Vector3 bestDir = want; float aheadFree = 99f;
            foreach (float off in new[] { 0f, -25f, 25f, -50f, 50f, -80f, 80f, -115f, 115f })
            {
                var dir = Quaternion.Euler(0f, off, 0f) * want;
                float free = FreeDistance(nav.Boat, origin, dir, 18f);
                if (off == 0f) aheadFree = free;
                float score = Mathf.Min(free, dist) - Mathf.Abs(off) * 0.06f;
                if (score > bestScore) { bestScore = score; bestDir = dir; }
            }
            if (now > nav.NextLog) { nav.NextLog = now + 3f; WinchCore.Log.Info($"[SplitScreen] TEST go {(nav == Navs[1] ? "p2" : "p1")}: {dist:F0} m to go, ahead free {aheadFree:F0} m, turning {Vector3.SignedAngle(want, bestDir, Vector3.up):F0}°"); }
            // partner close ahead: go around and slow down (boats colliding damages both)
            var mate = nav == Navs[1] ? CoopBoat.Primary : CoopBoat.Secondary;
            bool yield_ = false;
            if (mate != null)
            {
                var tm = mate.transform.position - nav.Boat.transform.position; tm.y = 0f;
                float am = Vector3.SignedAngle(fwd, tm, Vector3.up);
                if (tm.magnitude < 15f && Mathf.Abs(am) < 70f)
                {
                    yield_ = true;
                    bestDir = Quaternion.Euler(0f, am > 0f ? -60f : 60f, 0f) * tm.normalized;   // away from the partner
                }
            }
            float angle = Vector3.SignedAngle(fwd, bestDir, Vector3.up);
            float steer = Mathf.Clamp(angle / 40f, -1f, 1f);
            float thrust = Mathf.Abs(angle) < 50f ? Mathf.Clamp01(dist / 15f) * 0.9f + 0.1f : 0.25f;
            if (yield_) thrust = Mathf.Min(thrust, 0.35f);
            // the closer the obstacle ahead, the slower: dead slow over rocks
            thrust = Mathf.Min(thrust, Mathf.Clamp(aheadFree / 14f, 0.18f, 1f));
            if (aheadFree < 8f && FreeDistance(nav.Boat, origin, fwd.normalized, 8f) < 5f) thrust = Mathf.Min(thrust, 0.2f);   // blocked: go slow
            nav.Pad.StickL = new Vector2(steer, thrust);
        }

        /// <summary>How many meters are clear in a direction (a ray just above the water plus two side rays, ignoring own boat and triggers).</summary>
        private static bool _freeDiag;

        /// <summary>The boat hull layer (its body collider): the collision matrix is checked against it.</summary>
        private static int BoatLayer(Player boat)
        {
            var rb = boat.Controller != null ? boat.Controller.GetComponent<Rigidbody>() : null;
            var col = rb != null ? rb.GetComponentsInChildren<Collider>().FirstOrDefault(c => !c.isTrigger) : null;
            return col != null ? col.gameObject.layer : boat.gameObject.layer;
        }

        private static float FreeDistance(Player boat, Vector3 origin, Vector3 dir, float max)
        {
            float best = max;
            var side = Vector3.Cross(Vector3.up, dir).normalized * 1.6f;
            foreach (var o in new[] { origin, origin + side, origin - side })
                foreach (var hit in Physics.RaycastAll(o, dir, max, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (hit.collider == null || hit.collider.transform.IsChildOf(boat.transform)) continue;
                    int lay = hit.collider.gameObject.layer;
                    // an obstacle is only what the boat collides with per the game's physics matrix
                    if (Physics.GetIgnoreLayerCollision(BoatLayer(boat), lay)) continue;
                    var rn = hit.transform.root.name;
                    if (rn == "NavMesh" || rn == "Ocean" || rn == "FollowPlayer" || rn == "HarvestZones") continue;
                    var rb = hit.collider.attachedRigidbody;
                    if (rb != null && boat.Controller != null && rb.gameObject == boat.Controller.gameObject) continue;   // own hull
                    if (rb != null && rb.GetComponentInParent<Player>() == boat) continue;
                    if (hit.distance < best) { best = hit.distance; if (_freeDiag) WinchCore.Log.Info($"[SplitScreen] TEST free: ray hit {hit.collider.name} layer={hit.collider.gameObject.layer} root={hit.transform.root.name} at {hit.distance:F1}"); }
                }
            // seabed ahead: a horizontal ray misses gentle beaches and shallows
            var lat = Vector3.Cross(Vector3.up, dir).normalized * 3f;
            for (float d = 1.5f; d < best; d += 1.5f)
            {
                bool shallow = false;
                foreach (var pt in new[] { new Vector3(origin.x, 30f, origin.z) + dir * d, new Vector3(origin.x, 30f, origin.z) + dir * d + lat, new Vector3(origin.x, 30f, origin.z) + dir * d - lat })
                {
                if (shallow) break;
                foreach (var h in Physics.RaycastAll(pt, Vector3.down, 60f, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (h.point.y < -0.8f || h.point.y > 25f) continue;   // deeper than 0.8 m underwater the hull passes
                    int lay = h.collider.gameObject.layer;
                    if (Physics.GetIgnoreLayerCollision(BoatLayer(boat), lay)) continue;   // the boat doesn't collide with this
                    var rn = h.transform.root.name;
                    if (rn == "NavMesh" || rn == "Ocean" || rn == "FollowPlayer" || rn == "HarvestZones") continue;
                    if (h.collider.transform.IsChildOf(boat.transform)) continue;
                    var rb2 = h.collider.attachedRigidbody;
                    if (rb2 != null && rb2.GetComponentInParent<Player>() != null) continue;   // boats are handled by the horizontal ray
                    shallow = true;
                    if (_freeDiag) WinchCore.Log.Info($"[SplitScreen] TEST free: ground {h.collider.name} layer={h.collider.gameObject.layer} root={h.transform.root.name} y={h.point.y:F2} at {d:F0}");
                    break;
                }
                }
                if (shallow) { best = d; break; }
            }
            return best;
        }

        private static readonly bool[] CamTrack = new bool[2];
        private static readonly float[] CamGain = { 1f, 1f };

        /// <summary>Camera tracking: the right stick keeps the partner's boat in the center of the player's view.</summary>
        private static void CamTrackStep(int i)
        {
            if (!CamTrack[i]) return;
            var cam = i == 1 ? CoopBoat.Cam2 : CoopBoat.Cam1;
            var mate = i == 1 ? CoopBoat.Primary : CoopBoat.Secondary;
            var pad = Pad(i == 1 ? "p2" : "p1");
            if (cam == null || mate == null || pad == null) return;
            var fwd = cam.transform.forward; fwd.y = 0f;
            var to = mate.transform.position - cam.transform.position; to.y = 0f;
            float ang = Vector3.SignedAngle(fwd, to, Vector3.up);   // + means the partner is to the right
            pad.StickR = new Vector2(Mathf.Clamp(ang / 20f * CamGain[i], -1f, 1f), 0f);
        }

        private static void Tap(int i, InputControlType c)
        {
            var who = i == 1 ? "p2" : "p1";
            var pad = Pad(who);
            if (pad == null) return;
            pad.Set(c, true);
            ReleaseAt[who + ":" + c] = Time.unscaledTime + 0.15f;
        }

        private static readonly InputControlType[] SnakeMoves =
        {
            InputControlType.DPadDown, InputControlType.DPadLeft, InputControlType.DPadDown, InputControlType.DPadLeft,
            InputControlType.DPadDown, InputControlType.DPadLeft, InputControlType.DPadUp, InputControlType.DPadLeft,
            InputControlType.DPadDown, InputControlType.DPadDown, InputControlType.DPadRight, InputControlType.DPadDown,
            InputControlType.DPadLeft, InputControlType.DPadLeft, InputControlType.RightBumper,
        };

        private static readonly System.Reflection.FieldInfo HeldField = AccessTools.Field(typeof(GridManager), "currentlyHeldObject");

        /// <summary>
        /// Fisher: sail to a school, A to start, X to fish (autofish runs the minigame),
        /// A to stow the catch in the hold, B to leave when the fish run out; hold full:
        /// leave and stop. Only the virtual gamepad's buttons and stick.
        /// </summary>
        private static void FisherStep(int i, float now)
        {
            var f = Fishers[i];
            if (!f.On || now < f.Next) return;
            f.Next = now + 0.6f;
            var seat = i == 1 ? Seat.P2 : Seat.P1;
            var who = i == 1 ? "p2" : "p1";
            var boat = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
            if (boat == null) return;
            if (now > f.Until) { f.On = false; _autoFish[i] = false; WinchCore.Log.Info($"[SplitScreen] TEST fisher {who}: time is up, caught {f.Caught}"); return; }
            if (Navs[i].Until > 0f) return;   // sailing

            var canvas = seat == Seat.P1 ? CoopUi.P1Canvas : CoopUi.P2Canvas;
            bool minigame = canvas != null && canvas.GetComponentsInChildren<HarvestMinigame>(false)
                .Any(mg => AccessTools.Field(typeof(HarvestMinigame), "isGameRunning")?.GetValue(mg) is bool r && r);
            if (minigame) return;   // autofish presses X in time

            object held;
            List<UIWindowType> windows;
            using (CoopContext.As(seat))
            {
                held = HeldField.GetValue(GameManager.Instance.GridManager);
                windows = GameManager.Instance.UI.ShowingWindowTypes.ToList();
            }
            if (held != null)
            {
                // A to place; if it doesn't fit (cell taken), move the cursor with the D-pad in a snake pattern and A again
                f.PlaceTries++;
                if (f.PlaceTries <= 40)
                {
                    if (f.PlaceTries % 2 == 1) Tap(i, InputControlType.Action1);
                    else Tap(i, SnakeMoves[(f.PlaceTries / 2) % SnakeMoves.Length]);
                    f.Next = now + 0.35f;
                    return;
                }
                // no room found, the hold is full: discard the catch (LT) and leave
                Tap(i, InputControlType.LeftTrigger);
                f.Full = true; f.PlaceTries = 0;
                WinchCore.Log.Info($"[SplitScreen] TEST fisher {who}: hold is full");
                return;
            }
            if (f.PlaceTries > 0) { f.Caught++; f.PlaceTries = 0; WinchCore.Log.Info($"[SplitScreen] TEST fisher {who}: caught #{f.Caught}"); }

            if (Harvesting(seat))
            {
                bool more = f.Poi != null && f.Poi.Stock >= 1f && !f.Full;
                Tap(i, more ? InputControlType.Action3 : InputControlType.Action2);   // X to fish, B to leave
                if (!more) f.Poi = null;
                return;
            }
            if (windows.Count > 0) { Tap(i, InputControlType.Action2); return; }   // close stray windows
            if (f.Full) { f.On = false; _autoFish[i] = false; WinchCore.Log.Info($"[SplitScreen] TEST fisher {who}: done (hold full), caught {f.Caught}"); return; }

            // pick a school: fits the gear, has fish, not at the partner's
            var other = i == 1 ? CoopBoat.Primary : CoopBoat.Secondary;
            HarvestPOI best = null; float bd = float.MaxValue;
            foreach (var h in Object.FindObjectsOfType<HarvestPOI>())
            {
                if (h == null || !h.isActiveAndEnabled || h.IsDredgePOI || h.IsCrabPotPOI || h.Stock < 1f || !CanFishHere(seat, h)) continue;
                if (f.Only != null && h.name.IndexOf(f.Only, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (other != null && Vector3.Distance(h.transform.position, other.transform.position) < 20f) continue;
                if (Fishers[1 - i].Poi != null && Vector3.Distance(h.transform.position, Fishers[1 - i].Poi.transform.position) < 30f) continue;
                float d = Vector3.Distance(h.transform.position, boat.transform.position);
                if (d < bd) { bd = d; best = h; }
            }
            if (best == null) { WinchCore.Log.Info($"[SplitScreen] TEST fisher {who}: no fish nearby"); f.Next = now + 10f; return; }
            f.Poi = best;
            if (Flat(best.transform.position - boat.transform.position) < 3.5f)
            {
                Tap(i, InputControlType.Action1);   // A to start fishing
                f.Next = now + 1.2f;
                return;
            }
            var nav = Navs[i];
            nav.Pad = Pad(who); nav.Boat = boat; nav.Target = best.transform.position; nav.Label = best.name; nav.Radius = 2.5f;
            nav.Until = now + 120f; nav.LastPos = boat.transform.position; nav.LastMoveAt = now; nav.ReverseUntil = 0f;
            nav.Path = WaterRoute(boat.transform.position, nav.Target); nav.PathIdx = 0;
            WinchCore.Log.Info($"[SplitScreen] TEST fisher {who}: going to {best.name}, {bd:F0} m");
        }

        private static readonly InputControlType[] PickMoves =
        {
            InputControlType.DPadRight, InputControlType.DPadDown, InputControlType.DPadRight, InputControlType.DPadDown,
            InputControlType.DPadLeft, InputControlType.DPadLeft, InputControlType.DPadUp, InputControlType.DPadLeft,
            InputControlType.DPadDown, InputControlType.DPadDown, InputControlType.DPadRight, InputControlType.DPadUp,
            InputControlType.DPadUp, InputControlType.DPadUp, InputControlType.DPadRight, InputControlType.DPadRight,
        };

        private static string SelectedOf(Seat seat)
        {
            using (CoopContext.As(seat))
            {
                var es = EventSystem.current;
                var go = es != null ? es.currentSelectedGameObject : null;
                if (go == null) return "";
                var texts = string.Join(" ", go.GetComponentsInChildren<TMPro.TMP_Text>(true).Select(t => t.text));
                return PathOf(go.transform) + " | " + texts;
            }
        }

        private static void PickerStep(int i, float now)
        {
            var pk = Pickers[i];
            if (pk == null || now < pk.Next) return;
            pk.Next = now + 0.35f;
            var seat = i == 1 ? Seat.P2 : Seat.P1;
            string sel = SelectedOf(seat);
            if (sel.IndexOf(pk.Want, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (pk.Press) Tap(i, InputControlType.Action1);
                WinchCore.Log.Info($"[SplitScreen] TEST uiselect {(i == 1 ? "p2" : "p1")}: on \"{pk.Want}\" after {pk.Tries} moves{(pk.Press ? ", A" : "")}");
                Pickers[i] = null;
                return;
            }
            if (++pk.Tries > 40)
            {
                WinchCore.Log.Warn($"[SplitScreen] TEST uiselect {(i == 1 ? "p2" : "p1")}: \"{pk.Want}\" not reached, now on {sel}");
                Pickers[i] = null;
                return;
            }
            Tap(i, PickMoves[(pk.Tries - 1) % PickMoves.Length]);
        }

        private static void TalkStep(int i, float now)
        {
            if (TalkUntil[i] < 0f || now < TalkNext[i]) return;
            TalkNext[i] = now + 1.2f;
            bool running;
            using (CoopContext.As(i == 1 ? Seat.P2 : Seat.P1))
                running = GameManager.Instance.DialogueRunner != null && GameManager.Instance.DialogueRunner.IsDialogueRunning;
            string who = i == 1 ? "p2" : "p1";
            if (!running || now > TalkUntil[i])
            {
                TalkUntil[i] = -1f;
                WinchCore.Log.Info($"[SplitScreen] TEST talk {who}: {(running ? "time is up" : "dialogue over")}");
                return;
            }
            Pad(who)?.Set(InputControlType.Action1, true);
            ReleaseAt[who + ":" + InputControlType.Action1] = now + 0.15f;
        }

        private static void PollLive(float now)
        {
            if (!_live || now < _nextLivePoll) return;
            _nextLivePoll = now + 0.25f;
            try
            {
                string path = Path.Combine(Path.GetDirectoryName(typeof(CoopTest).Assembly.Location) ?? ".", "live.txt");
                if (!File.Exists(path)) return;
                var lines = File.ReadAllLines(path);
                File.Delete(path);
                foreach (var raw in lines) { var l = raw.Trim(); if (l.Length > 0 && !l.StartsWith("#")) Script.Add(l); }
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] TEST live: {e.Message}"); }
        }

        /// <summary>Summary for the live game: time, money, both boats, quests.</summary>
        private static string LiveStatus()
        {
            var sb = new StringBuilder();
            var gm = GameManager.Instance;
            try { sb.Append($"day={gm.Time.Day} time={gm.Time.Time:F3} funds={gm.SaveData.Funds:F2} paused={gm.IsPaused} phase={gm.SaveData.WorldPhase}"); } catch { }
            foreach (var seat in new[] { Seat.P1, Seat.P2 })
            {
                var b = seat == Seat.P2 ? CoopBoat.Secondary : (CoopBoat.Primary ?? gm.Player);
                if (b == null) continue;
                using (CoopContext.As(seat))
                {
                    sb.Append($"\n  {seat}: pos=({b.transform.position.x:F0},{b.transform.position.z:F0}) docked={b.IsDocked}{(b.IsDocked && b.CurrentDock != null ? " at " + b.CurrentDock.name : "")}");
                    try { sb.Append($" layer={gm.Input.GetActiveActionLayer()} windows=[{string.Join(",", gm.UI.ShowingWindowTypes)}]"); } catch { }
                    try { sb.Append($" moveAllowed={b.Controller.IsMovementAllowed}"); } catch { }
                    try { sb.Append($" sanity={b.Sanity.CurrentSanity:F2}"); } catch { }
                    try { sb.Append($" dialogue={(gm.DialogueRunner != null && gm.DialogueRunner.IsDialogueRunning ? gm.DialogueRunner.CurrentNodeName : "-")}"); } catch { }
                    try
                    {
                        var items = gm.SaveData.Inventory?.spatialItems;
                        if (items != null) sb.Append($" hold=[{string.Join(",", items.Select(i => i.id))}]");
                    }
                    catch { }
                }
            }
            try
            {
                foreach (var st in new[] { QuestState.STARTED, QuestState.OFFERED })
                    foreach (var q in gm.QuestManager.GetQuestsByState(st))
                        sb.Append($"\n  quest {q.id} {st} step={q.activeStepId}{(q.hasUnseenUpdate ? " (new)" : "")}");
                sb.Append($"\n  quest done: {string.Join(", ", gm.QuestManager.GetQuestsByState(QuestState.COMPLETED).Select(q => q.id))}");
            }
            catch { }
            return sb.ToString();
        }

        private static void DriveStep(float now)
        {
            if (_driveBoat == null || _drivePad == null) { _driveUntil = -1f; return; }
            var pos = _driveBoat.transform.position;
            var to = _driveTarget - pos; to.y = 0f;
            float dist = to.magnitude;
            if (dist < 3f || now > _driveUntil)
            {
                _drivePad.StickL = Vector2.zero;
                WinchCore.Log.Info($"[SplitScreen] TEST drive done: distance {dist:F1}{(now > _driveUntil ? " (timeout)" : "")}");
                _driveUntil = -1f;
                return;
            }
            var fwd = _driveBoat.transform.forward; fwd.y = 0f;
            float angle = Vector3.SignedAngle(fwd, to, Vector3.up);
            float steer = Mathf.Clamp(angle / 40f, -1f, 1f);
            float thrust = Mathf.Abs(angle) < 50f ? Mathf.Clamp01(dist / 15f) * 0.9f + 0.1f : 0.25f;
            _drivePad.StickL = new Vector2(steer, thrust);
        }
    }

    /// <summary>
    /// In test mode the game does not write save files, so the user's save
    /// stays untouched.
    ///
    /// The save strategy in SaveManager is replaced with a wrapper: reads work like
    /// the real one, writes and deletes do nothing. The rest of the save path
    /// (events, completion callback) runs as usual.
    ///
    /// Why not a patch: blocking SaveGameFile entirely makes casting off hang halfway
    /// (DREDGE saves on casting off and waits for completion). Patching
    /// WindowsSaveStrategy.SaveData fails: MonoMod can't copy its body (generic
    /// parameter), and that one patch breaks the whole PatchAll.
    /// </summary>
    /// <summary>
    /// Winch writes its own save file (dredge-saveN.json: mods, dock,
    /// paint, modded grids) directly, bypassing the game's save strategy.
    /// It is not written in tests either.
    /// </summary>
    [HarmonyPatch(typeof(Winch.Data.ExtendedSaveData), "Write")]
    internal static class NullWriteWinchSave
    {
        private static bool Prefix()
        {
            if (!CoopTest.Active || CoopTest.WritesOn) return true;
            WinchCore.Log.Info("[SplitScreen] TEST: Winch extended save write blocked");
            return false;
        }
    }

    internal sealed class NullWriteSaveStrategy : ISaveStrategy
    {
        private readonly ISaveStrategy _inner;
        public NullWriteSaveStrategy(ISaveStrategy inner) { _inner = inner; }

        public void Init() => _inner.Init();
        public void SaveData<T>(byte[] data, string path, bool backup)
        {
            if (CoopTest.WritesOn) { _inner.SaveData<T>(data, path, backup); WinchCore.Log.Info($"[SplitScreen] TEST: save written ({System.IO.Path.GetFileName(path)})"); return; }
            WinchCore.Log.Info($"[SplitScreen] TEST: save write blocked ({System.IO.Path.GetFileName(path)}, {data?.Length ?? 0} bytes)");
        }
        public bool HasFile(string path) => _inner.HasFile(path);
        public void Delete(int slot)
        {
            if (CoopTest.WritesOn) { _inner.Delete(slot); return; }
            WinchCore.Log.Info($"[SplitScreen] TEST: save delete blocked (slot {slot})");
        }
        public void OnDestroy() => _inner.OnDestroy();
        public string GetFilePath(int slot) => _inner.GetFilePath(slot);
        public string GetFilePathPre1_2(int slot) => _inner.GetFilePathPre1_2(slot);
        public string GetMetaFilePath() => _inner.GetMetaFilePath();
        public T GetData<T>(string path) => _inner.GetData<T>(path);

        public static void InstallIfNeeded()
        {
            var sm = GameManager.Instance?.SaveManager;
            if (sm == null) return;
            var f = AccessTools.Field(typeof(SaveManager), "saveStrategy");
            if (!(f?.GetValue(sm) is ISaveStrategy cur) || cur is NullWriteSaveStrategy) return;
            f.SetValue(sm, new NullWriteSaveStrategy(cur));
            WinchCore.Log.Info($"[SplitScreen] TEST: save strategy wrapped ({cur.GetType().Name}) — nothing will be written");
        }
    }

    /// <summary>Records screen frames (with UI) to timestamped JPGs, for GIFs in the README.</summary>
    internal sealed class FrameRecorder : MonoBehaviour
    {
        public string Dir; public float Seconds, Fps; public int Width;
        private System.Collections.IEnumerator Start()
        {
            float start = Time.unscaledTime, next = start;
            int n = 0;
            var times = new System.Text.StringBuilder();
            while (Time.unscaledTime - start < Seconds)
            {
                yield return new WaitForEndOfFrame();
                if (Time.unscaledTime < next) continue;
                next += 1f / Fps;
                var full = ScreenCapture.CaptureScreenshotAsTexture();
                int h = Mathf.RoundToInt(Width * (float)full.height / full.width);
                // the capture is already in screen gamma: downscale without color conversion, or the frame gets lighter
                var rt = RenderTexture.GetTemporary(Width, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                Graphics.Blit(full, rt);
                var prev = RenderTexture.active; RenderTexture.active = rt;
                var small = new Texture2D(Width, h, TextureFormat.RGB24, false);
                small.ReadPixels(new Rect(0, 0, Width, h), 0, 0); small.Apply();
                RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt);
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(Dir, $"f{++n:D4}.jpg"), small.EncodeToJPG(90));
                times.AppendLine($"f{n:D4}.jpg {(Time.unscaledTime - start):F3}");
                Destroy(full); Destroy(small);
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(Dir, "times.txt"), times.ToString());
            WinchCore.Log.Info($"[SplitScreen] TEST record done: {n} frames -> {Dir}");
            Destroy(gameObject);
        }
    }

    /// <summary>Screenshot at the end of the frame (what goes to the screen), to compare with ScreenCapture.</summary>
    internal sealed class EofGrab : MonoBehaviour
    {
        public string File;
        private System.Collections.IEnumerator Start()
        {
            yield return new WaitForEndOfFrame();
            var tex = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0); tex.Apply();
            System.IO.File.WriteAllBytes(File, tex.EncodeToPNG());
            Destroy(tex);
            WinchCore.Log.Info($"[SplitScreen] TEST eofgrab {System.IO.Path.GetFileName(File)}");
            Destroy(gameObject);
        }
    }
}
