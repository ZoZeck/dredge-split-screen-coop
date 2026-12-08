# UI state export for the mockup

[Русская версия](README_RU.md)

Each file is one screen state in co-op as the players see it (both halves).
`tools/export-ui.sh` runs them all in one game launch (like `run-all-tests.sh`);
each ends with `ui off` + `shot bg-…` (the world without UI, the board background),
`ui on` + `uiexport …` (the UI tree with sprites) + `shot …` (for comparison).
The mockup boards are built by `tools/mockup/gen_coop.py` from `local/uiexport-coop`.
