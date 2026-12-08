#!/bin/bash
# Сборка для игроков: -c Release, без тестового режима, выгрузок и отладочных клавиш.
# Результат: local/release/<ModGUID>.zip — как у шаблона Winch (WinchModTemplate):
# файлы мода (DLL, mod_meta.json, LICENSE, README.md) в корне архива, имя архива —
# ModGUID и не меняется между версиями; DREDGE Mod Manager распаковывает его в
# DREDGE/Mods/<ModGUID>/. Тег выпуска на GitHub — ровно Version из mod_meta.json.
# Рядом — установщик DREDGE-SplitScreen-Coop-Setup.exe (installer/): оба файла прикладываются к выпуску.
set -e
cd "$(dirname "$0")/.."
VER=$(grep -o '"Version": *"[^"]*"' src/DredgeSplitScreen/mod_meta.json | grep -o '[0-9][^"]*')
GUID=$(grep -o '"ModGUID": *"[^"]*"' src/DredgeSplitScreen/mod_meta.json | sed 's/.*"\([^"]*\)"$/\1/')
OUT=local/release; DIR="$OUT/$GUID"
rm -rf "$OUT"; mkdir -p "$DIR"
dotnet build src/DredgeSplitScreen -c Release -o "$OUT/build" -v q --nologo >/dev/null
cp "$OUT/build/DredgeSplitScreen.dll" "$OUT/build/mod_meta.json" "$DIR/"
cp LICENSE README.md README_RU.md "$DIR/"
# проверка: тестовый код в сборку для игроков не попал
for w in CoopTest VirtualGamepad UiDump SceneDump CoopAutorun; do
  if grep -q -a "$w" "$DIR/DredgeSplitScreen.dll"; then echo "FAIL: в сборке для игроков есть $w"; exit 1; fi
done
ZIP="$OUT/$GUID.zip"
powershell.exe -NoProfile -Command "Compress-Archive -Path '$(cygpath -w "$DIR")\*' -DestinationPath '$(cygpath -w "$ZIP")' -Force"
rm -rf "$OUT/build"
# установщик для обычных игроков: скачивает Winch и мод из последних выпусков на GitHub
dotnet build installer -c Release -o "$OUT/setup" -v q --nologo >/dev/null
cp "$OUT/setup/DREDGE-SplitScreen-Coop-Setup.exe" "$OUT/" && rm -rf "$OUT/setup"
echo "установщик: $OUT/DREDGE-SplitScreen-Coop-Setup.exe"
echo "готово: $ZIP (версия $VER — тег выпуска)"
ls -l "$DIR"
