# Contributing

[Русская версия](CONTRIBUTING_RU.md)

How the mod is built and works inside: [docs/en/development.md](docs/en/development.md).

## Game path

Scripts take the game folder only from environment variables — there are no personal paths in the repository (`tools/env.sh`):

| Variable | Meaning |
|---|---|
| `DREDGE_DIR` | DREDGE game folder (required) |
| `DREDGE_DIR2` | a second copy of the game for parallel tests and live mode (optional) |

Put your own values into `local/env.sh` (the `local/` folder is not tracked by git):

```bash
export DREDGE_DIR="${DREDGE_DIR:-D:/Steam/steamapps/common/DREDGE}"
export DREDGE_DIR2="${DREDGE_DIR2:-D:/Steam/steamapps/common/DREDGE-2}"
```

PowerShell scripts in `tools/il/` read `$env:DREDGE_DIR`.

## Commits

Format: [Conventional Commits](https://www.conventionalcommits.org/), **messages in English**:

```
<type>(<scope>): <what changed, imperative mood>

<why and how — when needed>
```

Types:

| Type | When |
|---|---|
| `feat` | a new feature for players |
| `fix` | a bug fix |
| `refactor` | code changes without behaviour changes |
| `perf` | performance |
| `test` | autotest scenarios and checks |
| `docs` | documentation |
| `build` | build, project, dependencies |
| `chore` | everything else (tools, scripts) |

Scopes (`<scope>`) follow subsystems: `ui`, `layout`, `input`, `camera`, `boat`, `time`, `dialogue`, `dock`, `map`, `tooltip`, `fishing`, `save`, `test`, `tools`.

Examples:

```
feat(map): show player 2 boat on the map
fix(layout): keep the catch tray inside the screen
test(dock): two players at the same dock
```

Rules:

- one commit — one logical change;
- no co-author lines or tool signatures (`Co-Authored-By`, "Generated with …");
- the mod builds without errors before a commit; if a change affects in-game behaviour, run the related scenarios from `tests/regression.yaml`;
- do not commit game files (assembly dumps, sprites, screenshots) — they live in `local/` and `.gitignore`;
- do not commit saves, personal paths or personal data;
- every text the mod shows to players lives in `src/DredgeSplitScreen/CoopTexts.cs`, in all 12 game languages (a unit test checks that none is missing); check new texts with the `languages` scenario (`tools/run-scenario.sh languages`);
- comments in code (`.cs`, `.csproj`) are in English only; Russian is allowed only in string literals the mod shows to players;
- documents are kept in two languages and changed together: `X.md` (English) and `X_RU.md` (Russian) side by side — in the root and in any folder (`tests/README.md`), in `docs/` — the same file in `docs/en/` and `docs/ru/`. Working notes that are not meant for everyone go to `local/`.

## Branches

- `main` — working state, builds and passes tests;
- `feat/<short>`, `fix/<short>` — work on a task, merged into `main`.

## Versions

[SemVer](https://semver.org/): `MAJOR.MINOR.PATCH`. The version lives in `src/DredgeSplitScreen/mod_meta.json` (`Version`), with the same number in `.csproj`.

- before 1.0.0 — development: `MINOR` grows with each notable feature, `PATCH` with fixes;
- `1.0.0` — co-op can be played from the start of the game without known breaking bugs.

To release a version:

1. update `Version` in `mod_meta.json` and `.csproj`;
2. move the "Unreleased" items into a new section of both `CHANGELOG.md` (English) and `CHANGELOG_RU.md` (Russian) — every change is written to both;
3. commit `build: release X.Y.Z` and tag `X.Y.Z` — no "v", exactly as `Version` (expected by the Winch template and the DREDGE mod list);
4. build the release archive with `tools/release.sh` (`local/release/<ModGUID>.zip`).
