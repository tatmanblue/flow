#!/usr/bin/env bash
# Builds Flow for this Mac and installs it as Flow.app, so it opens from Launchpad, Spotlight or the Dock.
#   scripts/install-mac.sh              install to /Applications (or ~/Applications if /Applications isn't writable)
#   scripts/install-mac.sh --user       install to ~/Applications
#   scripts/install-mac.sh --uninstall  remove Flow.app from both places
# Run it again to update an existing install.
source "$(dirname "$0")/_common.sh"

if [[ "$(host_platform)" != macos ]]; then
  echo "This script installs Flow on macOS only. Use scripts/build.sh on other systems." >&2
  exit 1
fi

BUNDLE_NAME="Flow.app"
BUNDLE_ID="com.github.matt-raffel-eb.flow"

if [[ "${1:-}" == "--uninstall" ]]; then
  removed=0
  for dir in /Applications "$HOME/Applications"; do
    if [[ -d "$dir/$BUNDLE_NAME" ]]; then
      rm -rf "$dir/$BUNDLE_NAME"
      echo "Removed $dir/$BUNDLE_NAME"
      removed=1
    fi
  done
  [[ $removed -eq 1 ]] || echo "Flow.app isn't installed."
  exit 0
fi

if [[ "${1:-}" == "--user" ]]; then
  dest="$HOME/Applications"
elif [[ -n "${1:-}" ]]; then
  echo "Unknown option: $1 (use --user or --uninstall)" >&2
  exit 1
elif [[ -w /Applications ]]; then
  dest="/Applications"
else
  dest="$HOME/Applications"
fi

rid="$(runtime_id macos)"
version="$(app_version)"
version="${version:-1.0.0}"

echo "Building Flow $version for $rid..."
publish_app "$rid"
out="$ROOT/build/$rid"

# Assemble the .app bundle in the build folder first, then move it into place.
bundle="$ROOT/build/$BUNDLE_NAME"
rm -rf "$bundle"
mkdir -p "$bundle/Contents/MacOS" "$bundle/Contents/Resources"
cp -R "$out"/. "$bundle/Contents/MacOS/"
rm -f "$bundle/Contents/MacOS/"*.pdb
chmod +x "$bundle/Contents/MacOS/Flow"
cp "$APP/Assets/flow.icns" "$bundle/Contents/Resources/flow.icns"

cat > "$bundle/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key>
  <string>Flow</string>
  <key>CFBundleDisplayName</key>
  <string>Flow</string>
  <key>CFBundleIdentifier</key>
  <string>$BUNDLE_ID</string>
  <key>CFBundleIconFile</key>
  <string>flow.icns</string>
  <key>CFBundleExecutable</key>
  <string>Flow</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleVersion</key>
  <string>$version</string>
  <key>CFBundleShortVersionString</key>
  <string>$version</string>
  <key>CFBundleInfoDictionaryVersion</key>
  <string>6.0</string>
  <key>LSMinimumSystemVersion</key>
  <string>12.0</string>
  <key>LSApplicationCategoryType</key>
  <string>public.app-category.graphics-design</string>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>NSPrincipalClass</key>
  <string>NSApplication</string>
</dict>
</plist>
PLIST

# Ad-hoc sign the bundle so macOS (especially on Apple silicon) will launch it.
codesign --force --deep --sign - "$bundle" >/dev/null 2>&1 || echo "Warning: ad-hoc code signing failed; the app may not open." >&2

mkdir -p "$dest"
rm -rf "$dest/$BUNDLE_NAME"
mv "$bundle" "$dest/"
# The app was built on this Mac, so remove any quarantine flag that could block it from opening.
xattr -dr com.apple.quarantine "$dest/$BUNDLE_NAME" 2>/dev/null || true
# Tell Launch Services about the new app so it appears in Spotlight and Launchpad right away.
/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister \
  -f "$dest/$BUNDLE_NAME" >/dev/null 2>&1 || true

echo
echo "Installed: $dest/$BUNDLE_NAME"
echo "Open it:   open \"$dest/$BUNDLE_NAME\"   (or search for Flow in Spotlight)"
