# Автотесты

Три уровня, от быстрых к медленным:

| Что | Как запустить | Время |
|---|---|---|
| **Правила коопа кодом** (`tests/unit`, без игры): угрозы, камни, погода, причал, сон, подсказка, очередь уведомлений — функции `src/DredgeSplitScreen/CoopRules.cs`, которые зовёт мод | `tools/run-unit-tests.sh` | ~3 с |
| **Регрессия в игре** (`tests/regression/*.txt`): все сценарии за один запуск игры, между ними `reset` (кооп выключается, сейв перечитывается с диска); сценарии делятся между копиями игры DREDGE и DREDGE-2 | `tools/run-all-tests.sh` (`tools/run-all-tests.sh 04 18` — только эти; `DREDGE_DIR2=none` — одна копия) | ~35 с на сценарий; 24 сценария ≈ 15 мин на одной копии, вдвое быстрее на двух |
| Один сценарий | `DREDGE_DIR=…/DREDGE tools/run-test.sh <файл> <сек>` | ~1 мин |

`tools/run-all-tests.sh` сначала гоняет тесты кодом, потом игровые; код выхода 1 при провале.
Старый способ (по запуску игры на сценарий): `tools/run-all-tests-separate.sh`.

Мод в тестовом режиме подключает два виртуальных геймпада и выполняет сценарий построчно. Сейвы в тесте не пишутся.

**Копии игры.** Основная — `…/steamapps/common/DREDGE`, вторая — `…/DREDGE-2` (копия папки игры, рядом с exe `steam_appid.txt`; обе запускаются напрямую через exe, Steam должен быть запущен). У каждой копии свой мод, `autotest.txt` и `Logs`, свой замок `local/lock-<папка>` — кто держит, тот и играет. `tools/build.sh` собирает мод в основную и копирует во все остальные (занятая запущенной игрой копия — потом `tools/sync-mod.sh`). Выгрузка интерфейса для макета — `tools/export-ui.sh` (по умолчанию на DREDGE-2), сценарии `tests/export`.

- `regression/` — сценарии с проверками `expect`.
- `scenarios/` — исследовательские и выгрузочные сценарии (снимки, выгрузка интерфейса).

## Команды сценария (главные)

| Команда | Что делает |
|---|---|
| `continue`, `waitfor game 120`, `coop` | загрузить сейв и включить кооп |
| `press p1 A [сек]`, `hold`/`release`, `stick p1 left x y` | ввод с геймпада игрока |
| `drive p2 <x> 0 <z> <сек>`, `drive p1 poi 60` | автопилот лодки |
| `click <часть пути кнопки>` | нажать кнопку интерфейса (в коопе путь содержит `CoopHalf_P1` / `GameCanvas_P2`) |
| `minigame <тип>`, `teleport <точка>` | подмена мини-игры, перенос лодки к точке лова |
| `call <Тип> <Метод> [часть пути]` | вызвать метод игры (например, показать лоток улова) |
| `terminal p2 <команда>` | команда консоли игры от имени игрока (`world.event GreatWhite`, `damage`) |
| `shot <имя>`, `uiexport <имя>`, `state`, `hull`, `near` | снимок, выгрузка интерфейса, состояние, повреждения корпуса, расстояния до событий мира. Снимок пишется в конце кадра: команды после `shot` до ближайшего `wait`/`expect` попадут в кадр — ставьте `wait` |
| `ability p1\|p2 <имя>` | применить умение от имени игрока (manifest — телепорт к острову, lights и т.п.) |
| `savewrites on\|off` | разрешить игре писать сохранения — только в тестовую папку `-dssaves`; `reset` возвращает её к исходной |
| `clicktext <надпись>`, `objinfo <часть пути>` | нажать кнопку по надписи; компоненты объектов и подписчики их событий |
| `waitfor title`, `expect coopsaves / coopon / coopoff / bannerdock / bannersaved / bannernone / parked / soloboat2 / p2savedock` | кооп-сохранения: см. `docs/saves.md` |
| `hitprobe <p1|p2>` | настоящий удар монстра (датчик игрока и урон) по лодке игрока |
| `threats` | выгрузить данные событий мира и монстров |
| `edge <p1\|p2> <soft\|hard\|home>`, `together <p1\|p2>`, `tomodifier <p> Fog`, `toghostrock <p>` | поставить лодку за край мира / рядом с напарником / в зону тумана / у камней-призраков |
| `sanity <p> <0..1>`, `spawnmarrow <p>`, `eventsof`, `env`, `ghostrocks`, `lights` | паника игрока, ночная рыба рядом, текущие события, окружение по камерам, камни, свет |
| `givefish <p> N`, `sellall <p>`, `repairall <p>`, `notes`, `nearmate <p> M`, `perf <метка> <сек>` | рыба в трюм, «продать всё» у открытого торговца, «починить всё», отметка счётчика уведомлений, лодку к напарнику, замер FPS |
| `section <имя>`, `reset` | метка сценария в общем прогоне; сброс между сценариями без перезапуска игры |
| `waitfor <условие> [сек]` | ждать условия |
| `expect <условие> [сек]` | проверка: пишет `TEST EXPECT <условие>: PASS/FAIL` |

## Условия `expect`

`gamepad` (значки только геймпадные у обоих), `clockcenter`, `running` (игра не на паузе), `p1focus`/`p2focus` (рамка выбора на кнопке своего интерфейса), `p1map`/`p2map`/`p1nomap`/`p2nomap` (карта открыта в своей половине), `p1tooltip`/`p2tooltip` (подсказка видна в своей половине), `p1window-<ТИП>`/`p2window-<ТИП>` (окно игры открыто у игрока, тип из `UIWindowType`), `p1fishwindow` (окно лова в своей половине левее трюма), `p1tray` (лоток улова виден левее трюма), `hitonlytarget` (после `hitprobe` повреждение выросло только у ударенной лодки), `p1mapscrim`/`p2mapscrim` (затемнение карты на всю половину), `p1event-<имя|none>`/`p2event-…`, `p1warning`/`p2warning` (край мира), `near`, `marrowtarget-p1|p2`, `oceanunderboats`, `fogclearunderboats`, `fogdiffers`, `p1panicvisual`/`p2panicvisual`, `ghostrocks`, `ghostrocksappearfar`, `p1fish-N`/`p2hull-N`, `p1notified`/`p2quiet`, `paused`, `pausedbyp1`/`pausedbyp2`, `dockedapart`, `p1research`/`p2research`, `seamclosed` (пиксели стыка), `oneleviathan`, `sleeping`/`p1waitssleep`, `p2startdocked`, `p2spawnclear`, `p2notesclear`, а также `p1docked`, `p2docked`, `p1undocked`, `p1harvest`, …

Новое условие — метод в `src/DredgeSplitScreen/CoopTestExpect.cs` и строка в `CoopTest.StartWaitFor`.


## Сохранения теста

`run-test.sh` запускает игру с `-dssaves local/testdata/<копия>` и перед запуском заполняет эту папку заготовкой `tests/fixtures/saves` (тестовый слот 1 и настройки). Сохранения игрока в LocalLow автотесты не трогают — обе копии игры иначе делят одну папку.
