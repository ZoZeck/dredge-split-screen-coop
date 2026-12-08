#!/bin/bash
# Test build of the mod (-c Test: autotests and debug keys) straight into the game's mod folder (DREDGE_DIR, see tools/env.sh),
# then copied into the other game copies used for parallel tests (DREDGE-2 etc.).
set -e
. "$(dirname "${BASH_SOURCE[0]}")/env.sh"
cd "$(dirname "$0")/.."
dotnet build src/DredgeSplitScreen -c Test -o "$DREDGE_DIR/Mods/ZoZeck.DredgeSplitScreenCoop"
for g in "$(dirname "$DREDGE_DIR")"/DREDGE-*; do
  [ -d "$g/Mods/ZoZeck.DredgeSplitScreenCoop" ] || continue
  if cp "$DREDGE_DIR/Mods/ZoZeck.DredgeSplitScreenCoop/DredgeSplitScreen.dll" "$DREDGE_DIR/Mods/ZoZeck.DredgeSplitScreenCoop/DredgeSplitScreen.pdb" "$g/Mods/ZoZeck.DredgeSplitScreenCoop/" 2>/dev/null; then
    echo "copied to $g"
  else
    echo "NOT copied to $g (the game is running there) — later: tools/sync-mod.sh"
  fi
done
