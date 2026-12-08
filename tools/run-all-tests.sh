#!/bin/bash
# All tests: fast code tests of the rules (seconds), then the regression
# scenarios from tests/regression.yaml — in parallel on two game copies
# (DREDGE_DIR and DREDGE_DIR2 if set); each copy runs its half of the
# scenarios in ONE launch, with "reset" between scenarios (co-op off, the save
# re-read from disk, back to the menu). Summary per scenario; exit code 1 on failure.
# tools/run-all-tests.sh 04 18 — only scenarios whose name contains "04" or "18".
# DREDGE_DIR2=none — one game copy only.
# DRY=1 — only build local/suite-N.txt (no unit tests, no game) and exit.
cd "$(dirname "$0")/.."
. "$(dirname "${BASH_SOURCE[0]}")/env.sh"
MAIN="$DREDGE_DIR"
SECOND="${DREDGE_DIR2:-none}"
FILTERS=("$@")
fail=0

if [ -z "$DRY" ]; then
  echo "=== code tests (rules, no game)"
  unit=$(tools/run-unit-tests.sh 2>&1) || fail=1
  echo "$unit" | grep -E "FAIL|TOTAL"
fi

REG=tests/regression.yaml
# Commands of scenario "<name>: |" in $REG: 2-space indent, CR and comment lines removed.
block() {
  awk -v n="$1" '{ sub(/\r$/, "") } $0 == n": |" { on = 1; next } on && /^[^ ]/ { exit }
    on && /^ *$/ { b = b "\n"; next } on { printf "%s", b; b = ""; sub(/^  /, ""); print }' "$REG" | grep -v '^#'
}
games=("$MAIN"); [ -f "$SECOND/DREDGE.exe" ] && games+=("$SECOND")
n=${#games[@]}
mkdir -p local
for i in $(seq 0 $((n-1))); do : > "local/suite-$i.txt"; done
k=0
for sc in $(grep -E '^[a-z0-9-]+: \|' "$REG" | cut -d: -f1); do
  if [ ${#FILTERS[@]} -gt 0 ]; then ok=0; for f0 in "${FILTERS[@]}"; do [[ "$sc" == *"$f0"* ]] && ok=1; done; [ $ok -eq 1 ] || continue; fi
  f="local/suite-$((k % n)).txt"
  [ -s "$f" ] && echo "reset" >> "$f"
  echo "section $sc" >> "$f"
  block "$sc" >> "$f"
  k=$((k+1))
done
if [ -n "$DRY" ]; then
  for i in $(seq 0 $((n-1))); do echo "local/suite-$i.txt: $(grep -c '^section ' "local/suite-$i.txt") scenarios"; done
  exit 0
fi

start=$SECONDS
pids=()
for i in $(seq 0 $((n-1))); do
  [ -s "local/suite-$i.txt" ] || continue
  DREDGE_DIR="${games[$i]}" tools/run-test.sh "local/suite-$i.txt" "${TEST_TIMEOUT:-3600}" > "local/suite-$i.out" 2>&1 &
  pids+=($!)
done
for p in "${pids[@]}"; do wait $p; done
echo "=== in-game scenarios: $k on $n game copies in $((SECONDS-start)) s"
for i in $(seq 0 $((n-1))); do
  [ -s "local/suite-$i.txt" ] || continue
  L=$(grep -m1 '^LOG: ' "local/suite-$i.out" | sed 's/^LOG: //')
  [ -z "$L" ] && { echo "  copy $i: no log"; fail=1; continue; }
  awk '
    /TEST SECTION /     { if (name != "") report(); name=$0; sub(/.*TEST SECTION /, "", name); p=0; f=0; e=0; lines=""; next }
    /TEST EXPECT .*: PASS/ { p++; next }
    /TEST EXPECT .*: FAIL/ { f++; x=$0; sub(/.*TEST EXPECT /, "", x); lines=lines "    FAIL " x "\n"; next }
    /TEST UNITY (Error|Exception):/ { e++; x=$0; sub(/.*TEST UNITY /, "", x); lines=lines "    UNITY " substr(x,1,160) "\n"; next }
    /TEST: script finished/ { done=1 }
    function report() { printf "%-24s pass=%d fail=%d unity=%d\n%s", name, p, f, e, lines; if (f>0||e>0) bad=1 }
    END { if (name != "") report(); if (!done) { print "  DID NOT FINISH"; bad=1 } exit bad }
  ' "$L" || fail=1
  g="${games[$i]}"
  mkdir -p "local/test-shots/suite-$i" && cp "$g"/Logs/shots/*.png "local/test-shots/suite-$i/" 2>/dev/null
  w=$(cygpath -w "$g/DREDGE.exe")
  powershell.exe -NoProfile -Command "Get-Process -Name DREDGE -ErrorAction SilentlyContinue | Where-Object { \$_.Path -eq '$w' } | Stop-Process -Force" >/dev/null 2>&1
done
[ $fail -eq 0 ] && echo "TOTAL: all passed" || echo "TOTAL: there are failures"
exit $fail
