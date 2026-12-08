# Правила разработки

[English version](CONTRIBUTING.md)

Как мод собирается и устроен внутри: [docs/ru/development.md](docs/ru/development.md).

## Путь к игре

Скрипты берут папку игры только из переменных окружения — личных путей в репозитории нет (`tools/env.sh`):

| Переменная | Что |
|---|---|
| `DREDGE_DIR` | папка игры DREDGE (обязательно) |
| `DREDGE_DIR2` | вторая копия игры для параллельных тестов и живого режима (необязательно) |

Свои значения удобно положить в `local/env.sh` (папка `local/` в git не попадает):

```bash
export DREDGE_DIR="${DREDGE_DIR:-D:/Steam/steamapps/common/DREDGE}"
export DREDGE_DIR2="${DREDGE_DIR2:-D:/Steam/steamapps/common/DREDGE-2}"
```

Скрипты PowerShell в `tools/il/` читают `$env:DREDGE_DIR`.

## Коммиты

Формат — [Conventional Commits](https://www.conventionalcommits.org/ru/), **сообщения на английском**:

```
<type>(<scope>): <what changed, imperative mood>

<why and how — when needed>
```

Типы:

| Тип | Когда |
|---|---|
| `feat` | новая возможность для игрока |
| `fix` | исправление ошибки |
| `refactor` | переделка кода без изменения поведения |
| `perf` | быстродействие |
| `test` | сценарии и проверки автотестов |
| `docs` | документация |
| `build` | сборка, проект, зависимости |
| `chore` | прочее (инструменты, скрипты) |

Области (`<scope>`) — по подсистемам: `ui`, `layout`, `input`, `camera`, `boat`, `time`, `dialogue`, `dock`, `map`, `tooltip`, `fishing`, `save`, `test`, `tools`.

Примеры:

```
feat(map): show player 2 boat on the map
fix(layout): keep the catch tray inside the screen
test(dock): two players at the same dock
```

Правила:

- один коммит — одно логическое изменение;
- без строк соавторства и подписей инструментов (`Co-Authored-By`, «Generated with …»);
- перед коммитом мод собирается без ошибок; если изменение задевает поведение в игре — прогнать связанные сценарии из `tests/regression.yaml`;
- не коммитить файлы игры (выгрузки сборок, спрайты, снимки) — они в `local/` и в `.gitignore`;
- не коммитить сохранения, личные пути и личные данные;
- все тексты, которые мод показывает игрокам, — в `src/DredgeSplitScreen/CoopTexts.cs`, на всех 12 языках игры (юнит-тест проверяет, что ни один не пропущен); новые тексты проверять сценарием `languages` (`tools/run-scenario.sh languages`);
- комментарии в коде (`.cs`, `.csproj`) — только на английском; русский допустим только в строках, которые мод показывает игрокам;
- документы — на двух языках и меняются вместе: `X.md` (английский) и `X_RU.md` (русский) рядом — в корне и в любой папке (`tests/README.md`), в `docs/` — одинаковый файл в `docs/en/` и `docs/ru/`. Рабочие заметки, не предназначенные для всех, — в `local/`.

## Ветки

- `main` — рабочее состояние, собирается и проходит тесты;
- `feat/<кратко>`, `fix/<кратко>` — работа над задачей, вливается в `main`.

## Версии

[SemVer](https://semver.org/lang/ru/): `MAJOR.MINOR.PATCH`. Источник версии — `src/DredgeSplitScreen/mod_meta.json` (поле `Version`), в `.csproj` — то же число.

- до 1.0.0 — разработка: `MINOR` растёт с каждой заметной возможностью, `PATCH` — с исправлениями;
- `1.0.0` — кооп проходится от начала игры без известных ломающих ошибок.

При выпуске версии:

1. обновить `Version` в `mod_meta.json` и `.csproj`;
2. перенести пункты из «Не выпущено» в новый раздел в обоих журналах — `CHANGELOG.md` (английский) и `CHANGELOG_RU.md` (русский); каждое изменение пишется в оба;
3. коммит `build: release X.Y.Z` и тег `X.Y.Z` — без «v», ровно как `Version` (так ждёт шаблон Winch и список модов DREDGE);
4. архив выпуска — `tools/release.sh` (`local/release/<ModGUID>.zip`).
