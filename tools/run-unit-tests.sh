#!/bin/bash
# Code tests without starting the game (seconds): co-op rules and checks on the game and mod
# DLLs (StaticChecks). The mod is built into local/buildcheck, not into the game folder.
cd "$(dirname "$0")/.."
. "tools/env.sh"
dotnet build src/DredgeSplitScreen -c Release -o local/buildcheck -v q --nologo >/dev/null 2>&1 || { echo "FAIL сборка мода"; dotnet build src/DredgeSplitScreen -c Release -o local/buildcheck -v q --nologo | grep -E " error " | head; exit 1; }
cd tests/unit && dotnet run -c Release --nologo -v q
