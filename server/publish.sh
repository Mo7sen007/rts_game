#!/usr/bin/env bash
set -euo pipefail

# Publishes the relay server as a single self-contained linux-x64 binary.
# The target VPS is an Azure B1 (x86_64); no .NET install is needed there.

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

if [[ -x "$HOME/.dotnet10/dotnet" ]]; then
  export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet10}"
  export PATH="$HOME/.dotnet10:$PATH"
fi

OUT="$ROOT/publish"
rm -rf "$OUT/post"
mkdir -p "$OUT"

dotnet publish "$ROOT/../Server/Server.csproj" \
  -c Release \
  -r linux-x64 \
  --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -o "$OUT"

ls -lh "$OUT/BreadAndPowder.Server"
echo "Published to $OUT (copy BreadAndPowder.Server to the VPS, see server/README.md)."
