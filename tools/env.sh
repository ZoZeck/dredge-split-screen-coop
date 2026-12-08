#!/bin/bash
# The game path comes only from environment variables: no personal paths in the repository.
#
#   DREDGE_DIR   DREDGE game folder (required)
#   DREDGE_DIR2  a second game copy for parallel tests and live mode (optional)
#
# Keep your own values in local/env.sh (local/ is not tracked by git), for example:
#   export DREDGE_DIR="${DREDGE_DIR:-D:/Steam/steamapps/common/DREDGE}"
#   export DREDGE_DIR2="${DREDGE_DIR2:-D:/Steam/steamapps/common/DREDGE-2}"
# A value given on the command line (DREDGE_DIR=... bash tools/run-test.sh ...) wins over the file.
_ENV_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
[ -f "$_ENV_ROOT/local/env.sh" ] && . "$_ENV_ROOT/local/env.sh"
: "${DREDGE_DIR:?DREDGE_DIR is not set: path to the DREDGE game folder (export it or put it into local/env.sh)}"
