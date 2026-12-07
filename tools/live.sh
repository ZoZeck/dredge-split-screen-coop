#!/bin/bash
# live.sh [секунд] "команда1" "команда2" … — подать команды в живую игру и через N секунд (по умолчанию 3)
# показать новые строки теста из журнала. Без команд — только показать новое.
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
GAME="${DREDGE_DIR:-C:/Program Files (x86)/Steam/steamapps/common/DREDGE-2}"
NAME=$(basename "$GAME")
WAIT=3
if [[ "$1" =~ ^[0-9.]+$ ]]; then WAIT="$1"; shift; fi
if [ $# -gt 0 ]; then
  printf '%s\n' "$@" > "$GAME/Mods/ZoZeck.DredgeSplitScreenCoop/live.tmp"
  mv "$GAME/Mods/ZoZeck.DredgeSplitScreenCoop/live.tmp" "$GAME/Mods/ZoZeck.DredgeSplitScreenCoop/live.txt"
fi
sleep "$WAIT"
L=$(find "$GAME/Logs" -maxdepth 1 -name 'Winch-*.log' -newer "$ROOT/local/live-$NAME.mark" 2>/dev/null | xargs -r ls -t | head -1)
[ -z "$L" ] && { echo "нет журнала живой игры"; exit 1; }
POS="$ROOT/local/live-$NAME.pos"
[ -f "$POS" ] && [ "$(head -1 "$POS")" = "$L" ] && FROM=$(tail -1 "$POS") || FROM=0
TOTAL=$(wc -l < "$L")
tail -n +$((FROM + 1)) "$L" | grep -E "SplitScreen. TEST|^  (P1|P2|quest)|ERROR|Exception|raised outside" | grep -v "TEST > wait\|TEST > press\|TEST > hold\|TEST > release\|TEST > stick\|Shipwright" \
  | sed 's/^\[[0-9-]* \([0-9:]*\)\] \[DredgeSplitScreen\] \[[A-Z]*\] : \[SplitScreen\] TEST/\1/' | cut -c1-600
printf '%s\n%s\n' "$L" "$TOTAL" > "$POS"
