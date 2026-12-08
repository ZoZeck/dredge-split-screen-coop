#!/bin/bash
# run-test.sh <scenario-file> <timeout-seconds>
# The game copy is DREDGE_DIR. Several copies (e.g. .../DREDGE-2) can run
# at the same time: each has its own mod, autotest.txt and Logs, and its own
# lock local/lock-<folder name>.
# Copies are started straight from the exe (with steam_appid.txt next to it; Steam must be running).
# Tests use their own saves: before the launch local/testdata/<copy> is filled
# from the fixture (DS_FIXTURE, tests/fixtures/saves by default) and the game gets
# -dssaves <folder>: autotests never touch the player's saves.
SC="$1"; TO="${2:-240}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
. "$(dirname "${BASH_SOURCE[0]}")/env.sh"
GAME="$DREDGE_DIR"
NAME=$(basename "$GAME")
WINEXE=$(cygpath -w "$GAME/DREDGE.exe" 2>/dev/null || echo "$GAME/DREDGE.exe")
LOCK="$ROOT/local/lock-$NAME"
mkdir -p "$ROOT/local"
# per-copy lock: whoever holds it plays, the other waits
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
MARK="$ROOT/local/launch-$NAME.mark"; touch "$MARK"   # only logs created after this launch count
# Started from the exe (steam_appid.txt next to it): steam://rungameid will not start a second
# copy while Steam thinks the game is already running (another copy).
powershell.exe -NoProfile -Command "Start-Process -FilePath '$WINEXE' -WorkingDirectory '$(cygpath -w "$GAME")' -ArgumentList '-dssaves','\"$WTD\"'" >/dev/null 2>&1
sleep 15
END=$((SECONDS+TO))
newest_log() { find "$GAME/Logs" -maxdepth 1 -name 'Winch-*.log' -newer "$MARK" 2>/dev/null | xargs -r ls -t 2>/dev/null | head -1; }
BOOT=$((SECONDS+120))
while [ $SECONDS -lt $END ]; do
  L=$(newest_log)
  [ -z "$L" ] && [ $SECONDS -gt $BOOT ] && break   # the game did not start within 2 min
  if [ -n "$L" ] && grep -q "TEST: script finished" "$L" 2>/dev/null; then break; fi
  sleep 3
done
L=$(newest_log)
[ -z "$L" ] && { echo "LOG: (игра не запустилась — нового лога нет)"; exit 1; }
echo "LOG: $L"
grep -E "SplitScreen. TEST|coop setup failed|ERROR|patched methods|Harmony failed" "$L" | grep -v "Shipwright" | grep -v "TEST > wait\|TEST > stick\|TEST > press\|TEST > hold\|TEST > release" | sed 's/^\[[0-9-]* \([0-9:]*\)\] \[DredgeSplitScreen\] \[[A-Z]*\] : \[SplitScreen\]//' | cut -c1-400
echo "SHOTS:"; ls "$GAME/Logs/shots" 2>/dev/null
