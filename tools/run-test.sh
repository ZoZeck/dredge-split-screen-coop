#!/bin/bash
# run-test.sh <scenario-file> <timeout-seconds>
SC="$1"; TO="${2:-240}"
GAME="C:/Program Files (x86)/Steam/steamapps/common/DREDGE"
cp "$SC" "$GAME/Mods/local.DredgeSplitScreen/autotest.txt"
rm -f "$GAME/Logs/ui-dump.txt"
powershell.exe -NoProfile -Command "Get-Process -Name DREDGE -ErrorAction SilentlyContinue | Stop-Process -Force" >/dev/null 2>&1
sleep 4
powershell.exe -NoProfile -Command "Start-Process 'steam://rungameid/1562430'" >/dev/null 2>&1
sleep 15
END=$((SECONDS+TO))
while [ $SECONDS -lt $END ]; do
  L=$(ls -t "$GAME"/Logs/Winch-*.log | head -1)
  if grep -q "TEST: script finished" "$L" 2>/dev/null; then break; fi
  sleep 3
done
L=$(ls -t "$GAME"/Logs/Winch-*.log | head -1)
echo "LOG: $L"
grep -E "SplitScreen. TEST|coop setup failed|ERROR|patched methods|Harmony failed" "$L" | grep -v "Shipwright" | grep -v "TEST > wait\|TEST > stick\|TEST > press\|TEST > hold\|TEST > release" | sed 's/^\[[0-9-]* \([0-9:]*\)\] \[DredgeSplitScreen\] \[[A-Z]*\] : \[SplitScreen\]//' | cut -c1-400
echo "SHOTS:"; ls "$GAME/Logs/shots" 2>/dev/null
