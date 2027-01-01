#!/usr/bin/env bash
set -euo pipefail

# Exports the Godot game client for Windows Desktop (.exe).
# Requires Godot 4.8 Mono export templates installed for Windows.
#
# Run from the repo root:
#   Game/publish-win.sh
#
# Output: Game/publish-win/Game.exe + Game.pck etc.

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

GODOT="${GODOT:-godot-mono}"
OUT="$ROOT/publish-win"
EXPORT_PRESET="${EXPORT_PRESET:-Windows Desktop}"

rm -rf "$OUT"
mkdir -p "$OUT"

echo "Exporting $EXPORT_PRESET to $OUT ..."
"$GODOT" --headless --export-release "$EXPORT_PRESET" "$OUT/Game.exe" \
  --path "$ROOT"

ls -lh "$OUT"
