using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DredgeCoopSetup
{
    /// <summary>Finds the DREDGE folder: Steam libraries, GOG, common paths.</summary>
    internal static class GameLocator
    {
        public const string Exe = "DREDGE.exe";

        public static string Find()
        {
            foreach (var dir in Candidates())
                if (IsGameFolder(dir)) return dir;
            return null;
        }

        public static bool IsGameFolder(string dir) =>
            !string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, Exe)) && Directory.Exists(Path.Combine(dir, "DREDGE_Data"));

        /// <summary>Microsoft Store version (WindowsApps folder) — Winch doesn't work with it.</summary>
        public static bool IsStoreVersion(string dir) =>
            dir != null && dir.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0;

        private static IEnumerable<string> Candidates()
        {
            foreach (var lib in SteamLibraries())
                yield return Path.Combine(lib, "steamapps", "common", "DREDGE");
            foreach (var g in GogFolders()) yield return g;
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                yield return Path.Combine(drive.Name, "Program Files (x86)", "Steam", "steamapps", "common", "DREDGE");
                yield return Path.Combine(drive.Name, "SteamLibrary", "steamapps", "common", "DREDGE");
                yield return Path.Combine(drive.Name, "GOG Games", "DREDGE");
            }
        }

        private static IEnumerable<string> SteamLibraries()
        {
            var roots = new List<string>();
            foreach (var (hive, key, value) in new[]
            {
                (Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                (Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
            })
            {
                try { if (hive.OpenSubKey(key)?.GetValue(value) is string s && s.Length > 0) roots.Add(s.Replace('/', '\\')); }
                catch { }
            }
            foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                yield return root;
                // libraryfolders.vdf: "path"  "D:\\SteamLibrary"
                var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                string text = null;
                try { if (File.Exists(vdf)) text = File.ReadAllText(vdf); } catch { }
                if (text == null) continue;
                foreach (Match m in Regex.Matches(text, "\"path\"\\s*\"([^\"]+)\""))
                    yield return m.Groups[1].Value.Replace(@"\\", @"\");
            }
        }

        private static IEnumerable<string> GogFolders()
        {
            var found = new List<string>();
            try
            {
                using (var games = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games"))
                    if (games != null)
                        foreach (var id in games.GetSubKeyNames())
                            using (var g = games.OpenSubKey(id))
                                if ((g?.GetValue("gameName") as string ?? "").IndexOf("DREDGE", StringComparison.OrdinalIgnoreCase) >= 0
                                    && g.GetValue("path") is string p)
                                    found.Add(p);
            }
            catch { }
            return found;
        }
    }
}
