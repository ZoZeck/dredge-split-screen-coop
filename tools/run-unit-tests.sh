#!/bin/bash
# Тесты кодом, без запуска игры (секунды): правила коопа и проверки кода игры и мода
# по DLL (StaticChecks). Мод собирается в local/buildcheck — в папку игры не попадает.
cd "$(dirname "$0")/.."
. "tools/env.sh"
dotnet build src/DredgeSplitScreen -c Release -o local/buildcheck -v q --nologo >/dev/null 2>&1 || { echo "FAIL сборка мода"; dotnet build src/DredgeSplitScreen -c Release -o local/buildcheck -v q --nologo | grep -E " error " | head; exit 1; }
cd tests/unit && dotnet run -c Release --nologo -v q
