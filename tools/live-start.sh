#!/bin/bash
# live-start.sh <start-scenario> — start a game copy in live test mode and leave it running.
# The scenario must end with the "live" command; further commands come from tools/live.sh.
# The copy is DREDGE_DIR2, or DREDGE_DIR if there is no second copy; saves are its own (local/testdata/<copy>, fixture
# DS_FIXTURE, tests/fixtures/test-save by default); the player's saves are not touched.
SC="$1"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
. "$(dirname "${BASH_SOURCE[0]}")/env.sh"
GAME="${DREDGE_DIR2:-$DREDGE_DIR}"
NAME=$(basename "$GAME")
WINEXE=$(cygpath -w "$GAME/DREDGE.exe" 2>/dev/null || echo "$GAME/DREDGE.exe")
powershell.exe -NoProfile -Command "Get-Process -Name DREDGE -ErrorAction SilentlyContinue | Where-Object { \$_.Path -eq '$WINEXE' } | Stop-Process -Force" >/dev/null 2>&1
sleep 3
cp "$SC" "$GAME/Mods/ZoZeck.DredgeSplitScreenCoop/autotest.txt"
rm -f "$GAME/Mods/ZoZeck.DredgeSplitScreenCoop/live.txt"
TD="$ROOT/local/testdata/$NAME"; FIX="${DS_FIXTURE:-$ROOT/tests/fixtures/test-save}"
# KEEP=1 — continue from the previous live run's saves (the folder is not reset)
if [ "$KEEP" != "1" ]; then fill_testdata "$TD" "$FIX"; fi
WTD=$(cygpath -w "$TD" 2>/dev/null || echo "$TD")
touch "$ROOT/local/live-$NAME.mark"
powershell.exe -NoProfile -Command "Start-Process -FilePath '$WINEXE' -WorkingDirectory '$(cygpath -w "$GAME")' -ArgumentList '-dssaves','\"$WTD\"'" >/dev/null 2>&1
echo "started $NAME (saves: $TD)"
