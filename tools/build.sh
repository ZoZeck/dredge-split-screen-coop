#!/bin/bash
# Тестовая сборка мода (-c Test: с автотестами и отладочными клавишами) прямо в папку модов игры (DREDGE_DIR, по умолчанию Steam на Z:)
# и копия в остальные копии игры для параллельных тестов (DREDGE-2 и т.п.).
set -e
DREDGE_DIR="${DREDGE_DIR:-C:/Program Files (x86)/Steam/steamapps/common/DREDGE}"
cd "$(dirname "$0")/.."
dotnet build src/DredgeSplitScreen -c Test -o "$DREDGE_DIR/Mods/ZoZeck.DredgeSplitScreenCoop"
for g in "$(dirname "$DREDGE_DIR")"/DREDGE-*; do
  [ -d "$g/Mods/ZoZeck.DredgeSplitScreenCoop" ] || continue
  if cp "$DREDGE_DIR/Mods/ZoZeck.DredgeSplitScreenCoop/DredgeSplitScreen.dll" "$DREDGE_DIR/Mods/ZoZeck.DredgeSplitScreenCoop/DredgeSplitScreen.pdb" "$g/Mods/ZoZeck.DredgeSplitScreenCoop/" 2>/dev/null; then
    echo "copied to $g"
  else
    echo "NOT copied to $g (игра там запущена) — потом: tools/sync-mod.sh"
  fi
done
