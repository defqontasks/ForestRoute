#!/bin/zsh
set -euo pipefail
cd "${0:A:h}/.."

version=$(<VERSION)
package_dir="$PWD/dist"
release_dir="$PWD/releases/$version"
image_name="ForestRoute-$version.dmg"
package_image="$package_dir/$image_name"
clt_bin=/Library/Developer/CommandLineTools/usr/bin
mkdir -p build
work_dir=$(mktemp -d "$PWD/build/dmg.XXXXXX")
mount_point="$work_dir/mount"
image_attached=NO
cleanup() {
  if [[ "$image_attached" == YES ]] && ! hdiutil detach "$mount_point" -force; then
    print -u2 "Could not detach $mount_point. Leaving $work_dir in place."
    return 1
  fi
  rm -rf "$work_dir"
}
trap cleanup EXIT

stage="$work_dir/stage"
staged_app="$stage/ForestRoute.app"
image="$work_dir/$image_name"
writable_image="$work_dir/writable.dmg"
mkdir "$stage" "$mount_point"
if [[ -e "$release_dir" || -L "$release_dir" || -e "$package_image" || -L "$package_image" ]]; then
  print -u2 "Release $version already has an archive or disk image."
  exit 1
fi
./Scripts/make-app-bundle.sh "$stage" "$version"
ln -s /Applications "$stage/Applications"
cp "Scripts/Read Me First.txt" "Scripts/Fix & Open ForestRoute.command" "$stage/"
chmod +x "$stage/Fix & Open ForestRoute.command"
icon="$staged_app/Contents/Resources/AppIcon.icns"
cp "$icon" "$stage/.VolumeIcon.icns"
# Allow room for HFS+ metadata and allocation overhead beyond the staged files.
stage_kib=$(du -Ask "$stage" | cut -f1)
image_mib=$(( (stage_kib + 1023) / 1024 + 16 ))
hdiutil create -size "${image_mib}m" -fs HFS+ -volname ForestRoute "$writable_image"
hdiutil attach "$writable_image" -nobrowse -owners off -mountpoint "$mount_point"
image_attached=YES
image_app="$mount_point/ForestRoute.app"
# Preserve the staged signature while omitting Finder metadata and resource forks.
ditto --norsrc --noextattr "$staged_app" "$image_app"
cp -p "$stage/Read Me First.txt" "$stage/Fix & Open ForestRoute.command" "$stage/.VolumeIcon.icns" "$mount_point/"
cp -P "$stage/Applications" "$mount_point/Applications"
"$clt_bin/SetFile" -a C "$mount_point"
hdiutil detach "$mount_point"
image_attached=NO
hdiutil convert "$writable_image" -format UDZO -o "$image"

notarised=NO
if [[ -n "${NOTARY_PROFILE:-}" ]]; then
  xcrun notarytool submit "$image" --keychain-profile "$NOTARY_PROFILE" \
    --wait --output-format json > "$work_dir/notary-result.json"
  result=$(plutil -extract status raw "$work_dir/notary-result.json")
  if [[ "$result" != Accepted ]]; then
    cat "$work_dir/notary-result.json" >&2
    exit 1
  fi
  xcrun stapler staple "$image"
  xcrun stapler staple "$staged_app"
  notarised=YES
else
  print "Skipping notarisation because NOTARY_PROFILE is unset."
fi

codesign --verify --deep --strict --verbose=2 "$staged_app"
signing_mode=ad-hoc
if [[ -n "${SIGN_IDENTITY:-}" ]]; then
  signing_mode="hardened runtime ($SIGN_IDENTITY)"
fi
git_hash=$(git rev-parse --short HEAD 2>/dev/null || print unavailable)
minimum_macos=$(plutil -extract LSMinimumSystemVersion raw "$staged_app/Contents/Info.plist")
cat > "$work_dir/BUILD.txt" <<EOF
Version: $version
Date: $(date -u '+%Y-%m-%dT%H:%M:%SZ')
Git: $git_hash
Signing: $signing_mode
Minimum macOS: $minimum_macos
Notarised: $notarised
EOF

# Store the original ICNS bytes in the local DMG's Finder icon resource.
# Conversion and notarisation must finish before writing this resource fork.
{
  print -r -- "data 'icns' (-16455) {"
  xxd -p -c 32 "$icon" | sed -E 's/.*/  $"&"/'
  print -r -- '};'
} > "$work_dir/icon.r"
"$clt_bin/Rez" -append "$work_dir/icon.r" -o "$image"
"$clt_bin/SetFile" -a C "$image"
hdiutil verify "$image"
mkdir -p "$mount_point"
hdiutil attach "$image" -readonly -nobrowse -mountpoint "$mount_point"
image_attached=YES
codesign --verify --deep --strict --verbose=2 "$image_app"
hdiutil detach "$mount_point"
image_attached=NO

mkdir -p "$package_dir" "$PWD/releases"
mkdir "$release_dir"
mv "$staged_app" "$work_dir/BUILD.txt" "$release_dir/"
mv -n "$image" "$package_image"
if [[ -e "$image" ]]; then
  print -u2 "Cannot replace $package_image."
  exit 1
fi
print -r -- "Packaged $package_image"
print -r -- "Archived $release_dir/ForestRoute.app"
