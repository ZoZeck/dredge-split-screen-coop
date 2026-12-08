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

# fill_testdata <target> <fixture>: a clean test save folder for -dssaves.
# The repository fixture (tests/fixtures/test-save) uses neutral names that are mapped to the
# names the game expects: settings.dat -> dredge-settings.bin, slotN.dat/.json -> saves/dredge-saveN.bin/.json.
# Any other file or folder (a fixture in the game's own layout, e.g. local/fixtures/...) is copied as is.
fill_testdata() {
  rm -rf "${1:?}"; mkdir -p "$1/saves"
  local f n
  for f in "$2"/*; do
    n=$(basename "$f")
    case "$n" in
      settings.dat) cp "$f" "$1/dredge-settings.bin" ;;
      slot[0-9].dat) cp "$f" "$1/saves/dredge-save${n:4:1}.bin" ;;
      slot[0-9].json) cp "$f" "$1/saves/dredge-save${n:4:1}.json" ;;
      *) cp -r "$f" "$1/" ;;
    esac
  done
}
