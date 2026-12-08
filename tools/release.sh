#!/bin/bash
# Player build: -c Release, without the test mode, dumps and debug keys.
# Output: local/release/<ModGUID>.zip, as in the Winch template (WinchModTemplate):
# mod files (DLL, mod_meta.json, LICENSE, README) at the archive root, the archive name is
# the ModGUID and does not change between versions; DREDGE Mod Manager unpacks it into
# DREDGE/Mods/<ModGUID>/. The GitHub release tag is exactly Version from mod_meta.json.
# Next to it — the setup program DREDGE-SplitScreen-Coop-Setup.exe (installer/); both files are attached to the release.
set -e
cd "$(dirname "$0")/.."
VER=$(grep -o '"Version": *"[^"]*"' src/DredgeSplitScreen/mod_meta.json | grep -o '[0-9][^"]*')
GUID=$(grep -o '"ModGUID": *"[^"]*"' src/DredgeSplitScreen/mod_meta.json | sed 's/.*"\([^"]*\)"$/\1/')
OUT=local/release; DIR="$OUT/$GUID"
rm -rf "$OUT"; mkdir -p "$DIR"
dotnet build src/DredgeSplitScreen -c Release -o "$OUT/build" -v q --nologo >/dev/null
cp "$OUT/build/DredgeSplitScreen.dll" "$OUT/build/mod_meta.json" "$DIR/"
cp LICENSE README.md README_RU.md "$DIR/"
# the player build must contain no test code
for w in CoopTest VirtualGamepad UiDump SceneDump CoopAutorun; do
  if grep -q -a "$w" "$DIR/DredgeSplitScreen.dll"; then echo "FAIL: в сборке для игроков есть $w"; exit 1; fi
done
ZIP="$OUT/$GUID.zip"
powershell.exe -NoProfile -Command "Compress-Archive -Path '$(cygpath -w "$DIR")\*' -DestinationPath '$(cygpath -w "$ZIP")' -Force"
rm -rf "$OUT/build"
# setup program: installs Winch 0.6.2 and the mod from the latest GitHub release
dotnet build installer -c Release -o "$OUT/setup" -v q --nologo >/dev/null
cp "$OUT/setup/DREDGE-SplitScreen-Coop-Setup.exe" "$OUT/" && rm -rf "$OUT/setup"
echo "установщик: $OUT/DREDGE-SplitScreen-Coop-Setup.exe"
echo "готово: $ZIP (версия $VER — тег выпуска)"
ls -l "$DIR"
