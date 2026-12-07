#!/bin/bash
# run-test.sh <scenario-file> <timeout-seconds>
# Копия игры — DREDGE_DIR (по умолчанию основная из Steam). Можно держать
# несколько копий (например .../DREDGE-2) и гонять их одновременно: у каждой
# свой мод, autotest.txt и Logs, свой замок local/lock-<имя папки>.
# Все копии запускаются напрямую через exe (рядом steam_appid.txt; Steam должен быть запущен).
# Сохранения теста — свои: перед запуском папка local/testdata/<копия> заполняется
# заготовкой (DS_FIXTURE, по умолчанию tests/fixtures/saves), и игра получает
# -dssaves <папка>: сохранения игрока автотесты не трогают.
SC="$1"; TO="${2:-240}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
GAME="${DREDGE_DIR:-C:/Program Files (x86)/Steam/steamapps/common/DREDGE}"
NAME=$(basename "$GAME")
WINEXE=$(cygpath -w "$GAME/DREDGE.exe" 2>/dev/null || echo "$GAME/DREDGE.exe")
LOCK="$ROOT/local/lock-$NAME"
mkdir -p "$ROOT/local"
# замок копии игры: кто держит — тот и играет; второй ждёт
until mkdir "$LOCK" 2>/dev/null; do sleep 3; done
trap 'rmdir "$LOCK" 2>/dev/null' EXIT
kill_own() { powershell.exe -NoProfile -Command "Get-Process -Name DREDGE -ErrorAction SilentlyContinue | Where-Object { \$_.Path -eq '$WINEXE' } | Stop-Process -Force" >/dev/null 2>&1; }
cp "$SC" "$GAME/Mods/ZoZeck.DredgeSplitScreenCoop/autotest.txt"
rm -f "$GAME/Logs/ui-dump.txt"
kill_own
sleep 3
TD="$ROOT/local/testdata/$NAME"; FIX="${DS_FIXTURE:-$ROOT/tests/fixtures/saves}"
rm -rf "$TD"; mkdir -p "$TD"; cp -r "$FIX/." "$TD/"
WTD=$(cygpath -w "$TD" 2>/dev/null || echo "$TD")
MARK="$ROOT/local/launch-$NAME.mark"; touch "$MARK"   # лог — только созданный после запуска
# Напрямую через exe (рядом steam_appid.txt): steam://rungameid не запускает вторую
# копию, пока Steam считает игру уже запущенной (другая копия).
powershell.exe -NoProfile -Command "Start-Process -FilePath '$WINEXE' -WorkingDirectory '$(cygpath -w "$GAME")' -ArgumentList '-dssaves','\"$WTD\"'" >/dev/null 2>&1
sleep 15
END=$((SECONDS+TO))
newest_log() { find "$GAME/Logs" -maxdepth 1 -name 'Winch-*.log' -newer "$MARK" 2>/dev/null | xargs -r ls -t 2>/dev/null | head -1; }
BOOT=$((SECONDS+120))
while [ $SECONDS -lt $END ]; do
  L=$(newest_log)
  [ -z "$L" ] && [ $SECONDS -gt $BOOT ] && break   # за 2 мин игра так и не стартовала
  if [ -n "$L" ] && grep -q "TEST: script finished" "$L" 2>/dev/null; then break; fi
  sleep 3
done
L=$(newest_log)
[ -z "$L" ] && { echo "LOG: (игра не запустилась — нового лога нет)"; exit 1; }
echo "LOG: $L"
grep -E "SplitScreen. TEST|coop setup failed|ERROR|patched methods|Harmony failed" "$L" | grep -v "Shipwright" | grep -v "TEST > wait\|TEST > stick\|TEST > press\|TEST > hold\|TEST > release" | sed 's/^\[[0-9-]* \([0-9:]*\)\] \[DredgeSplitScreen\] \[[A-Z]*\] : \[SplitScreen\]//' | cut -c1-400
echo "SHOTS:"; ls "$GAME/Logs/shots" 2>/dev/null
