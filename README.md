# DREDGE Split-Screen Co-op (beta)

**English** · [Русский](#русский)

Local split-screen co-op for [DREDGE](https://store.steampowered.com/app/1562430/DREDGE/): two players, two gamepads, one screen split in half. Each player has their own boat, camera, hold, upgrades, abilities, fishing and conversations with the townsfolk. Money, storage and story progress are shared.

> The mod is in **beta**. Most of the game works with two players, but not every region and story event has been played through in co-op yet. Please report what you find — see [Reporting a bug](#reporting-a-bug).

## Requirements

- Windows
- DREDGE on Steam or GOG, game version 1.5.3 (Winch does not work with the Microsoft Store version)
- [Winch](https://github.com/DREDGE-Mods/Winch) mod loader 0.6.2 or newer
- **Two gamepads.** Co-op is played on gamepads only; keyboard and mouse are not used while co-op is on.

## Installation

**With the [DREDGE Mod Manager](https://dredgemods.com/manager/)** — install Winch, then this mod, from the list of available mods.

**Manually:**

1. Install Winch as described on the Winch page.
2. Create the folder `DREDGE/Mods/ZoZeck.DredgeSplitScreenCoop/` and unpack the mod archive into it (`DredgeSplitScreen.dll` and `mod_meta.json` must lie directly in that folder).
3. Start the game. A **Co-op (2 players)** button appears in the main menu.

To uninstall, delete the mod's folder from `DREDGE/Mods/`. Your single-player saves are never changed by the mod; co-op saves stay in their own folder (`saves-coop`, next to the game's `saves`).

## How to play

- **Main menu → Co-op (2 players).** Co-op has its own 4 save slots; single-player saves are not touched.
  - **New game** — both players start with a starting boat.
  - **From single-player** — continue one of your single-player games together, on a copy. Player 2's boat is either a copy of boat 1 (equipment and hull, empty hold) or a new starting boat.
  - **Load** asks **Who's playing today?** — *Together*, *Alone: boat 1* or *Alone: boat 2*. Either player can keep playing alone with their own boat.
- **Gamepads.** The first gamepad connected is player 1 (left half), the second is player 2 (right half). Both use the game's usual gamepad controls.
- **Your own:** boat, hold, trawl, upgrades, colours and flag, abilities, camera, map, dock screens, tooltips, notifications, panic.
- **Shared:** money, storage at the dock, story abilities (relics), time of day, story progress.
- **Time** runs while at least one player is sailing or fishing — at the normal speed, it does not add up.
- **Pause:** either player can pause; only the one who paused controls the pause menu.
- **Map** opens only in your half and does not pause the game.
- **Sleep:** both boats docked (docks may differ) and both players choose to rest. Either player can cancel.
- **Saving:** the game is saved only when both boats are docked. A message under the clock tells you when it is waiting for the other boat.
- Monsters and dangers react to the boat they meet; damage goes to the boat that was hit.

## Known limitations

- Two gamepads are required; there is no keyboard + gamepad mode.
- Players are assigned by gamepad connection order; reconnecting a gamepad in the middle of a game is not handled specially.
- Windows only (Steam Deck and Linux are not supported).
- The DLCs (The Pale Reach, The Iron Rig) were not tested separately.
- Late-game regions and story events have been played in co-op less than the start of the game.

## Reporting a bug

Please attach two files from the game folder:

- `DREDGE/Logs/latest.log` — the game and mod log;
- the newest file from `DREDGE/Logs/coop-trace/` — the mod's detailed record (inputs, boat positions and speeds, a sample every 0.25 s).

Say what you were doing, which player it happened to (left or right half) and what you expected. A screenshot helps a lot.

## License

[MIT](LICENSE). DREDGE is a trademark of Black Salt Games; this mod is not affiliated with Black Salt Games or Team17.

---

## Русский

# Кооператив на разделённом экране для DREDGE (бета)

Локальный кооператив для [DREDGE](https://store.steampowered.com/app/1562430/DREDGE/): два игрока, два геймпада, экран пополам. У каждого своя лодка, камера, трюм, улучшения, умения, рыбалка и разговоры с жителями. Деньги, склад и сюжет — общие.

> Мод в **бете**. Большая часть игры вдвоём работает, но не все районы и сюжетные события пройдены в кооперативе. Сообщайте о найденном — см. [Как сообщить об ошибке](#как-сообщить-об-ошибке).

### Что нужно

- Windows
- DREDGE в Steam или GOG, версия игры 1.5.3 (с версией из Microsoft Store Winch не работает)
- загрузчик модов [Winch](https://github.com/DREDGE-Mods/Winch) 0.6.2 или новее
- **Два геймпада.** Кооператив — только на геймпадах; клавиатура и мышь в кооперативе не используются.

### Установка

**Через [DREDGE Mod Manager](https://dredgemods.com/manager/)** — установите из списка доступных модов сначала Winch, потом этот мод.

**Вручную:**

1. Установите Winch, как описано на странице Winch.
2. Создайте папку `DREDGE/Mods/ZoZeck.DredgeSplitScreenCoop/` и распакуйте в неё архив мода (`DredgeSplitScreen.dll` и `mod_meta.json` должны лежать прямо в этой папке).
3. Запустите игру. В главном меню появится кнопка **«Кооп (2 игрока)»**.

Удалить мод — удалить его папку из `DREDGE/Mods/`. Одиночные сохранения мод не меняет никогда; кооп-сохранения лежат в своей папке (`saves-coop`, рядом с `saves` игры).

### Как играть

- **Главное меню → «Кооп (2 игрока)».** У кооператива свои 4 слота сохранений; одиночные не затрагиваются.
  - **«Новая игра»** — у обоих стартовые лодки.
  - **«Из одиночной»** — продолжить свою одиночную игру вдвоём, на копии. Лодка второго игрока — копия лодки 1 (снаряжение и корпус, пустой трюм) или новая, как в начале игры.
  - **«Загрузить»** спрашивает **«Кто сегодня играет?»** — «Вдвоём», «Один: лодка 1» или «Один: лодка 2». Каждый может играть и один своей лодкой.
- **Геймпады.** Первый подключённый геймпад — игрок 1 (левая половина), второй — игрок 2 (правая). Управление — обычное геймпадное управление игры.
- **У каждого своё:** лодка, трюм, трал, улучшения, цвета и флаг, умения, камера, карта, экраны причала, подсказки, уведомления, паника.
- **Общее:** деньги, склад у причала, сюжетные умения (реликвии), время суток, сюжет.
- **Время** идёт, пока хотя бы один игрок плывёт или рыбачит — с обычной скоростью, не складывается.
- **Пауза:** ставит любой; меню паузы листает тот, кто её поставил.
- **Карта** открывается только в своей половине и игру не останавливает.
- **Сон:** обе лодки у причала (причалы могут быть разные) и оба выбрали отдых. Отменить может любой.
- **Сохранение** — только когда обе лодки у причала. Сообщение под часами подскажет, что игра ждёт вторую лодку.
- Монстры и опасности реагируют на ту лодку, которую встретили; урон получает та лодка, по которой ударили.

### Известные ограничения

- Нужны два геймпада; режима «клавиатура + геймпад» нет.
- Игроки назначаются по порядку подключения геймпадов; переподключение геймпада посреди игры отдельно не обрабатывается.
- Только Windows (Steam Deck и Linux не поддерживаются).
- Дополнения (The Pale Reach, The Iron Rig) отдельно не проверялись.
- Районы и сюжетные события поздней игры пройдены вдвоём меньше, чем начало игры.

### Как сообщить об ошибке

Приложите два файла из папки игры:

- `DREDGE/Logs/latest.log` — журнал игры и мода;
- самый новый файл из `DREDGE/Logs/coop-trace/` — подробная запись мода (ввод, место и скорость лодок, замер каждые 0,25 с).

Напишите, что делали, у какого игрока это случилось (левая или правая половина) и что ожидали. Очень помогает снимок экрана.

### Лицензия

[MIT](LICENSE). DREDGE — товарный знак Black Salt Games; мод не связан с Black Salt Games и Team17.
