#!/bin/bash
# Путь к игре — только через переменные окружения: личных путей в репозитории нет.
#
#   DREDGE_DIR   папка игры DREDGE (обязательно)
#   DREDGE_DIR2  вторая копия игры для параллельных тестов и живого режима (необязательно)
#
# Свои значения удобно держать в local/env.sh (папка local/ в git не попадает), например:
#   export DREDGE_DIR="${DREDGE_DIR:-D:/Steam/steamapps/common/DREDGE}"
#   export DREDGE_DIR2="${DREDGE_DIR2:-D:/Steam/steamapps/common/DREDGE-2}"
# Значение, заданное в команде (DREDGE_DIR=... bash tools/run-test.sh ...), важнее файла.
_ENV_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
[ -f "$_ENV_ROOT/local/env.sh" ] && . "$_ENV_ROOT/local/env.sh"
: "${DREDGE_DIR:?DREDGE_DIR is not set: path to the DREDGE game folder (export it or put it into local/env.sh)}"
