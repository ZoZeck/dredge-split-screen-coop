#!/bin/bash
# Скопировать собранный мод из основной копии игры в остальные (DREDGE-2 и т.п.).
# Копия должна быть закрыта (файл мода занят, пока игра запущена).
MAIN="${DREDGE_DIR:-C:/Program Files (x86)/Steam/steamapps/common/DREDGE}"
src="$MAIN/Mods/local.DredgeSplitScreen"
for g in "$(dirname "$MAIN")"/DREDGE-*; do
  [ -d "$g/Mods/local.DredgeSplitScreen" ] || continue
  if cp "$src/DredgeSplitScreen.dll" "$src/DredgeSplitScreen.pdb" "$g/Mods/local.DredgeSplitScreen/" 2>/dev/null; then echo "мод скопирован в $g"
  else echo "не скопировано в $g: игра там запущена — закройте её и повторите"; fi
done
