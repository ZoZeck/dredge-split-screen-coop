#!/bin/bash
# live-start.sh <сценарий-начала> — запустить копию игры в живом режиме теста и оставить её работать.
# Сценарий должен заканчиваться командой «live»: дальше команды подаёт tools/live.sh.
# Копия — DREDGE_DIR (по умолчанию DREDGE-2), сохранения — свои (local/testdata/<копия>, заготовка
# DS_FIXTURE, по умолчанию tests/fixtures/saves); сохранения игрока не трогаются.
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
TD="$ROOT/local/testdata/$NAME"; FIX="${DS_FIXTURE:-$ROOT/tests/fixtures/saves}"
# KEEP=1 — продолжить с сохранений прошлого живого запуска (папка не сбрасывается)
if [ "$KEEP" != "1" ]; then rm -rf "$TD"; mkdir -p "$TD"; cp -r "$FIX/." "$TD/"; fi
WTD=$(cygpath -w "$TD" 2>/dev/null || echo "$TD")
touch "$ROOT/local/live-$NAME.mark"
powershell.exe -NoProfile -Command "Start-Process -FilePath '$WINEXE' -WorkingDirectory '$(cygpath -w "$GAME")' -ArgumentList '-dssaves','\"$WTD\"'" >/dev/null 2>&1
echo "started $NAME (saves: $TD)"
