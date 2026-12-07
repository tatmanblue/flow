#!/usr/bin/env bash
# Builds a self-contained release app (no .NET install needed to run it) and says where it is.
#   scripts/build.sh            for this machine's platform
#   scripts/build.sh linux      for another desktop platform: macos, windows or linux
# .NET can build for any platform from any platform.
source "$(dirname "$0")/_common.sh"

platform="${1:-$(host_platform)}"
rid="$(runtime_id "$platform")"
out="$ROOT/build/$rid"
publish_app "$rid"
echo
echo "Built: $out"
case "$platform" in
  windows) echo "Run it: $out/Flow.exe" ;;
  *) echo "Run it: $out/Flow" ;;
esac
