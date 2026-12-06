# DREDGE Split-Screen Co-op

Мод локального кооператива на разделённом экране для DREDGE (Unity 2021.3, Mono) на [Winch](https://github.com/DREDGE-Mods/Winch) 0.6.2 и HarmonyX.

Два игрока, два геймпада, экран пополам. У каждого своя камера, лодка, управление, умения, трюм, рыбалка, разговоры с NPC, окна причала, карта и подсказки. Общие: деньги, склад, сюжетные умения и время суток (идёт, если хоть один игрок плывёт или рыбачит; не складывается).

## Структура

| Папка | Что внутри |
|---|---|
| `src/DredgeSplitScreen/` | исходники мода (`Coop*.cs` — по подсистемам, `Loader.cs` — точка входа) |
| `tests/scenarios/` | сценарии автотестов для встроенного тестового режима (два виртуальных геймпада) |
| `tools/` | сборка, запуск автотеста, разбор сборок игры (`il/`), генератор макета интерфейса (`mockup/`) |
| `docs/` | журнал работы (`HANDOFF.md`), решения по дизайну (`decisions.md`) |
| `local/` | рабочие данные, **не в git**: выгрузка спрайтов игры, снимки, вывод макета |

## Сборка

Нужны .NET SDK и установленные DREDGE + Winch 0.6.2.

```powershell
dotnet build src/DredgeSplitScreen -c Release -o "C:/Program Files (x86)/Steam/steamapps/common/DREDGE/Mods/local.DredgeSplitScreen"
```

или `tools/build.sh` (путь к игре — переменная `DREDGE_DIR`).

## Тесты

Тестовый режим включается файлом `autotest.txt` в папке мода: мод подключает два виртуальных геймпада, выполняет сценарий, пишет журнал в `Logs/Winch-*.log`, снимки в `Logs/shots`, и **не пишет сохранения** (запись сейва и файла Winch заблокирована). Файл сценария мод удаляет при запуске.

```bash
tools/run-test.sh tests/scenarios/docks-both.txt 300
```

Регрессионный прогон всех сценариев с проверками: `tools/run-all-tests.sh` (см. `tests/README.md`).

## Документы

- [CONTRIBUTING.md](CONTRIBUTING.md) — правила коммитов, веток и версий
- [CHANGELOG.md](CHANGELOG.md) — история версий
- [docs/decisions.md](docs/decisions.md) — решения по геймплею и интерфейсу кооператива
- [docs/HANDOFF.md](docs/HANDOFF.md) — подробный журнал разработки и устройства мода
