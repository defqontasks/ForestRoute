#!/bin/zsh
set -euo pipefail
cd "${0:A:h}/.."

display_version=${2:-$(<VERSION)}
if [[ ! "$display_version" =~ '^[0-9]+\.[0-9]+(\.[0-9]+)?(-beta)?$' ]]; then
  print -u2 "VERSION must have two or three dot-separated numeric components, optionally suffixed -beta."
  exit 1
fi
# Strip leading zeros from each component without changing the display version.
bundle_version=$(print -r -- "$display_version" | sed -E 's/-beta$//; s/(^|\.)0+([0-9])/\1\2/g')
destination=${1:-build}/ForestRoute.app

mkdir -p build
export CLANG_MODULE_CACHE_PATH="${CLANG_MODULE_CACHE_PATH:-$PWD/build/ModuleCache}"
export SWIFTPM_MODULECACHE_OVERRIDE="${SWIFTPM_MODULECACHE_OVERRIDE:-$CLANG_MODULE_CACHE_PATH}"
swift build -c release --disable-sandbox --manifest-cache local
binary_dir=$(swift build -c release --disable-sandbox --manifest-cache local --show-bin-path)

work_dir=$(mktemp -d "$PWD/build/bundle.XXXXXX")
trap 'rm -rf "$work_dir"' EXIT
app="$work_dir/ForestRoute.app"
contents="$app/Contents"
mkdir -p "$contents/MacOS" "$contents/Resources"
install -m 755 "$binary_dir/ForestRoute" "$contents/MacOS/ForestRoute"
install -m 644 Sources/Resources/AppIcon.icns Sources/Resources/sidebar-forest{,-alt}.png "$contents/Resources/"

cat > "$contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key><string>ForestRoute</string>
    <key>CFBundleDisplayName</key><string>ForestRoute</string>
    <key>CFBundleExecutable</key><string>ForestRoute</string>
    <key>CFBundleIdentifier</key><string>com.sas182.ForestRoute</string>
    <key>CFBundleShortVersionString</key><string>$bundle_version</string>
    <key>CFBundleVersion</key><string>$bundle_version</string>
    <key>FRDisplayVersion</key><string>$display_version</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleIconFile</key><string>AppIcon</string>
    <key>LSMinimumSystemVersion</key><string>14.0</string>
    <key>LSApplicationCategoryType</key><string>public.app-category.utilities</string>
    <key>NSHighResolutionCapable</key><true/>
    <key>NSPrincipalClass</key><string>NSApplication</string>
</dict>
</plist>
EOF
plutil -lint "$contents/Info.plist"

if [[ -n "${SIGN_IDENTITY:-}" ]]; then
  codesign --force --deep --sign "$SIGN_IDENTITY" --options runtime \
    --entitlements Scripts/ForestRoute.entitlements "$app"
else
  codesign --force --deep --sign - "$app"
fi
codesign --verify --deep --strict --verbose=2 "$app"

if [[ $# -eq 0 ]]; then
  rm -rf "$destination"
fi
if [[ -e "$destination" || -L "$destination" ]]; then
  print -u2 "Cannot replace $destination."
  exit 1
fi
mv "$app" "$destination"
print -r -- "Built ${destination:A}"
