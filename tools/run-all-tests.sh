#!/bin/bash
# Все тесты: быстрые тесты правил кодом (секунды), затем регрессионные
# сценарии tests/regression/*.txt — параллельно на двух копиях игры
# (DREDGE и DREDGE-2, если вторая есть), каждая копия гоняет свою половину
# сценариев за ОДИН запуск: между сценариями «reset» (кооп выкл., сейв
# перечитывается с диска, игра в меню). Итог по сценариям; код выхода 1 при провале.
# tools/run-all-tests.sh 04 18 — только сценарии, в имени которых есть «04» или «18».
# DREDGE_DIR2=none — только одна копия игры.
# Старый способ (по запуску игры на сценарий): tools/run-all-tests-separate.sh.
cd "$(dirname "$0")/.."
MAIN="${DREDGE_DIR:-C:/Program Files (x86)/Steam/steamapps/common/DREDGE}"
SECOND="${DREDGE_DIR2:-C:/Program Files (x86)/Steam/steamapps/common/DREDGE-2}"
FILTERS=("$@")   # части имён сценариев: tools/run-all-tests.sh 04 06 18
fail=0

echo "=== быстрые тесты правил (код)"
unit=$(tools/run-unit-tests.sh 2>&1) || fail=1
echo "$unit" | grep -E "FAIL|ИТОГ"

games=("$MAIN"); [ -f "$SECOND/DREDGE.exe" ] && games+=("$SECOND")
n=${#games[@]}
mkdir -p local
for i in $(seq 0 $((n-1))); do : > "local/suite-$i.txt"; done
k=0
for sc in tests/regression/*.txt; do
  if [ ${#FILTERS[@]} -gt 0 ]; then ok=0; for f0 in "${FILTERS[@]}"; do [[ "$(basename "$sc")" == *"$f0"* ]] && ok=1; done; [ $ok -eq 1 ] || continue; fi
  f="local/suite-$((k % n)).txt"
  [ -s "$f" ] && echo "reset" >> "$f"
  echo "section $(basename "$sc" .txt)" >> "$f"
  grep -v '^#' "$sc" | tr -d '\r' >> "$f"
  k=$((k+1))
done

start=$SECONDS
pids=()
for i in $(seq 0 $((n-1))); do
  [ -s "local/suite-$i.txt" ] || continue
  DREDGE_DIR="${games[$i]}" tools/run-test.sh "local/suite-$i.txt" "${TEST_TIMEOUT:-3600}" > "local/suite-$i.out" 2>&1 &
  pids+=($!)
done
for p in "${pids[@]}"; do wait $p; done
echo "=== игровые сценарии: $k на $n копиях игры за $((SECONDS-start)) с"
for i in $(seq 0 $((n-1))); do
  [ -s "local/suite-$i.txt" ] || continue
  L=$(grep -m1 '^LOG: ' "local/suite-$i.out" | sed 's/^LOG: //')
  [ -z "$L" ] && { echo "  копия $i: нет лога"; fail=1; continue; }
  awk '
    /TEST SECTION /     { if (name != "") report(); name=$0; sub(/.*TEST SECTION /, "", name); p=0; f=0; e=0; lines=""; next }
    /TEST EXPECT .*: PASS/ { p++; next }
    /TEST EXPECT .*: FAIL/ { f++; x=$0; sub(/.*TEST EXPECT /, "", x); lines=lines "    FAIL " x "\n"; next }
    /TEST UNITY (Error|Exception):/ { e++; x=$0; sub(/.*TEST UNITY /, "", x); lines=lines "    UNITY " substr(x,1,160) "\n"; next }
    /TEST: script finished/ { done=1 }
    function report() { printf "%-24s pass=%d fail=%d unity=%d\n%s", name, p, f, e, lines; if (f>0||e>0) bad=1 }
    END { if (name != "") report(); if (!done) { print "  НЕ ЗАВЕРШИЛСЯ"; bad=1 } exit bad }
  ' "$L" || fail=1
  g="${games[$i]}"
  mkdir -p "local/test-shots/suite-$i" && cp "$g"/Logs/shots/*.png "local/test-shots/suite-$i/" 2>/dev/null
  w=$(cygpath -w "$g/DREDGE.exe")
  powershell.exe -NoProfile -Command "Get-Process -Name DREDGE -ErrorAction SilentlyContinue | Where-Object { \$_.Path -eq '$w' } | Stop-Process -Force" >/dev/null 2>&1
done
[ $fail -eq 0 ] && echo "ИТОГ: всё прошло" || echo "ИТОГ: есть провалы"
exit $fail
