using System.Globalization;

namespace DredgeCoopSetup
{
    /// <summary>Тексты окна: русский — если Windows на русском, иначе английский.</summary>
    internal sealed class Text
    {
        public static readonly Text T = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? Ru() : En();

        public string WinchOld, WinchOk, WinchUpdate, WinchKeep,
            Title, GameFolder, Browse, Found, NotFound, NotGame, Store, WinchState, WinchNone, WinchHave,
            InstallWinch, Install, Update, Uninstall, Running, DownloadingWinch, InstallingWinch, DownloadingMod,
            InstallingMod, Done, DoneHint, ReportBug, BugTemplate, Removed, Failed, NoAsset, OpenFolder, Close, Beta, PickTitle, NoAccess;

        private static Text En() => new Text
        {
            Title = "DREDGE Split-Screen Co-op — Setup",
            GameFolder = "DREDGE game folder",
            Browse = "Browse…",
            Found = "DREDGE found",
            NotFound = "DREDGE was not found automatically — choose the game folder.",
            NotGame = "This folder has no DREDGE.exe — choose the game folder.",
            Store = "This is the Microsoft Store version: mods (Winch) do not work with it. Use Steam or GOG.",
            WinchState = "Mod loader Winch: {0}",
            WinchNone = "not installed — will be downloaded",
            WinchHave = "installed",
            WinchOld = "version {0} is too old (the mod needs {1} or newer) — it will be updated",
            WinchOk = "version {0} — fits the mod",
            WinchUpdate = "Update Winch to the latest version",
            WinchKeep = "Update Winch anyway (not required)",
            InstallWinch = "Install or update Winch (mod loader)",
            Install = "Install",
            Update = "Update",
            Uninstall = "Remove the mod",
            Running = "DREDGE is running — close the game and try again.",
            DownloadingWinch = "Downloading Winch…",
            InstallingWinch = "Installing Winch…",
            DownloadingMod = "Downloading the mod…",
            InstallingMod = "Installing the mod…",
            Done = "Done!",
            DoneHint = "Start DREDGE: the main menu now has a Co-op (2 players) button. Connect two gamepads.",
            Removed = "The mod has been removed. Co-op saves are kept.",
            Failed = "Something went wrong: {0}",
            NoAsset = "No {0} in the latest release of {1}.",
            OpenFolder = "Open game folder",
            Close = "Close",
            Beta = "Beta · Windows · two gamepads",
            ReportBug = "Report a bug",
            BugTemplate = "bug_report.yml",
            PickTitle = "Choose the DREDGE folder (the one with DREDGE.exe)",
            NoAccess = "No permission to write to the game folder. Run the setup as administrator.",
        };

        private static Text Ru() => new Text
        {
            Title = "DREDGE Split-Screen Co-op — установка",
            GameFolder = "Папка игры DREDGE",
            Browse = "Обзор…",
            Found = "DREDGE найдена",
            NotFound = "DREDGE не найдена автоматически — укажите папку игры.",
            NotGame = "В этой папке нет DREDGE.exe — укажите папку игры.",
            Store = "Это версия из Microsoft Store: моды (Winch) с ней не работают. Нужна версия Steam или GOG.",
            WinchState = "Загрузчик модов Winch: {0}",
            WinchNone = "не установлен — будет скачан",
            WinchHave = "установлен",
            WinchOld = "версия {0} устарела (мод требует {1} или новее) — будет обновлён",
            WinchOk = "версия {0} — подходит моду",
            WinchUpdate = "Обновить Winch до последней версии",
            WinchKeep = "Всё равно обновить Winch (не обязательно)",
            InstallWinch = "Установить или обновить Winch (загрузчик модов)",
            Install = "Установить",
            Update = "Обновить",
            Uninstall = "Удалить мод",
            Running = "DREDGE запущена — закройте игру и попробуйте снова.",
            DownloadingWinch = "Скачиваю Winch…",
            InstallingWinch = "Устанавливаю Winch…",
            DownloadingMod = "Скачиваю мод…",
            InstallingMod = "Устанавливаю мод…",
            Done = "Готово!",
            DoneHint = "Запустите DREDGE: в главном меню появится кнопка «Кооп (2 игрока)». Подключите два геймпада.",
            Removed = "Мод удалён. Кооп-сохранения остались.",
            Failed = "Что-то пошло не так: {0}",
            NoAsset = "В последнем выпуске {1} нет файла {0}.",
            OpenFolder = "Открыть папку игры",
            Close = "Закрыть",
            Beta = "Бета · Windows · два геймпада",
            ReportBug = "Сообщить об ошибке",
            BugTemplate = "bug_report_ru.yml",
            PickTitle = "Укажите папку DREDGE (ту, где лежит DREDGE.exe)",
            NoAccess = "Нет прав на запись в папку игры. Запустите установщик от имени администратора.",
        };
    }
}
