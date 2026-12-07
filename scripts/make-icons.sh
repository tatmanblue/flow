#!/usr/bin/env bash
# Regenerates Flow's app icons in src/Flow/Assets from the drawing code in tools/IconGen.
# Writes flow.ico (Windows), flow.icns (macOS, needs iconutil on a Mac) and flow-256.png (window icon).
# Only needed after changing the icon design; the generated files are committed.
source "$(dirname "$0")/_common.sh"

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

dotnet run --project "$ROOT/tools/IconGen" -c Release -- "$tmp"
assets="$APP/Assets"
mkdir -p "$assets"
cp "$tmp/flow.ico" "$tmp/flow-256.png" "$assets/"

if command -v iconutil >/dev/null 2>&1; then
  iconutil -c icns "$tmp/flow.iconset" -o "$assets/flow.icns"
else
  echo "iconutil not found (it ships with macOS); kept the existing flow.icns." >&2
fi
echo "Icons updated in $assets"
