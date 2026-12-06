#!/bin/bash
# Прогон всех регрессионных сценариев (tests/regression/*.txt) — по запуску игры на сценарий (медленно, ~2 мин на сценарий).
# Итог: строки EXPECT PASS/FAIL каждого сценария, ошибки Unity; код выхода 1, если что-то не прошло.
cd "$(dirname "$0")/.."
GAME="${DREDGE_DIR:-C:/Program Files (x86)/Steam/steamapps/common/DREDGE}"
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
