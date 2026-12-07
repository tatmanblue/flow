# Shared by the scripts in this folder. Not run on its own.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SRC="$ROOT/src"
APP="$SRC/Flow"

if ! command -v dotnet >/dev/null 2>&1; then
  echo "The .NET SDK isn't installed. Install .NET 10 (https://dot.net), then try again." >&2
  exit 1
fi

# This machine's desktop platform: macos, linux or windows.
host_platform() {
  case "$(uname -s)" in
    Darwin) echo macos ;;
    Linux) echo linux ;;
    MINGW* | MSYS* | CYGWIN*) echo windows ;;
    *) echo "Unsupported system: $(uname -s)" >&2; exit 1 ;;
  esac
}

# The .NET runtime identifier for a platform on this machine's CPU (x64 or arm64).
runtime_id() {
  local arch
  case "$(uname -m)" in
    arm64 | aarch64) arch=arm64 ;;
    *) arch=x64 ;;
  esac
  case "$1" in
    macos) echo "osx-$arch" ;;
    linux) echo "linux-$arch" ;;
    windows) echo "win-$arch" ;;
    *) echo "Unknown platform: $1 (use macos, windows or linux)" >&2; exit 1 ;;
  esac
}

# The app version from Flow.csproj (for example 1.0.0).
app_version() {
  sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$APP/Flow.csproj" | head -n 1
}

# Builds a self-contained release app for a runtime identifier into $ROOT/build/<rid>.
publish_app() {
  local rid="$1"
  dotnet publish "$APP" -c Release -r "$rid" --self-contained -p:PublishSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true -o "$ROOT/build/$rid"
}
