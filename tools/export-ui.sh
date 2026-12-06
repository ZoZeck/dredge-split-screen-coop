#!/bin/bash
# Выгрузка всех состояний интерфейса коопа для макета (tests/export/*.txt) за
# один запуск игры. Результат: local/uiexport-coop (JSON + спрайты),
# local/screens-coop (снимки: фон без интерфейса bg-*.png и сверочный).
cd "$(dirname "$0")/.."
GAME="${DREDGE_DIR:-C:/Program Files (x86)/Steam/steamapps/common/DREDGE-2}"   # макеты — на второй копии, тесты — на основной
ONLY="${1:-}"
SUITE="local/export-suite.txt"; mkdir -p local   # копия игры: DREDGE_DIR (по умолчанию DREDGE-2)
: > "$SUITE"; first=1
for sc in tests/export/*${ONLY}*.txt; do
  [ $first -eq 0 ] && echo "reset" >> "$SUITE"; first=0
  echo "section $(basename "$sc" .txt)" >> "$SUITE"
  grep -v '^#' "$sc" | tr -d '\r' >> "$SUITE"
done
rm -rf "$GAME/Logs/uiexport" "$GAME"/Logs/shots/*.png
DREDGE_DIR="$GAME" tools/run-test.sh "$SUITE" "${TEST_TIMEOUT:-3600}" | grep -E "SECTION|uiexport|FAIL|finished" | sed 's/^ *//'
mkdir -p local/uiexport-coop local/screens-coop
cp -r "$GAME"/Logs/uiexport/* local/uiexport-coop/ 2>/dev/null
cp "$GAME"/Logs/shots/*.png local/screens-coop/ 2>/dev/null
w=$(cygpath -w "$GAME/DREDGE.exe")
powershell.exe -NoProfile -Command "Get-Process -Name DREDGE -ErrorAction SilentlyContinue | Where-Object { \$_.Path -eq '$w' } | Stop-Process -Force" >/dev/null 2>&1
ls local/uiexport-coop/*.json 2>/dev/null | wc -l
