#!/usr/bin/env bash
set -euo pipefail

if [[ $# -ne 8 ]]; then
    echo "Usage: $0 PUBLISH_DIRECTORY VERSION ICON_PATH LINUXDEPLOY APPIMAGETOOL RUNTIME_FILE OUTPUT_PATH UPDATE_INFORMATION" >&2
    exit 2
fi

publish_directory=$(realpath "$1")
version=$2
icon_path=$(realpath "$3")
linuxdeploy=$(realpath "$4")
appimagetool=$(realpath "$5")
runtime_file=$(realpath "$6")
output_path=$(realpath -m "$7")
update_information=$8
repository_root=$(realpath "$(dirname "${BASH_SOURCE[0]}")/..")
packaging_root="$repository_root/packaging/linux"

if [[ ! $version =~ ^[0-9]+\.[0-9]+\.[0-9]+(\.[0-9]+)?(-rc\.[1-9][0-9]*(\.(0|[1-9][0-9]*))?)?$ ]]; then
    echo "Invalid AppImage version: '$version'." >&2
    exit 2
fi

if [[ $update_information != gh-releases-zsync\|*\|*\|*\|*.zsync ]]; then
    echo "Invalid AppImage update information: '$update_information'." >&2
    exit 2
fi

if [[ ! -x "$publish_directory/SrvSurvey.Desktop" ]]; then
    echo "The Linux publish entry point is missing or is not executable." >&2
    exit 1
fi

if [[ ! -f "$publish_directory/release-package.json" ]]; then
    echo "The checksum-indexed release-package.json manifest is missing." >&2
    exit 1
fi

for openxr_file in libSrvSurveyLinuxOpenXrOverlay.so libopenxr_loader.so.1 Khronos-OpenXR-LICENSE JsonCpp-LICENSE; do
    if [[ ! -s "$publish_directory/OpenXR/$openxr_file" ]]; then
        echo "The Linux publish output is missing OpenXR/$openxr_file. Build and install the pinned native OpenXR package before publishing." >&2
        exit 1
    fi
done

if [[ ! -x "$linuxdeploy" ]]; then
    echo "linuxdeploy is missing or is not executable." >&2
    exit 1
fi

if [[ ! -x "$appimagetool" ]]; then
    echo "appimagetool is missing or is not executable." >&2
    exit 1
fi

if [[ ! -s "$runtime_file" ]]; then
    echo "The verified AppImage runtime is missing or empty." >&2
    exit 1
fi

if ! command -v pwsh >/dev/null 2>&1; then
    echo "PowerShell is required to refresh the post-deployment package manifest." >&2
    exit 1
fi

if [[ -e "$output_path" ]]; then
    echo "Refusing to overwrite existing AppImage output: '$output_path'." >&2
    exit 1
fi

work_root=$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/srvsurvey-appimage.XXXXXXXX")
app_dir="$work_root/SrvSurvey.AppDir"
mkdir -p \
    "$app_dir/usr/lib/srvsurvey" \
    "$app_dir/usr/share/applications" \
    "$app_dir/usr/share/icons/hicolor/256x256/apps" \
    "$app_dir/usr/share/metainfo" \
    "$app_dir/usr/share/licenses/srvsurvey"

cp -a "$publish_directory/." "$app_dir/usr/lib/srvsurvey/"
rm -rf "$app_dir/usr/lib/srvsurvey/share"
install -m 0755 "$packaging_root/AppRun" "$app_dir/AppRun"
install -m 0644 \
    "$packaging_root/io.github.fenris159.SrvSurvey.desktop" \
    "$app_dir/io.github.fenris159.SrvSurvey.desktop"
install -m 0644 \
    "$packaging_root/io.github.fenris159.SrvSurvey.desktop" \
    "$app_dir/usr/share/applications/io.github.fenris159.SrvSurvey.desktop"
install -m 0644 "$icon_path" "$app_dir/srvsurvey.png"
install -m 0644 \
    "$icon_path" \
    "$app_dir/usr/share/icons/hicolor/256x256/apps/srvsurvey.png"
release_date=$(git -C "$repository_root" show -s --format=%cs HEAD 2>/dev/null || date -u +%Y-%m-%d)
python3 "$repository_root/scripts/Render-LinuxMetainfo.py" \
    "$packaging_root/io.github.fenris159.SrvSurvey.metainfo.xml" \
    "$app_dir/usr/share/metainfo/io.github.fenris159.SrvSurvey.metainfo.xml" \
    "$version" "xp2-v$version" "$release_date"
chmod 0644 "$app_dir/usr/share/metainfo/io.github.fenris159.SrvSurvey.metainfo.xml"
install -m 0644 \
    "$repository_root/LICENSE" \
    "$app_dir/usr/share/licenses/srvsurvey/LICENSE"
install -m 0644 \
    "$publish_directory/OpenXR/Khronos-OpenXR-LICENSE" \
    "$publish_directory/OpenXR/JsonCpp-LICENSE" \
    "$app_dir/usr/share/licenses/srvsurvey/"
ln -s srvsurvey.png "$app_dir/.DirIcon"

NO_STRIP=1 "$linuxdeploy" --appimage-extract-and-run \
    --appdir="$app_dir" \
    --deploy-deps-only="$app_dir/usr/lib/srvsurvey" \
    --custom-apprun="$packaging_root/AppRun"

pwsh -NoLogo -NoProfile -File \
    "$repository_root/scripts/New-CrossPlatformPackageManifest.ps1" \
    -PublishDirectory "$app_dir/usr/lib/srvsurvey" \
    -Version "$version" \
    -RuntimeIdentifier linux-x64

output_directory=$(dirname "$output_path")
output_name=$(basename "$output_path")
mkdir -p "$output_directory"
(
    cd "$output_directory"
    ARCH=x86_64 VERSION="$version" \
        "$appimagetool" --appimage-extract-and-run \
        --runtime-file "$runtime_file" \
        --updateinformation "$update_information" \
        "$app_dir" "$output_name"
)
chmod 0755 "$output_path"

if [[ ! -s "$output_path.zsync" ]]; then
    echo "appimagetool did not create the expected zsync update asset." >&2
    exit 1
fi

echo "Created $output_path and $output_path.zsync from the checksum-indexed Linux publish output."
