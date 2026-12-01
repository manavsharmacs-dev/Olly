#!/bin/bash
# Builds Olly.app with the Swift compiler — no Xcode project needed.
# Needs Xcode or the Command Line Tools (xcode-select --install).
#   ./build.sh          build into build/Olly.app and launch it
#   ./build.sh install  also copy it to ~/Applications
set -euo pipefail
cd "$(dirname "$0")"

APP="build/Olly.app"
ARCH="$(uname -m)"

echo "🦧 Building Olly for ${ARCH}…"
pkill -x Olly 2>/dev/null || true
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp Info.plist "$APP/Contents/Info.plist"

swiftc -O -swift-version 5 \
  -target "$ARCH-apple-macos13.0" \
  -framework AppKit -framework QuartzCore \
  Sources/*.swift \
  -o "$APP/Contents/MacOS/Olly"

# Ad-hoc signature so macOS remembers the Finder permission.
codesign --force --deep --sign - "$APP" >/dev/null

if [[ "${1:-}" == "install" ]]; then
  mkdir -p "$HOME/Applications"
  rm -rf "$HOME/Applications/Olly.app"
  cp -R "$APP" "$HOME/Applications/"
  echo "✅ Installed to ~/Applications/Olly.app"
  open "$HOME/Applications/Olly.app"
else
  echo "✅ Built $APP"
  open "$APP"
fi
