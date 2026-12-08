#!/bin/bash
# Runs all regression scenarios (tests/regression/*.txt), one game launch per scenario (slow, ~2 min each).
# Prints each scenario's EXPECT PASS/FAIL lines and Unity errors; exit code 1 if anything failed.
cd "$(dirname "$0")/.."
. "$(dirname "${BASH_SOURCE[0]}")/env.sh"
GAME="$DREDGE_DIR"
fail=0
for sc in tests/regression/*.txt; do
  echo "=== $(basename "$sc")"
  out=$(tools/run-test.sh "$sc" "${TEST_TIMEOUT:-420}")
  echo "$out" | grep -E "TEST EXPECT|script finished" | sed 's/^ *//'
  if ! echo "$out" | grep -q "script finished"; then echo "  НЕ ЗАВЕРШИЛСЯ"; fail=1; fi
  if echo "$out" | grep -q "EXPECT .*: FAIL"; then fail=1; fi
  if echo "$out" | grep -qE "unity errors=[1-9]"; then echo "  ЕСТЬ ОШИБКИ UNITY"; fail=1; fi
  mkdir -p local/test-shots/$(basename "$sc" .txt) && cp "$GAME"/Logs/shots/*.png local/test-shots/$(basename "$sc" .txt)/ 2>/dev/null
done
powershell.exe -NoProfile -Command "Get-Process -Name DREDGE -ErrorAction SilentlyContinue | Stop-Process -Force" >/dev/null 2>&1
[ $fail -eq 0 ] && echo "ИТОГ: всё прошло" || echo "ИТОГ: есть провалы"
exit $fail
