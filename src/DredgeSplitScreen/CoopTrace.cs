using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Подробная запись — отдельно от журнала Winch (решение владельца 2026-12-07:
    /// «сжимать, но все данные важны»).
    ///
    /// Журнал Winch — только события (пауза, сон, сохранение, удары, ошибки). Всё
    /// частое — стики, путь ввода P2, скорость и место лодок, отсечение мира,
    /// радиальное меню, сводка контекста — пишется сюда, без потерь:
    ///
    ///   # coop-trace v1 start=… mod=… game=…      заголовок; время строк — секунды от start
    ///   S 12.25 s1=0.00,0.98 v1=3.6               замер раз в 0,25 с: только изменившиеся поля;
    ///                                             замера нет — ничего не изменилось
    ///   N 12.40 culling requeried (bands)         заметка категории
    ///   R 15.00 culling 7                         та же заметка повторилась ещё 7 раз к 15.00
    ///
    /// Файл: Logs/coop-trace/coop-trace-&lt;дата-время&gt;.txt; при выходе из игры (и при
    /// следующем запуске, если игра упала) сжимается в .txt.gz; хранятся последние 5.
    /// Развернуть в полную таблицу: tools/trace.py.
    /// </summary>
    internal static class CoopTrace
    {
        public const float SampleEvery = 0.25f;
        private const int Keep = 5;

        private static StreamWriter _w;
        private static string _path;
        private static float _t0;
        private static float _nextSample, _nextFlush;
        private static readonly Dictionary<string, string> Last = new Dictionary<string, string>();
        private static readonly Dictionary<string, string> Cur = new Dictionary<string, string>();
        private static readonly Dictionary<string, string> LastNote = new Dictionary<string, string>();
        private static readonly Dictionary<string, int> Repeats = new Dictionary<string, int>();
        private static readonly StringBuilder Line = new StringBuilder(256);
        private static readonly Dictionary<string, Vector2> Written = new Dictionary<string, Vector2>();

        /// <summary>Стадия выпуска: мод в бете (решение владельца 2026-12-07).</summary>
        public const string Stage = "beta";

        public static string ModVersion
        {
            get { var v = typeof(CoopTrace).Assembly.GetName().Version; return $"{v.Major}.{v.Minor}.{v.Build}"; }
        }

        private static string WinchVersion()
        {
            try
            {
                var m = typeof(WinchCore).Assembly.GetType("Winch.Util.VersionUtil")?.GetMethod("GetVersion",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                if (m?.Invoke(null, null) is string s && s.Length > 0) return s;
            }
            catch { }
            return typeof(WinchCore).Assembly.GetName().Version?.ToString() ?? "?";
        }

        /// <summary>
        /// Первая строка мода в журнале при каждом запуске: версии мода, игры, Winch, Unity,
        /// система и язык системы. Язык игры и дополнения известны позже — EnvironmentLine.
        /// </summary>
        public static string StartLine() =>
            $"==== DREDGE Split-Screen Co-op {ModVersion} ({Stage}) | game {Application.version}{(CoopRules.GameVersionSupported(Application.version) ? " (supported)" : " (NOT supported: co-op disabled)")} | Winch {WinchVersion()} | " +
            $"Unity {Application.unityVersion} | {SystemInfo.operatingSystem} | system language {Application.systemLanguage}";

        private static bool _envLogged;

        /// <summary>
        /// Один раз за запуск, когда главное меню готово: язык игры и дополнения —
        /// в журнал Winch и в запись.
        /// </summary>
        public static void LogEnvironment()
        {
            if (_envLogged) return;
            _envLogged = true;
            string lang = "?";
            try { lang = UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocale?.Identifier.Code ?? "?"; } catch { }
            string Has(Entitlement e)
            {
                try { var em = GameManager.Instance?.EntitlementManager; return em == null ? "?" : em.GetHasEntitlement(e) ? "yes" : "no"; }
                catch { return "?"; }
            }
            var line = $"==== game language {lang} | DLC The Pale Reach={Has(Entitlement.DLC_1)} The Iron Rig={Has(Entitlement.DLC_2)} Deluxe={Has(Entitlement.DELUXE)}";
            WinchCore.Log.Info("[SplitScreen] " + line);
            try { if (_w != null) { _w.WriteLine("# " + line); _w.Flush(); } } catch { }
        }

        public static string Dir => Path.Combine(Path.Combine(Paths.GameRootPath, "Logs"), "coop-trace");
        public static string CurrentPath => _path;

        public static void Open()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                foreach (var old in Directory.GetFiles(Dir, "coop-trace-*.txt")) Compress(old);   // после падения
                Prune();
                var start = DateTime.Now;
                _path = Path.Combine(Dir, "coop-trace-" + start.ToString("yyyy-MM-dd-HH_mm_ss", CultureInfo.InvariantCulture) + ".txt");
                _w = new StreamWriter(_path, false, new UTF8Encoding(false));
                _t0 = Time.unscaledTime;
                _w.WriteLine($"# coop-trace v1 start={start:yyyy-MM-ddTHH:mm:ss.fff} every={Str(SampleEvery)}");
                _w.WriteLine("# " + StartLine());
                _w.Flush();
                Application.quitting += Close;
                WinchCore.Log.Info($"[SplitScreen] trace: {_path} (частые данные — там; развернуть: tools/trace.py)");
            }
            catch (Exception e)
            {
                _w = null;
                WinchCore.Log.Warn($"[SplitScreen] trace: not opened: {e.Message}");
            }
        }

        private static string T => Str(Time.unscaledTime - _t0);

        private static string Str(float f) => f.ToString("0.00", CultureInfo.InvariantCulture);

        /// <summary>Заметка категории. Та же, что прошлая в этой категории, — только счётчик повторов.</summary>
        public static void Note(string cat, string text)
        {
            if (_w == null) return;
            try
            {
                if (LastNote.TryGetValue(cat, out var prev) && prev == text)
                {
                    Repeats[cat] = (Repeats.TryGetValue(cat, out var n) ? n : 0) + 1;
                    return;
                }
                FlushRepeat(cat);
                LastNote[cat] = text;
                _w.Write("N "); _w.Write(T); _w.Write(' '); _w.Write(cat); _w.Write(' ');
                _w.WriteLine(text.Replace('\n', ' ').Replace('\r', ' '));
            }
            catch { }
        }

        private static void FlushRepeat(string cat)
        {
            if (!Repeats.TryGetValue(cat, out var n) || n == 0) return;
            Repeats[cat] = 0;
            _w.WriteLine($"R {T} {cat} {n}");
        }

        /// <summary>Поле очередного замера (вызывается из Sample).</summary>
        private static void Field(string key, string value) => Cur[key] = value;

        private static string V2(Vector2 v) => Str(v.x) + "," + Str(v.y);

        /// <summary>Каждый кадр: замер раз в 0,25 с, сброс на диск раз в 2 с.</summary>
        public static void Tick()
        {
            if (_w == null) return;
            float now = Time.unscaledTime;
            if (now >= _nextSample)
            {
                _nextSample = now + SampleEvery;
                try { Sample(); } catch (Exception e) { Note("trace", "sample failed: " + e.Message); }
            }
            if (now >= _nextFlush)
            {
                _nextFlush = now + 2f;
                try { _w.Flush(); } catch { }
            }
        }

        private static void Sample()
        {
            Cur.Clear();
            if (CoopInput.IsReady)
            {
                Field("s1", V2(CoopInput.GetP1Move()));
                Field("s2", V2(CoopInput.GetP2Move()));
            }
            if (CoopBoat.IsActive)
            {
                Boat("1", CoopBoat.Primary);
                Boat("2", CoopBoat.Secondary);
                foreach (var kv in CoopBoat.TraceP2()) Field(kv.Key, kv.Value);
            }
            Line.Length = 0;
            foreach (var kv in Cur)
            {
                if (Last.TryGetValue(kv.Key, out var old) && old == kv.Value) continue;
                Last[kv.Key] = kv.Value;
                Line.Append(' ').Append(kv.Key).Append('=').Append(kv.Value);
            }
            // поле пропало (кооп выключен) — пишем «-», чтобы развёртка не тянула старое
            foreach (var k in Last.Keys.Where(k => !Cur.ContainsKey(k) && Last[k] != "-").ToList())
            {
                Last[k] = "-";
                Line.Append(' ').Append(k).Append("=-");
            }
            if (Line.Length == 0) return;
            _w.Write("S "); _w.Write(T); _w.WriteLine(Line.ToString());
        }

        private static void Boat(string n, Player p)
        {
            if (p == null) return;
            // место — с точностью до метра; качка на волне у границы округления не пишется:
            // новое значение, только когда лодка ушла от записанной точки на метр
            var pos = new Vector2(p.transform.position.x, p.transform.position.z);
            if (!Written.TryGetValue(n, out var w) || (pos - w).magnitude >= 1f) Written[n] = w = pos;
            Field("pos" + n, Mathf.Round(w.x).ToString("0", CultureInfo.InvariantCulture) + "," + Mathf.Round(w.y).ToString("0", CultureInfo.InvariantCulture));
            var rb = p.Controller != null ? p.Controller.GetComponent<Rigidbody>() : null;
            Field("v" + n, rb == null ? "?" : rb.velocity.magnitude.ToString("0.0", CultureInfo.InvariantCulture));
            Field("dock" + n, p.IsDocked ? "1" : "0");
        }

        public static void Close()
        {
            if (_w == null) return;
            try
            {
                foreach (var cat in Repeats.Keys.ToList()) FlushRepeat(cat);
                _w.WriteLine($"# end t={T}");
                _w.Dispose();
            }
            catch { }
            _w = null;
            Compress(_path);
        }

        private static void Compress(string txt)
        {
            try
            {
                using (var src = File.OpenRead(txt))
                using (var dst = File.Create(txt + ".gz"))
                using (var gz = new GZipStream(dst, System.IO.Compression.CompressionLevel.Optimal))
                    src.CopyTo(gz);
                File.Delete(txt);
            }
            catch { }
        }

        private static void Prune()
        {
            try
            {
                foreach (var f in Directory.GetFiles(Dir, "coop-trace-*.txt.gz").OrderByDescending(f => f).Skip(Keep - 1))
                    File.Delete(f);
            }
            catch { }
        }
    }
}
