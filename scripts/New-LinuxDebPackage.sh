#!/usr/bin/env bash
set -euo pipefail

if [[ $# -ne 4 ]]; then
    echo "Usage: $0 PUBLISH_DIRECTORY VERSION ICON_PATH OUTPUT_PATH" >&2
    exit 2
fi

publish_directory=$(realpath "$1")
version=$2
icon_path=$(realpath "$3")
output_path=$(realpath -m "$4")
repository_root=$(realpath "$(dirname "${BASH_SOURCE[0]}")/..")
packaging_root="$repository_root/packaging/linux"

if [[ ! $version =~ ^[0-9]+\.[0-9]+\.[0-9]+(\.[0-9]+)?(-rc\.[1-9][0-9]*(\.(0|[1-9][0-9]*))?)?$ ]]; then
    echo "Invalid Debian package version: '$version'." >&2
    exit 2
fi

if [[ ! -x "$publish_directory/SrvSurvey.Desktop" ]]; then
    echo "The Linux publish entry point is missing or is not executable." >&2
    exit 1
fi

if [[ ! -x "$publish_directory/SrvSurvey.ReplayController" ]]; then
    echo "The Linux replay controller entry point is missing or is not executable." >&2
    exit 1
fi

if [[ ! -f "$publish_directory/release-package.json" ]]; then
    echo "The checksum-indexed release-package.json manifest is missing." >&2
    exit 1
fi

for openxr_file in libSrvSurveyLinuxOpenXrOverlay.so libopenxr_loader.so.1 Khronos-OpenXR-LICENSE JsonCpp-LICENSE; do
    if [[ ! -s "$publish_directory/OpenXR/$openxr_file" ]]; then
        echo "The Linux publish output is missing OpenXR/$openxr_file. Build and install the pinned native OpenXR package before packaging." >&2
        exit 1
    fi
done

if [[ ! -s "$icon_path" ]]; then
    echo "The application icon is missing or empty: '$icon_path'." >&2
    exit 1
fi

if ! command -v dpkg-deb >/dev/null 2>&1; then
    echo "dpkg-deb is required to build the Linux .deb package." >&2
    exit 1
fi

if [[ -e "$output_path" ]]; then
    echo "Refusing to overwrite existing .deb output: '$output_path'." >&2
    exit 1
fi

# Debian sorts '~' before end-of-string so 2.1.3.0~rc.77.30 < 2.1.3.0.
deb_version=${version/-rc./~rc.}
release_tag="xp2-v$version"
release_date=$(git -C "$repository_root" show -s --format=%cs HEAD 2>/dev/null || date -u +%Y-%m-%d)

work_root=$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/srvsurvey-deb.XXXXXXXX")
trap 'rm -rf -- "$work_root"' EXIT

pkg_root="$work_root/srvsurvey"
mkdir -p \
    "$pkg_root/DEBIAN" \
    "$pkg_root/usr/bin" \
    "$pkg_root/usr/lib/srvsurvey" \
    "$pkg_root/usr/share/applications" \
    "$pkg_root/usr/share/doc/srvsurvey" \
    "$pkg_root/usr/share/icons/hicolor/256x256/apps" \
    "$pkg_root/usr/share/licenses/srvsurvey" \
    "$pkg_root/usr/share/metainfo"

cp -a "$publish_directory/." "$pkg_root/usr/lib/srvsurvey/"
rm -rf "$pkg_root/usr/lib/srvsurvey/share"

cat > "$pkg_root/usr/lib/srvsurvey/linux-package-manager.json" <<'EOF'
{
  "schemaVersion": 1,
  "packageManager": "deb",
  "packageName": "srvsurvey",
  "launcherPath": "/usr/bin/srvsurvey"
}
EOF
chmod 0644 "$pkg_root/usr/lib/srvsurvey/linux-package-manager.json"

install -m 0755 "$packaging_root/srvsurvey-launcher" "$pkg_root/usr/bin/srvsurvey"
install -m 0644 \
    "$packaging_root/io.github.fenris159.SrvSurvey.desktop" \
    "$pkg_root/usr/share/applications/io.github.fenris159.SrvSurvey.desktop"
install -m 0644 \
    "$icon_path" \
    "$pkg_root/usr/share/icons/hicolor/256x256/apps/srvsurvey.png"
install -m 0644 \
    "$repository_root/LICENSE" \
    "$pkg_root/usr/share/licenses/srvsurvey/LICENSE"
install -m 0644 \
    "$publish_directory/OpenXR/Khronos-OpenXR-LICENSE" \
    "$publish_directory/OpenXR/JsonCpp-LICENSE" \
    "$pkg_root/usr/share/licenses/srvsurvey/"

python3 "$repository_root/scripts/Render-LinuxMetainfo.py" \
    "$packaging_root/io.github.fenris159.SrvSurvey.metainfo.xml" \
    "$pkg_root/usr/share/metainfo/io.github.fenris159.SrvSurvey.metainfo.xml" \
    "$version" "$release_tag" "$release_date"
chmod 0644 "$pkg_root/usr/share/metainfo/io.github.fenris159.SrvSurvey.metainfo.xml"

cat > "$pkg_root/usr/share/doc/srvsurvey/copyright" <<'EOF'
Format: https://www.debian.org/doc/packaging-manuals/copyright-format/1.0/
Upstream-Name: SrvSurvey-XP
Upstream-Contact: https://github.com/Fenris159/SrvSurvey/issues
Source: https://github.com/Fenris159/SrvSurvey

Files: *
Copyright: SrvSurvey contributors
License: GPL-3.0-only
 Full license text is installed in /usr/share/licenses/srvsurvey/LICENSE
 and /usr/share/common-licenses/GPL-3.

Files: usr/lib/srvsurvey/OpenXR/libopenxr_loader.so.1
Copyright: The Khronos Group Inc. and JsonCpp contributors
License: Apache-2.0 and MIT
 Full license notices are installed in
 /usr/share/licenses/srvsurvey/Khronos-OpenXR-LICENSE and
 /usr/share/licenses/srvsurvey/JsonCpp-LICENSE.
EOF
chmod 0644 "$pkg_root/usr/share/doc/srvsurvey/copyright"

installed_size=$(du -sk "$pkg_root/usr" | awk '{print $1}')

cat > "$pkg_root/DEBIAN/control" <<EOF
Package: srvsurvey
Version: $deb_version
Architecture: amd64
Maintainer: Fenris159 <Fenris159@users.noreply.github.com>
Section: games
Priority: optional
Installed-Size: $installed_size
Homepage: https://github.com/Fenris159/SrvSurvey
Vcs-Browser: https://github.com/Fenris159/SrvSurvey
Vcs-Git: https://github.com/Fenris159/SrvSurvey.git
Bugs: https://github.com/Fenris159/SrvSurvey/issues
Depends: libc6 (>= 2.39), libgcc-s1, libstdc++6 (>= 13.1), libfontconfig1, libice6, libsm6, libx11-6, libxext6, libxrandr2, libxi6, libxcursor1, libxinerama1, libxkbcommon0, libxt6t64 | libxt6, libxtst6, libicu74 | libicu78 | libicu76 | libicu72, libssl3t64 | libssl3, zlib1g, xdg-utils
Recommends: libvulkan1, libsecret-tools, libpipewire-0.3-0t64 | libpipewire-0.3-0, libgl1, libegl1, polkitd | policykit-1
Description: Live exploration, mining, route, and overlay companion for Elite Dangerous
 SrvSurvey-XP reads Elite Dangerous live and historical journals to provide
 exploration, exobiology, mining, navigation, Guardian, colonization, combat,
 and Fleet Carrier / Squadron Carrier itinerary tools with configurable
 desktop, Gamescope, OpenVR, and Linux OpenXR (WiVRn/Monado) overlays.
 .
 Project homepage and source code: https://github.com/Fenris159/SrvSurvey
EOF
chmod 0644 "$pkg_root/DEBIAN/control"

cat > "$pkg_root/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
if [ "$1" = "configure" ]; then
    if command -v update-desktop-database >/dev/null 2>&1; then
        update-desktop-database -q /usr/share/applications || true
    fi
    if command -v gtk-update-icon-cache >/dev/null 2>&1; then
        gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
    fi
fi
exit 0
EOF
chmod 0755 "$pkg_root/DEBIAN/postinst"

cat > "$pkg_root/DEBIAN/postrm" <<'EOF'
#!/bin/sh
set -e
if [ "$1" = "remove" ] || [ "$1" = "purge" ]; then
    if command -v update-desktop-database >/dev/null 2>&1; then
        update-desktop-database -q /usr/share/applications || true
    fi
    if command -v gtk-update-icon-cache >/dev/null 2>&1; then
        gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
    fi
fi
exit 0
EOF
chmod 0755 "$pkg_root/DEBIAN/postrm"

mkdir -p "$(dirname "$output_path")"
dpkg-deb --root-owner-group --build "$pkg_root" "$output_path" >/dev/null
chmod 0644 "$output_path"

echo "Created $output_path (Debian version $deb_version)."
