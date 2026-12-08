using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace DredgeCoopSetup
{
    /// <summary>
    /// Установка: Winch — в папку игры (как его ставит DREDGE Mod Manager), мод — в
    /// Mods/&lt;ModGUID&gt;/, мод включается в mod_list.json. Мод — из последнего выпуска на
    /// GitHub; Winch — всегда ровно проверенная версия (WinchPinned) по прямой ссылке, архив
    /// сверяется по SHA-256 (новый выпуск Winch или подменённый файл мод не сломают).
    /// Для проверки можно подложить свои архивы (--winch-zip, --mod-zip).
    /// </summary>
    internal sealed class Installer
    {
        public const string ModGuid = "ZoZeck.DredgeSplitScreenCoop";
        public const string ModRepo = "ZoZeck/dredge-split-screen-coop";
        public const string ModAsset = ModGuid + ".zip";
        public static string BugReportUrl => "https://github.com/" + ModRepo + "/issues/new?template=" + Text.T.BugTemplate;
        public const string WinchRepo = "DREDGE-Mods/Winch";
        public const string WinchAsset = "Winch.zip";

        public string WinchZip, ModZip;           // свои архивы вместо загрузки (для проверки)
        public bool InstallWinch = true;
        public Action<string, int> Progress = (s, p) => { };

        /// <summary>Версия Winch, на которой мод проверен (= MinWinchVersion в mod_meta.json мода).
        /// Новую версию Winch — сначала проверить, потом сменить здесь версию, ссылку и SHA-256
        /// (SHA-256 GitHub показывает у файла выпуска: gh api repos/DREDGE-Mods/Winch/releases).</summary>
        public const string WinchPinned = "0.6.2";
        public const string WinchUrl = "https://github.com/DREDGE-Mods/Winch/releases/download/v0.6.2/Winch.zip";
        public const string WinchSha256 = "f3e0f70b2a134165a94180e94955a8b1023db93aa929c70eeee81be81c238019";

        public static string ModDir(string game) => Path.Combine(game, "Mods", ModGuid);

        /// <summary>Версия установленного Winch: mod_meta.json в корне игры (ModGUID hacktix.winch); null — Winch нет.</summary>
        public static string WinchVersion(string game)
        {
            if (!WinchInstalled(game)) return null;
            try
            {
                var meta = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(game, "mod_meta.json")));
                if (meta != null && meta.TryGetValue("Version", out var v) && v is string s && s.Length > 0) return s;
            }
            catch { }
            return "?";
        }

        /// <summary>Установленный Winch против проверенного: None — нет или версия непонятна,
        /// Older — старее, Same — та самая, Newer — новее (мод может работать с ошибками).</summary>
        public enum WinchStatus { None, Older, Same, Newer }

        public static WinchStatus Compare(string version)
        {
            if (!TryVersion(version, out var have) || !TryVersion(WinchPinned, out var pin)) return WinchStatus.None;
            int c = Norm(have).CompareTo(Norm(pin));
            return c < 0 ? WinchStatus.Older : c > 0 ? WinchStatus.Newer : WinchStatus.Same;
        }

        private static Version Norm(Version v) => new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

        private static bool TryVersion(string s, out Version v)
        {
            v = null;
            if (string.IsNullOrEmpty(s)) return false;
            var core = new string(s.TrimStart('v', 'V').TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
            if (core.Count(c => c == '.') == 0) core += ".0";
            return Version.TryParse(core, out v);
        }
        public static bool WinchInstalled(string game) => File.Exists(Path.Combine(game, "Winch.dll")) && File.Exists(Path.Combine(game, "winhttp.dll"));
        public static bool ModInstalled(string game) => File.Exists(Path.Combine(ModDir(game), "mod_meta.json"));

        public static bool GameRunning(string game)
        {
            try
            {
                var exe = Path.GetFullPath(Path.Combine(game, GameLocator.Exe));
                return Process.GetProcessesByName("DREDGE").Any(p =>
                {
                    try { return string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase); }
                    catch { return true; }   // нет доступа к процессу — считаем, что это игра
                });
            }
            catch { return false; }
        }

        public void Install(string game)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var temp = Path.Combine(Path.GetTempPath(), "DredgeCoopSetup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                if (InstallWinch)
                {
                    string winch = WinchZip ?? DownloadWinch(temp);
                    Progress(Text.T.InstallingWinch, 45);
                    Extract(winch, game, stripSingleFolder: true);
                }
                string mod = ModZip ?? Download(ModRepo, ModAsset, temp, Text.T.DownloadingMod, 50, 80);
                Progress(Text.T.InstallingMod, 85);
                var dir = ModDir(game);
                if (Directory.Exists(dir))
                    foreach (var f in Directory.GetFiles(dir, "*.dll")) File.Delete(f);   // старая версия мода; сохранения не здесь
                Directory.CreateDirectory(dir);
                Extract(mod, dir, stripSingleFolder: true);
                EnableInModList(game, true);
                Progress(Text.T.Done, 100);
            }
            finally
            {
                try { Directory.Delete(temp, true); } catch { }
            }
        }

        public void Uninstall(string game)
        {
            var dir = ModDir(game);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            EnableInModList(game, false);
            Progress(Text.T.Removed, 100);
        }

        /// <summary>Скачать проверенный Winch по прямой ссылке и сверить SHA-256: не совпало — ничего не ставим.</summary>
        private string DownloadWinch(string temp)
        {
            var file = Path.Combine(temp, WinchAsset);
            Fetch(WinchUrl, file, Text.T.DownloadingWinch, 5, 40);
            string sha;
            using (var s = File.OpenRead(file))
            using (var h = System.Security.Cryptography.SHA256.Create())
                sha = BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
            if (sha != WinchSha256) throw new Exception(Text.T.BadHash);
            return file;
        }

        /// <summary>Скачать файл последнего выпуска репозитория GitHub.</summary>
        private string Download(string repo, string asset, string temp, string what, int p0, int p1)
        {
            Progress(what, p0);
            string url;
            using (var wc = Client())
            {
                string json;
                try { json = wc.DownloadString($"https://api.github.com/repos/{repo}/releases/latest"); }
                catch (WebException e) when (e.Response is HttpWebResponse r && r.StatusCode == HttpStatusCode.NotFound)
                { throw new Exception(string.Format(Text.T.NoRelease, repo)); }
                catch (WebException e) when (e.Response == null)
                { throw new Exception(Text.T.NoInternet); }
                var rel = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                var assets = (rel["assets"] as System.Collections.ArrayList)?.Cast<Dictionary<string, object>>() ?? Enumerable.Empty<Dictionary<string, object>>();
                var a = assets.FirstOrDefault(x => string.Equals(x["name"] as string, asset, StringComparison.OrdinalIgnoreCase))
                        ?? assets.FirstOrDefault(x => (x["name"] as string ?? "").EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
                if (a == null) throw new Exception(string.Format(Text.T.NoAsset, asset, repo));
                url = a["browser_download_url"] as string;
            }
            var file = Path.Combine(temp, asset);
            Fetch(url, file, what, p0, p1);
            return file;
        }

        private void Fetch(string url, string file, string what, int p0, int p1)
        {
            Progress(what, p0);
            using (var wc = Client())
            {
                wc.DownloadProgressChanged += (s, e) => Progress($"{what} {e.ProgressPercentage}%", p0 + (p1 - p0) * e.ProgressPercentage / 100);
                var done = new System.Threading.ManualResetEvent(false);
                Exception err = null;
                wc.DownloadFileCompleted += (s, e) => { err = e.Error; done.Set(); };
                wc.DownloadFileAsync(new Uri(url), file);
                done.WaitOne();
                if (err is WebException we && we.Response == null) throw new Exception(Text.T.NoInternet);
                if (err != null) throw err;
            }
        }

        private static WebClient Client()
        {
            var wc = new WebClient { Encoding = Encoding.UTF8 };
            wc.Headers[HttpRequestHeader.UserAgent] = "DredgeCoopSetup";
            return wc;
        }

        /// <summary>Распаковать с заменой; если всё лежит в одной папке верхнего уровня — без неё.</summary>
        private static void Extract(string zip, string target, bool stripSingleFolder)
        {
            using (var z = ZipFile.OpenRead(zip))
            {
                var files = z.Entries.Where(e => e.Name.Length > 0).ToList();
                string prefix = "";
                if (stripSingleFolder)
                {
                    var tops = files.Select(e => e.FullName.Replace('\\', '/').Split('/')).Where(p => p.Length > 1).Select(p => p[0]).Distinct().ToList();
                    if (tops.Count == 1 && files.All(e => e.FullName.Replace('\\', '/').StartsWith(tops[0] + "/"))) prefix = tops[0] + "/";
                }
                var root = Path.GetFullPath(target);
                foreach (var e in files)
                {
                    var rel = e.FullName.Replace('\\', '/').Substring(prefix.Length);
                    var dest = Path.GetFullPath(Path.Combine(root, rel));
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;   // путь вне папки — пропустить
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    e.ExtractToFile(dest, true);
                }
            }
        }

        /// <summary>mod_list.json Winch: { "GUID": true, ... } — включить или убрать мод.</summary>
        private static void EnableInModList(string game, bool on)
        {
            var path = Path.Combine(game, "mod_list.json");
            var ser = new JavaScriptSerializer();
            var list = new Dictionary<string, object>();
            try { if (File.Exists(path)) list = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(path)) ?? list; } catch { }
            if (on) list[ModGuid] = true; else list.Remove(ModGuid);
            var sb = new StringBuilder("{\n");
            sb.Append(string.Join(",\n", list.Select(kv => $"  {ser.Serialize(kv.Key)}: {ser.Serialize(kv.Value)}")));
            sb.Append("\n}");
            File.WriteAllText(path, sb.ToString());
        }
    }
}
