#!/usr/bin/env bash
# Compila o plugin em Linux/macOS (cross-compile) e gera o .qlplugin
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet build -c Release
echo
echo "Plugin gerado: $(pwd)/bin/Release/QuickLook.Plugin.TreeExplorer.qlplugin"
