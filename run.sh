#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

# This machine has a broken system .NET 11 install; prefer the local .NET 10 SDK.
if [[ -x "$HOME/.dotnet10/dotnet" ]]; then
  export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet10}"
  export PATH="$HOME/.dotnet10:$PATH"
fi

# Godot launches the already-built assembly, so keep it in sync with the sources.
if [[ "${BP_NO_BUILD:-0}" != "1" ]]; then
  dotnet build "$ROOT/Game/Game.csproj" -v q
fi

exec godot-mono --path "$ROOT/Game" "$@"
