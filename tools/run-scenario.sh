#!/bin/bash
# run-scenario.sh <name> [timeout-sec] — run one scenario from tests/scenarios.yaml
# (exploration) or tests/regression.yaml (regression): cuts its block into
# local/scenario-<name>.txt and runs it with tools/run-test.sh.
# Without arguments — list the scenario names of both files.
cd "$(dirname "$0")/.."
FILES="tests/scenarios.yaml tests/regression.yaml"
if [ -z "$1" ]; then
  for F in $FILES; do echo "== $F"; grep -E '^[a-z0-9-]+: \|' "$F" | cut -d: -f1; done
  exit 0
fi
mkdir -p local
OUT="local/scenario-$1.txt"
# Block of key "<name>: |" without the 2-space indent (CR stripped, trailing blank lines dropped).
for F in $FILES; do
  awk -v n="$1" '{ sub(/\r$/, "") } $0 == n": |" { on = 1; next } on && /^[^ ]/ { exit }
    on && /^ *$/ { b = b "\n"; next } on { printf "%s", b; b = ""; sub(/^  /, ""); print }' "$F" > "$OUT"
  [ -s "$OUT" ] && break
done
[ -s "$OUT" ] || { echo "no scenario '$1' in $FILES (tools/run-scenario.sh lists them)"; exit 1; }
exec tools/run-test.sh "$OUT" "${2:-600}"
