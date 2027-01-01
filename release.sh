#!/usr/bin/env bash
set -euo pipefail

# Builds all x64 release artifacts locally and optionally publishes a GitHub Release.
#
# Usage:
#   ./release.sh                       # build artifacts into ./release/
#   ./release.sh --publish <tag>       # build + create a GitHub Release with assets
#
# Requirements:
#   - .NET 10 SDK (defaults to ~/.dotnet10 if present)
#   - Godot 4.8 Mono with export templates installed (godot-mono on PATH)
#   - gh CLI authenticated (only for --publish)

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$ROOT"

if [[ -x "$HOME/.dotnet10/dotnet" ]]; then
  export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet10}"
  export PATH="$HOME/.dotnet10:$PATH"
fi
GODOT="${GODOT:-godot-mono}"

OUT="$ROOT/release"
rm -rf "$OUT"
mkdir -p "$OUT"

echo "== Build solution (Release) =="
dotnet build BreadAndPowder.sln -c Release -v q

echo "== Run tests =="
dotnet test Tests/Tests.csproj -c Release --no-build --verbosity q

echo "== Publish Linux x64 server =="
dotnet publish Server/Server.csproj -c Release \
  -r linux-x64 --self-contained \
  -p:PublishSingleFile=true \
  -o "$OUT/server-linux-x64"
chmod +x "$OUT/server-linux-x64/BreadAndPowder.Server"
tar -C "$OUT/server-linux-x64" -czf "$OUT/server-linux-x64.tar.gz" .

echo "== Export Godot clients (Linux x64 + Windows x64) =="
rm -rf Game/build
mkdir -p Game/build/linux-x64 Game/build/windows-x64

"$GODOT" --headless --path Game \
  --export-release "Linux X64" build/linux-x64/BreadAndPowder.x86_64
"$GODOT" --headless --path Game \
  --export-release "Windows Desktop" build/windows-x64/Game.exe

tar -C Game/build/linux-x64 -czf "$OUT/game-linux-x64.tar.gz" .
(cd Game/build/windows-x64 && zip -qr "$OUT/game-windows-x64.zip" .)

ls -lh "$OUT/server-linux-x64.tar.gz" "$OUT/game-linux-x64.tar.gz" "$OUT/game-windows-x64.zip"

if [[ "${1:-}" == "--publish" ]]; then
  TAG="${2:?usage: ./release.sh --publish <tag>}"
  echo "== Publish GitHub Release $TAG =="
  gh release create "$TAG" \
    "$OUT/server-linux-x64.tar.gz" \
    "$OUT/game-linux-x64.tar.gz" \
    "$OUT/game-windows-x64.zip" \
    --title "Bread & Powder $TAG" \
    --generate-notes
fi
