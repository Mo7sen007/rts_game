#!/usr/bin/env bash
set -euo pipefail

# Publishes the relay server as a self-contained Windows x64 .exe.
# Use this to build server/publish-win/BreadAndPowder.Server.exe for a
# Windows VPS (e.g. Azure B1, Windows Server 2022).

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

if [[ -x "$HOME/.dotnet10/dotnet" ]]; then
  export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet10}"
  export PATH="$HOME/.dotnet10:$PATH"
fi

OUT="$ROOT/publish-win"
rm -rf "$OUT"

dotnet publish "$ROOT/../Server/Server.csproj" \
  -c Release \
  -r win-x64 \
  --self-contained true \
  -p:PublishSingleFile=true \
  -o "$OUT"

ls -lh "$OUT/BreadAndPowder.Server.exe"
echo "Published to $OUT/BreadAndPowder.Server.exe (copy to the Windows VPS, see server/setup-windows.md)."
