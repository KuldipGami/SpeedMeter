#!/usr/bin/env bash
# Builds SpeedMeter.exe (Windows, x64) from Linux or Windows.
# Needs the .NET 8 SDK (here: ~/.dotnet, installed with dotnet-install.sh).
set -euo pipefail
cd "$(dirname "$0")"
DOTNET="${DOTNET:-$HOME/.dotnet/dotnet}"
command -v "$DOTNET" >/dev/null || DOTNET=dotnet
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
"$DOTNET" publish SpeedMeter -c Release -r win-x64 -o publish
cp publish/SpeedMeter.exe SpeedMeter.exe
echo "Built $(pwd)/SpeedMeter.exe"
