#!/bin/bash
# Сборка мода прямо в папку модов игры (DREDGE_DIR, по умолчанию Steam на Z:)
# и копия в остальные копии игры для параллельных тестов (DREDGE-2 и т.п.).
set -e
DREDGE_DIR="${DREDGE_DIR:-C:/Program Files (x86)/Steam/steamapps/common/DREDGE}"
cd "$(dirname "$0")/.."
dotnet build src/DredgeSplitScreen -c Release -o "$DREDGE_DIR/Mods/local.DredgeSplitScreen"
for g in "$(dirname "$DREDGE_DIR")"/DREDGE-*; do
  [ -d "$g/Mods/local.DredgeSplitScreen" ] || continue
  if cp "$DREDGE_DIR/Mods/local.DredgeSplitScreen/DredgeSplitScreen.dll" "$DREDGE_DIR/Mods/local.DredgeSplitScreen/DredgeSplitScreen.pdb" "$g/Mods/local.DredgeSplitScreen/" 2>/dev/null; then
    echo "copied to $g"
  else
    echo "NOT copied to $g (игра там запущена) — потом: tools/sync-mod.sh"
  fi
done
