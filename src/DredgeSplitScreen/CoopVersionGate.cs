using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Co-op only on tested DREDGE versions (CoopRules.SupportedGameVersions).
    /// If the game updates to an unknown version, co-op stays off: the "Co-op (2 players)" button
    /// shows an explanation instead of the co-op slots, CoopBoat.TrySetup refuses. Single-player
    /// works as usual. This way a game update can't break co-op saves.
    /// </summary>
    internal static class CoopVersionGate
    {
        public const string KeyBlocked = "coop.version-blocked";
        public const string KeyOk = "coop.ok";

        /// <summary>Version override for testing (test command gameversion).</summary>
        public static string Override;
        public static string Current => Override ?? Application.version;
        public static bool Supported => CoopRules.GameVersionSupported(Current);
        public static bool LastShown { get; private set; }
        private static bool _logged;

        /// <summary>Whether co-op may be enabled; if not, logs it (once per launch).</summary>
        public static bool Allow()
        {
            if (Supported) return true;
            if (!_logged)
            {
                _logged = true;
                WinchCore.Log.Warn($"[SplitScreen] version: DREDGE {Current} is not supported (tested: {string.Join(", ", CoopRules.SupportedGameVersions)}) — co-op disabled");
            }
            return false;
        }

        /// <summary>Dialog explaining why co-op is disabled.</summary>
        public static void ShowBlocked()
        {
            Allow();
            LastShown = true;
            string tested = string.Join(", ", CoopRules.SupportedGameVersions);
            CoopMenu.SetRuntimeString(KeyBlocked, CoopMenu.IsRussian()
                ? $"Кооп выключен\n\nМод проверен на DREDGE {tested}, а у вас версия {Current}. Чтобы обновление игры не испортило кооп-сохранения, кооп включится после обновления мода.\n\nОдиночная игра работает как обычно."
                : $"Co-op is disabled\n\nThe mod was tested on DREDGE {tested}, but you have version {Current}. So that the game update can't damage your co-op saves, co-op will be back once the mod is updated.\n\nSingle-player works as usual.");
            var dm = GameManager.Instance != null ? GameManager.Instance.DialogManager : null;
            if (dm == null) return;
            dm.ShowDialog(new DialogOptions
            {
                text = KeyBlocked,
                showScrim = true,
                buttonOptions = new[] { new DialogButtonOptions { buttonString = KeyOk, id = 0, hideOnButtonPress = true, isBackOption = true } },
            }, r => { });
        }
    }
}
