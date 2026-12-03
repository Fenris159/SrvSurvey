#!/usr/bin/env bash
set -euo pipefail

if [[ $# -lt 4 || $# -gt 5 ]]; then
    echo "Usage: $0 VERSION RELEASE_TAG TARBALL_PATH OUTPUT_DIRECTORY [REPOSITORY]" >&2
    exit 2
fi

version=$1
release_tag=$2
tarball_path=$(realpath "$3")
output_directory=$(realpath -m "$4")
repository=${5:-Fenris159/SrvSurvey}

if [[ ! $version =~ ^[0-9]+\.[0-9]+\.[0-9]+(\.[0-9]+)?(-rc\.[1-9][0-9]*(\.(0|[1-9][0-9]*))?)?$ ]]; then
    echo "Invalid AUR upstream version: '$version'." >&2
    exit 2
fi

if [[ ! -s "$tarball_path" ]]; then
    echo "The Linux release tarball is missing or empty: '$tarball_path'." >&2
    exit 1
fi

tarball_name="SrvSurvey-XP-${version}-linux-x64.tar.gz"
tarball_sha256=$(sha256sum "$tarball_path" | awk '{print $1}')

# Arch pkgver forbids hyphens; '2.1.3.0rc77.30' sorts strictly before '2.1.3.0' under vercmp.
if [[ $version == *-rc.* ]]; then
    pkgname="srvsurvey-rc-bin"
    pkgver=${version/-rc./rc}
    pkgdesc="Exploration, exobiology, mining, and overlay companion for Elite Dangerous (RC)"
    conflicts_list="('srvsurvey' 'srvsurvey-bin')"
else
    pkgname="srvsurvey-bin"
    pkgver=$version
    pkgdesc="Exploration, exobiology, mining, and overlay companion for Elite Dangerous"
    conflicts_list="('srvsurvey' 'srvsurvey-rc-bin')"
fi

source_url="https://github.com/${repository}/releases/download/${release_tag}/${tarball_name}"
project_url="https://github.com/${repository}"

mkdir -p "$output_directory"

cat > "$output_directory/PKGBUILD" <<EOF
# Maintainer: Fenris159 <Fenris159@users.noreply.github.com>
pkgname=${pkgname}
pkgver=${pkgver}
pkgrel=1
_upstream_ver='${version}'
_release_tag='${release_tag}'
pkgdesc='${pkgdesc}'
arch=('x86_64')
url='${project_url}'
license=('GPL-3.0-only')
depends=(
    'glibc'
    'gcc-libs'
    'icu'
    'openssl'
    'zlib'
    'fontconfig'
    'libice'
    'libsm'
    'libx11'
    'libxext'
    'libxrandr'
    'libxi'
    'libxcursor'
    'libxinerama'
    'libxkbcommon'
    'libxt'
    'libxtst'
    'xdg-utils'
)
optdepends=(
    'vulkan-icd-loader: Linux OpenXR VR overlays for WiVRn and Monado'
    'libsecret: store Frontier OAuth credentials in the desktop keyring'
    'pipewire: Wayland screen capture for FSS and mining detection'
    'libglvnd: GPU-accelerated rendering'
)
provides=('srvsurvey')
conflicts=${conflicts_list}
options=('!strip' '!debug')
source=("${tarball_name}::${source_url}")
noextract=("${tarball_name}")
sha256sums=('${tarball_sha256}')

package() {
    local app_dir="\${pkgdir}/usr/lib/srvsurvey"
    install -dm755 "\${app_dir}"
    bsdtar -xf "\${srcdir}/${tarball_name}" -C "\${app_dir}"

    install -Dm755 "\${app_dir}/share/srvsurvey/srvsurvey-launcher" "\${pkgdir}/usr/bin/srvsurvey"
    install -Dm644 "\${app_dir}/share/applications/io.github.fenris159.SrvSurvey.desktop" \\
        "\${pkgdir}/usr/share/applications/io.github.fenris159.SrvSurvey.desktop"
    install -Dm644 "\${app_dir}/share/metainfo/io.github.fenris159.SrvSurvey.metainfo.xml" \\
        "\${pkgdir}/usr/share/metainfo/io.github.fenris159.SrvSurvey.metainfo.xml"
    install -Dm644 "\${app_dir}/share/icons/hicolor/256x256/apps/srvsurvey.png" \\
        "\${pkgdir}/usr/share/icons/hicolor/256x256/apps/srvsurvey.png"
    install -Dm644 "\${app_dir}/share/licenses/srvsurvey/LICENSE" \\
        "\${pkgdir}/usr/share/licenses/\${pkgname}/LICENSE"
    install -Dm644 "\${app_dir}/OpenXR/Khronos-OpenXR-LICENSE" \\
        "\${pkgdir}/usr/share/licenses/\${pkgname}/Khronos-OpenXR-LICENSE"
    install -Dm644 "\${app_dir}/OpenXR/JsonCpp-LICENSE" \\
        "\${pkgdir}/usr/share/licenses/\${pkgname}/JsonCpp-LICENSE"

    rm -rf "\${app_dir}/share"

    cat > "\${app_dir}/linux-package-manager.json" <<JSON
{
  "schemaVersion": 1,
  "packageManager": "aur",
  "packageName": "\${pkgname}",
  "launcherPath": "/usr/bin/srvsurvey"
}
JSON
    chmod 644 "\${app_dir}/linux-package-manager.json"
}
EOF

conflict_lines=""
if [[ $pkgname == "srvsurvey-rc-bin" ]]; then
    conflict_lines=$'\tconflicts = srvsurvey\n\tconflicts = srvsurvey-bin'
else
    conflict_lines=$'\tconflicts = srvsurvey\n\tconflicts = srvsurvey-rc-bin'
fi

cat > "$output_directory/.SRCINFO" <<EOF
pkgbase = ${pkgname}
	pkgdesc = ${pkgdesc}
	pkgver = ${pkgver}
	pkgrel = 1
	url = ${project_url}
	arch = x86_64
	license = GPL-3.0-only
	depends = glibc
	depends = gcc-libs
	depends = icu
	depends = openssl
	depends = zlib
	depends = fontconfig
	depends = libice
	depends = libsm
	depends = libx11
	depends = libxext
	depends = libxrandr
	depends = libxi
	depends = libxcursor
	depends = libxinerama
	depends = libxkbcommon
	depends = libxt
	depends = libxtst
	depends = xdg-utils
	optdepends = vulkan-icd-loader: Linux OpenXR VR overlays for WiVRn and Monado
	optdepends = libsecret: store Frontier OAuth credentials in the desktop keyring
	optdepends = pipewire: Wayland screen capture for FSS and mining detection
	optdepends = libglvnd: GPU-accelerated rendering
	provides = srvsurvey
${conflict_lines}
	noextract = ${tarball_name}
	options = !strip
	options = !debug
	source = ${tarball_name}::${source_url}
	sha256sums = ${tarball_sha256}

pkgname = ${pkgname}
EOF

bash -n "$output_directory/PKGBUILD"
echo "Created AUR package files for $pkgname ($pkgver) in $output_directory."
