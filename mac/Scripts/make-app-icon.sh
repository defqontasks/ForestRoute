#!/bin/zsh
# Rebuild Sources/Resources/AppIcon.icns from ../brand/applogo.png
set -euo pipefail
cd "$(dirname "$0")/.."
LOGO="../../brand/applogo.png"
if [[ ! -f "$LOGO" ]]; then
  LOGO="../brand/applogo.png"
fi
if [[ ! -f "$LOGO" ]]; then
  echo "make-app-icon.sh: applogo.png not found in brand/" >&2
  exit 1
fi

WORKDIR="$(mktemp -d)"
ICONSET="$WORKDIR/AppIcon.iconset"
mkdir -p "$ICONSET"
trap 'rm -rf "$WORKDIR"' EXIT

generate() {
  local name="$1"
  local size="$2"
  sips -z "$size" "$size" "$LOGO" --out "$ICONSET/$name" >/dev/null
}

generate "icon_16x16.png" 16
generate "icon_16x16@2x.png" 32
generate "icon_32x32.png" 32
generate "icon_32x32@2x.png" 64
generate "icon_128x128.png" 128
generate "icon_128x128@2x.png" 256
generate "icon_256x256.png" 256
generate "icon_256x256@2x.png" 512
generate "icon_512x512.png" 512
generate "icon_512x512@2x.png" 1024

mkdir -p Sources/Resources
iconutil -c icns "$ICONSET" -o Sources/Resources/AppIcon.icns
echo "Wrote Sources/Resources/AppIcon.icns"
