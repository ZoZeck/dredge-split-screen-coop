using System.Globalization;

namespace DredgeCoopSetup
{
    /// <summary>Window texts: Russian if Windows is in Russian, otherwise English.</summary>
    internal sealed class Text
    {
        public static readonly Text T = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? Ru() : En();

        public string WinchOld, WinchOk, WinchNew, WinchUpdate, WinchKeep, WinchRollback, BadHash,
            Title, GameFolder, Browse, Found, NotFound, NotGame, Store, WinchState, WinchNone, WinchHave,
            InstallWinch, Install, Update, Uninstall, Running, DownloadingWinch, InstallingWinch, DownloadingMod,
            InstallingMod, Done, DoneHint, ReportBug, BugTemplate, Removed, Failed, NoAsset, NoRelease, NoInternet, OpenFolder, Close, Beta, PickTitle, NoAccess;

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
            WinchNone = "not installed — version {0} will be downloaded",
            WinchHave = "installed",
            WinchOld = "version {0} is older than {1} — it will be replaced with {1}",
            WinchOk = "version {0} — the one the mod was tested with",
            WinchNew = "version {0} is newer than {1} the mod was tested with — co-op may not work right",
            WinchUpdate = "Install Winch {0}",
            WinchKeep = "Reinstall Winch {0} (not required)",
            WinchRollback = "Go back to Winch {0} (recommended)",
            BadHash = "The downloaded Winch file is not the expected one, nothing was changed. Try again later or install manually (README).",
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
            NoRelease = "github.com/{0} has no release to download yet. Try again later or install manually (README).",
            NoInternet = "Can't reach GitHub. Check your internet connection and try again.",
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
            WinchNone = "не установлен — будет скачана версия {0}",
            WinchHave = "установлен",
            WinchOld = "версия {0} старее {1} — будет заменена на {1}",
            WinchOk = "версия {0} — на ней мод проверен",
            WinchNew = "версия {0} новее проверенной {1} — кооп может работать с ошибками",
            WinchUpdate = "Установить Winch {0}",
            WinchKeep = "Переустановить Winch {0} (не обязательно)",
            WinchRollback = "Вернуть Winch {0} (рекомендуется)",
            BadHash = "Скачанный файл Winch не совпал с ожидаемым, ничего не изменено. Попробуйте позже или установите вручную (README).",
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
            NoRelease = "На github.com/{0} пока нет выпуска для скачивания. Попробуйте позже или установите вручную (README).",
            NoInternet = "Не получается связаться с GitHub. Проверьте подключение к интернету и попробуйте снова.",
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
