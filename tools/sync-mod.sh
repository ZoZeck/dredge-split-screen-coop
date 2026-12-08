#!/bin/bash
# Copy the built mod from the main game copy to the other copies (DREDGE-2 etc.).
# The copy must be closed (the mod file is locked while the game runs).
. "$(dirname "${BASH_SOURCE[0]}")/env.sh"
MAIN="$DREDGE_DIR"
src="$MAIN/Mods/ZoZeck.DredgeSplitScreenCoop"
for g in "$(dirname "$MAIN")"/DREDGE-*; do
  [ -d "$g/Mods/ZoZeck.DredgeSplitScreenCoop" ] || continue
  if cp "$src/DredgeSplitScreen.dll" "$src/DredgeSplitScreen.pdb" "$g/Mods/ZoZeck.DredgeSplitScreenCoop/" 2>/dev/null; then echo "mod copied to $g"
  else echo "not copied to $g: the game is running there — close it and try again"; fi
done
