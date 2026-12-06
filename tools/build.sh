#!/bin/bash
# Сборка мода прямо в папку модов игры.
# DREDGE_DIR — папка игры (по умолчанию Steam на Z:).
set -e
DREDGE_DIR="${DREDGE_DIR:-C:/Program Files (x86)/Steam/steamapps/common/DREDGE}"
cd "$(dirname "$0")/.."
dotnet build src/DredgeSplitScreen -c Release -o "$DREDGE_DIR/Mods/local.DredgeSplitScreen"
