#!/bin/bash
# run-scenario.sh <name> [timeout-sec] — run one exploration scenario from tests/scenarios.yaml
# (cuts its block into local/scenario-<name>.txt and runs it with tools/run-test.sh).
# Without arguments — list the scenario names.
cd "$(dirname "$0")/.."
F=tests/scenarios.yaml
if [ -z "$1" ]; then grep -E '^[a-z0-9-]+: \|' "$F" | cut -d: -f1; exit 0; fi
mkdir -p local
OUT="local/scenario-$1.txt"
awk -v n="$1" '$0 == n": |" { on = 1; next } on && /^[^ ]/ { exit } on { sub(/^  /, ""); print }' "$F" > "$OUT"
[ -s "$OUT" ] || { echo "no scenario '$1' in $F (tools/run-scenario.sh lists them)"; exit 1; }
exec tools/run-test.sh "$OUT" "${2:-600}"
