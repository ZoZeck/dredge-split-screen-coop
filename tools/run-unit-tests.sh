#!/bin/bash
# Быстрые тесты правил коопа кодом, без игры (секунды).
cd "$(dirname "$0")/../tests/unit" && dotnet run -c Release --nologo -v q
