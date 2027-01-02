#!/usr/bin/env bash
# Wraps a published osx-arm64 or osx-x64 build in SrvSurvey.app and puts it on a disk image.
set -euo pipefail

if [[ $# -ne 4 ]]; then
    echo "Usage: $0 PUBLISH_DIRECTORY VERSION LOGO_PNG OUTPUT_DMG" >&2
    exit 2
fi

publish_directory=$1
version=$2
logo=$3
output_path=$4
repository_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)

if [[ ! -x "$publish_directory/SrvSurvey.Desktop" ]]; then
    echo "The Mac publish entry point is missing or is not executable." >&2
    exit 1
fi

work_root=$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/srvsurvey-mac-image.XXXXXXXX")
trap 'rm -rf -- "$work_root"' EXIT
image_root="$work_root/image"
contents="$image_root/SrvSurvey.app/Contents"
mkdir -p "$contents/MacOS" "$contents/Resources" "$work_root/SrvSurvey.iconset"

ditto "$publish_directory" "$contents/MacOS"
cp "$repository_root/LICENSE" "$contents/Resources/LICENSE"
cp "$repository_root/packaging/macos/Info.plist" "$contents/Info.plist"
plutil -replace CFBundleShortVersionString -string "$version" "$contents/Info.plist"
plutil -replace CFBundleVersion -string "${version%%-*}" "$contents/Info.plist"

for size in 16 32 128 256 512; do
    double=$((size * 2))
    sips -z "$size" "$size" "$logo" --out "$work_root/SrvSurvey.iconset/icon_${size}x${size}.png" >/dev/null
    sips -z "$double" "$double" "$logo" --out "$work_root/SrvSurvey.iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil --convert icns --output "$contents/Resources/SrvSurvey.icns" "$work_root/SrvSurvey.iconset"

# macOS treats every file beside the executable as code, so each needs a signature before the app
# can be sealed. An unsealed download is reported as damaged, with no way for the player to open it.
# This is an ad-hoc signature: without a paid Apple account the app cannot be notarized. It carries no
# timestamp, because asking Apple's server for one fails when the build machine's clock is off.
find "$contents/MacOS" -type f ! -name SrvSurvey.Desktop -print0 | xargs -0 codesign --force --timestamp=none --sign -
codesign --force --timestamp=none --sign - "$image_root/SrvSurvey.app"
codesign --verify --deep --strict "$image_root/SrvSurvey.app"

ln -s /Applications "$image_root/Applications"
mkdir -p "$(dirname "$output_path")"
# macOS can still be scanning the new files, which makes hdiutil report that the disk is busy.
for attempt in 1 2 3 4 5; do
    if hdiutil create -quiet -volname SrvSurvey -srcfolder "$image_root" -format UDZO -ov "$output_path"; then
        break
    fi
    if [[ $attempt -eq 5 ]]; then
        echo "The disk image could not be created." >&2
        exit 1
    fi
    sleep 5
done
echo "Created $output_path"
