#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

if [[ -x "$HOME/.dotnet10/dotnet" ]]; then
  export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet10}"
  export PATH="$HOME/.dotnet10:$PATH"
fi

cd "$ROOT"
exec dotnet test Tests/Tests.csproj "$@"
