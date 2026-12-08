using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Кооп — только на проверенных версиях DREDGE (CoopRules.SupportedGameVersions).
    /// Игра обновилась до незнакомой версии — кооп не включается: кнопка «Кооп (2 игрока)»
    /// показывает объяснение вместо кооп-слотов, CoopBoat.TrySetup отказывает. Одиночная
    /// игра работает как обычно. Так обновление игры не ломает кооп-сохранения.
    /// </summary>
    internal static class CoopVersionGate
    {
        public const string KeyBlocked = "coop.version-blocked";
        public const string KeyOk = "coop.ok";

        /// <summary>Подмена версии для проверки (тестовая команда gameversion).</summary>
        public static string Override;
        public static string Current => Override ?? Application.version;
        public static bool Supported => CoopRules.GameVersionSupported(Current);
        public static bool LastShown { get; private set; }
        private static bool _logged;

        /// <summary>Можно ли включать кооп; если нет — в журнал (один раз за запуск).</summary>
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

        /// <summary>Окно с объяснением, почему кооп выключен.</summary>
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
