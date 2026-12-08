#!/bin/bash
# live.sh [seconds] "command1" "command2" … — send commands to the live game and after N seconds (3 by default)
# show the new test lines from the log. Without commands — only show what is new.
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
. "$(dirname "${BASH_SOURCE[0]}")/env.sh"
GAME="${DREDGE_DIR2:-$DREDGE_DIR}"
NAME=$(basename "$GAME")
WAIT=3
if [[ "$1" =~ ^[0-9.]+$ ]]; then WAIT="$1"; shift; fi
if [ $# -gt 0 ]; then
  printf '%s\n' "$@" > "$GAME/Mods/ZoZeck.DredgeSplitScreenCoop/live.tmp"
  mv "$GAME/Mods/ZoZeck.DredgeSplitScreenCoop/live.tmp" "$GAME/Mods/ZoZeck.DredgeSplitScreenCoop/live.txt"
fi
sleep "$WAIT"
L=$(find "$GAME/Logs" -maxdepth 1 -name 'Winch-*.log' -newer "$ROOT/local/live-$NAME.mark" 2>/dev/null | xargs -r ls -t | head -1)
[ -z "$L" ] && { echo "no log of the live game"; exit 1; }
POS="$ROOT/local/live-$NAME.pos"
[ -f "$POS" ] && [ "$(head -1 "$POS")" = "$L" ] && FROM=$(tail -1 "$POS") || FROM=0
TOTAL=$(wc -l < "$L")
tail -n +$((FROM + 1)) "$L" | grep -E "SplitScreen. TEST|^  (P1|P2|quest)|ERROR|Exception|raised outside" | grep -v "TEST > wait\|TEST > press\|TEST > hold\|TEST > release\|TEST > stick\|Shipwright" \
  | sed 's/^\[[0-9-]* \([0-9:]*\)\] \[DredgeSplitScreen\] \[[A-Z]*\] : \[SplitScreen\] TEST/\1/' | cut -c1-600
printf '%s\n%s\n' "$L" "$TOTAL" > "$POS"
