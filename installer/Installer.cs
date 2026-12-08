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
    /// Install: Winch into the game folder (the way DREDGE Mod Manager installs it), the mod into
    /// Mods/&lt;ModGUID&gt;/, and the mod is enabled in mod_list.json. The mod comes from the latest
    /// GitHub release; Winch is always exactly the tested version (WinchPinned) via a direct link, and the archive
    /// is verified by SHA-256 (a new Winch release or a tampered file won't break the mod).
    /// For testing you can supply your own archives (--winch-zip, --mod-zip).
    /// </summary>
    internal sealed class Installer
    {
        public const string ModGuid = "ZoZeck.DredgeSplitScreenCoop";
        public const string ModRepo = "ZoZeck/dredge-split-screen-coop";
        public const string ModAsset = ModGuid + ".zip";
        public static string BugReportUrl => "https://github.com/" + ModRepo + "/issues/new?template=" + Text.T.BugTemplate;
        public const string WinchRepo = "DREDGE-Mods/Winch";
        public const string WinchAsset = "Winch.zip";

        public string WinchZip, ModZip;           // local archives instead of downloading (for testing)
        public bool InstallWinch = true;
        public Action<string, int> Progress = (s, p) => { };

        /// <summary>The Winch version the mod is tested on (= MinWinchVersion in the mod's mod_meta.json).
        /// For a new Winch version: test it first, then change the version, link and SHA-256 here
        /// (GitHub shows the SHA-256 for a release file: gh api repos/DREDGE-Mods/Winch/releases).</summary>
        public const string WinchPinned = "0.6.2";
        public const string WinchUrl = "https://github.com/DREDGE-Mods/Winch/releases/download/v0.6.2/Winch.zip";
        public const string WinchSha256 = "f3e0f70b2a134165a94180e94955a8b1023db93aa929c70eeee81be81c238019";

        public static string ModDir(string game) => Path.Combine(game, "Mods", ModGuid);

        /// <summary>Installed Winch version: mod_meta.json in the game root (ModGUID hacktix.winch); null if there is no Winch.</summary>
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

        /// <summary>Installed Winch vs the tested one: None - missing or unknown version,
        /// Older - older, Same - the same, Newer - newer (the mod may misbehave).</summary>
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
                    catch { return true; }   // no access to the process: assume it is the game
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
                    foreach (var f in Directory.GetFiles(dir, "*.dll")) File.Delete(f);   // old mod version; saves are not here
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

        /// <summary>Download the tested Winch via the direct link and verify SHA-256: on mismatch, install nothing.</summary>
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

        /// <summary>Download a file from the latest release of a GitHub repository.</summary>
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

        /// <summary>Extract, overwriting; if everything is in a single top-level folder, extract without it.</summary>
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
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;   // path outside the folder: skip
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    e.ExtractToFile(dest, true);
                }
            }
        }

        /// <summary>Winch's mod_list.json: { "GUID": true, ... }; enable or remove the mod.</summary>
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
