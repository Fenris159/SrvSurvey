#!/usr/bin/env bash
set -euo pipefail
export LC_ALL=C

if [[ $# -ne 1 ]]; then
    echo "Usage: $0 DEB_PACKAGE_PATH" >&2
    exit 2
fi

deb_path=$(realpath "$1")
if [[ ! -s "$deb_path" ]]; then
    echo "The Debian package is missing or empty: '$deb_path'." >&2
    exit 1
fi

for command_name in dpkg-deb file ldd readelf setsid timeout xvfb-run; do
    if ! command -v "$command_name" >/dev/null 2>&1; then
        echo "Required validation command is unavailable: '$command_name'." >&2
        exit 1
    fi
done

pkg_name=$(dpkg-deb --field "$deb_path" Package)
pkg_arch=$(dpkg-deb --field "$deb_path" Architecture)
pkg_homepage=$(dpkg-deb --field "$deb_path" Homepage)
pkg_description=$(dpkg-deb --field "$deb_path" Description)
pkg_depends=$(dpkg-deb --field "$deb_path" Depends)

if [[ "$pkg_name" != "srvsurvey" ]]; then
    echo "Unexpected Debian package name: '$pkg_name'." >&2
    exit 1
fi
if [[ "$pkg_arch" != "amd64" ]]; then
    echo "Unexpected Debian architecture: '$pkg_arch'." >&2
    exit 1
fi
if [[ "$pkg_homepage" != "https://github.com/Fenris159/SrvSurvey" ]]; then
    echo "Debian Homepage metadata must point to GitHub: '$pkg_homepage'." >&2
    exit 1
fi
if [[ -z "$pkg_description" || "$pkg_description" != *"Elite Dangerous"* ]]; then
    echo "Debian Description metadata is incomplete." >&2
    exit 1
fi
if [[ -z "$pkg_depends" ]]; then
    echo "Debian Depends metadata is missing." >&2
    exit 1
fi

work_root=$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/srvsurvey-deb-runtime.XXXXXXXX")
cleanup() {
    cd "${RUNNER_TEMP:-${TMPDIR:-/tmp}}" 2>/dev/null || cd /
    local attempt
    for attempt in 1 2 3 4 5; do
        if rm -rf -- "$work_root" 2>/dev/null; then
            return 0
        fi
        sleep 0.2
    done
    echo "Warning: unable to completely remove temporary .deb validation files: '$work_root'." >&2
    return 0
}
trap cleanup EXIT

extract_root="$work_root/extract"
mkdir -p "$extract_root"
dpkg-deb -x "$deb_path" "$extract_root"

launcher="$extract_root/usr/bin/srvsurvey"
app_library_directory="$extract_root/usr/lib/srvsurvey"
openxr_library_directory="$app_library_directory/OpenXR"
library_path="$openxr_library_directory:$app_library_directory"

test -x "$launcher"
test -x "$app_library_directory/SrvSurvey.Desktop"
test -x "$app_library_directory/SrvSurvey.ReplayController"
test -s "$app_library_directory/release-package.json"
test -s "$app_library_directory/linux-package-manager.json"
test -s "$extract_root/usr/share/applications/io.github.fenris159.SrvSurvey.desktop"
test -s "$extract_root/usr/share/metainfo/io.github.fenris159.SrvSurvey.metainfo.xml"
test -s "$extract_root/usr/share/icons/hicolor/256x256/apps/srvsurvey.png"
test -s "$extract_root/usr/share/doc/srvsurvey/copyright"
test -s "$extract_root/usr/share/licenses/srvsurvey/LICENSE"

python3 - "$app_library_directory/linux-package-manager.json" <<'PY'
import json
import sys
from pathlib import Path

data = json.loads(Path(sys.argv[1]).read_text(encoding="utf-8"))
assert data.get("schemaVersion") == 1, data
assert data.get("packageManager") == "deb", data
assert data.get("packageName") == "srvsurvey", data
assert data.get("launcherPath") == "/usr/bin/srvsurvey", data
PY

if command -v desktop-file-validate >/dev/null 2>&1; then
    desktop-file-validate "$extract_root/usr/share/applications/io.github.fenris159.SrvSurvey.desktop"
fi
if command -v appstreamcli >/dev/null 2>&1; then
    appstreamcli validate --no-net "$extract_root/usr/share/metainfo/io.github.fenris159.SrvSurvey.metainfo.xml"
fi

openxr_loader="$openxr_library_directory/libopenxr_loader.so.1"
if [[ ! -s "$openxr_loader" ]] \
    || ! readelf --dynamic "$openxr_loader" | grep -Fq 'Library soname: [libopenxr_loader.so.1]'; then
    echo "The .deb package must contain the pinned OpenXR loader with SONAME libopenxr_loader.so.1." >&2
    exit 1
fi
for notice in Khronos-OpenXR-LICENSE JsonCpp-LICENSE; do
    if [[ ! -s "$openxr_library_directory/$notice" ]] \
        || [[ ! -s "$extract_root/usr/share/licenses/srvsurvey/$notice" ]]; then
        echo "Missing OpenXR dependency notice in .deb: '$notice'." >&2
        exit 1
    fi
done
if readelf --dynamic "$openxr_loader" | grep -Fiq 'Shared library: [libjsoncpp'; then
    echo "The portable OpenXR loader must use its vendored JsonCpp, not a distro JsonCpp ABI." >&2
    exit 1
fi

check_symbol_baseline() {
    local library=$1 family=$2 maximum=$3 latest
    latest=$(readelf --dyn-syms --wide "$library" \
        | awk '$7 == "UND" { print $8 }' \
        | grep -oE "${family}_[0-9]+(\\.[0-9]+)+" | sort -Vu | tail -1) || true
    if [[ -n "$latest" ]] \
        && [[ $(printf '%s\n' "$latest" "${family}_$maximum" | sort -V | tail -1) != "${family}_$maximum" ]]; then
        echo "'$library' requires $latest, newer than the Ubuntu 24.04 baseline ${family}_$maximum." >&2
        exit 1
    fi
}
for native_library in "$openxr_loader" "$openxr_library_directory/libSrvSurveyLinuxOpenXrOverlay.so"; do
    check_symbol_baseline "$native_library" GLIBC 2.39
    check_symbol_baseline "$native_library" GLIBCXX 3.4.33
    check_symbol_baseline "$native_library" CXXABI 1.3.15
done

dependency_failure=0
while IFS= read -r -d '' candidate; do
    if ! readelf --file-header "$candidate" >/dev/null 2>&1; then
        continue
    fi
    set +e
    dependency_output=$(LD_LIBRARY_PATH="$library_path" ldd "$candidate" 2>&1)
    dependency_status=$?
    set -e
    if grep -Fq "not found" <<<"$dependency_output"; then
        echo "Unresolved dependency for '$candidate':" >&2
        echo "$dependency_output" >&2
        dependency_failure=1
    elif [[ $dependency_status -ne 0 ]] \
        && ! grep -Eq "not a dynamic executable|statically linked" <<<"$dependency_output"; then
        echo "Dependency inspection failed for '$candidate':" >&2
        echo "$dependency_output" >&2
        dependency_failure=1
    fi
done < <(find "$extract_root" -type f -print0)

if [[ $dependency_failure -ne 0 ]]; then
    exit 1
fi

probe_root="$work_root/openxr-probe"
mkdir -p "$probe_root/config" "$probe_root/home"
cat > "$probe_root/openxr_wivrn.json" <<EOF
{"file_format_version":"1.0.0","runtime":{"name":"WiVRn smoke test","library_path":"$probe_root/missing-runtime.so"}}
EOF
probe_log="$probe_root/connection.log"
set +e
env -u SRVSURVEY_LINUX_OPENXR_LIBRARY -u LD_LIBRARY_PATH \
    HOME="$probe_root/home" XDG_CONFIG_HOME="$probe_root/config" \
    LD_DEBUG=libs \
    XR_RUNTIME_JSON="$probe_root/openxr_wivrn.json" \
    timeout 25s "$launcher" --check-linux-openxr wivrn >"$probe_log" 2>&1
probe_status=$?
set -e
if [[ $probe_status -ne 1 ]] \
    || ! grep -Fq "calling init: $openxr_loader" "$probe_log" \
    || ! grep -Fq '"RuntimeAvailable":true,"HeadsetPresent":false' "$probe_log" \
    || ! grep -Fq 'The active OpenXR runtime could not be opened.' "$probe_log"; then
    echo "The .deb managed OpenXR probe did not reach runtime discovery through the private loader." >&2
    cat "$probe_log" >&2
    exit 1
fi

log_contains() {
    local needle=$1
    shift
    local root
    for root in "$@"; do
        if [[ -d "$root" ]] && grep -R -a -F -q -- "$needle" "$root" 2>/dev/null; then
            return 0
        fi
    done
    return 1
}

smoke_root="$work_root/smoke"
mkdir -p "$smoke_root/home" "$smoke_root/config" "$smoke_root/data" "$smoke_root/cache" "$smoke_root/runtime"
chmod 0700 "$smoke_root/runtime"
smoke_log="$smoke_root/process.log"
smoke_deadline_seconds=${SRVSURVEY_DEB_SMOKE_SECONDS:-25}

set +e
setsid --wait xvfb-run --auto-servernum --server-args="-screen 0 1280x800x24" \
    env \
        HOME="$smoke_root/home" \
        XDG_CONFIG_HOME="$smoke_root/config" \
        XDG_DATA_HOME="$smoke_root/data" \
        XDG_CACHE_HOME="$smoke_root/cache" \
        XDG_RUNTIME_DIR="$smoke_root/runtime" \
        XDG_SESSION_TYPE=wayland \
        WAYLAND_DISPLAY=wayland-ci \
        "$launcher" >"$smoke_log" 2>&1 &
app_pid=$!
set -e

elapsed=0
all_found=0
while (( elapsed < smoke_deadline_seconds )); do
    if ! kill -0 "$app_pid" 2>/dev/null; then
        wait "$app_pid" || true
        echo "The .deb launcher exited before smoke markers were observed (after ${elapsed}s)." >&2
        cat "$smoke_log" >&2 || true
        exit 1
    fi
    if log_contains "Display host: LinuxXWayland" "$smoke_root/data/SrvSurvey/logs" "$smoke_root/data" \
        && log_contains "Overlay presentation: MultipleWindows" "$smoke_root/data/SrvSurvey/logs" "$smoke_root/data"; then
        all_found=1
        break
    fi
    sleep 1
    elapsed=$((elapsed + 1))
done

kill -TERM -- "-$app_pid" 2>/dev/null || true
sleep 1
kill -KILL -- "-$app_pid" 2>/dev/null || true
wait "$app_pid" 2>/dev/null || true

if (( all_found != 1 )); then
    echo "Timed out after ${smoke_deadline_seconds}s waiting for .deb XWayland smoke markers." >&2
    cat "$smoke_log" >&2 || true
    exit 1
fi

echo "Debian package metadata, OpenXR loader, dependency closure, and XWayland startup passed."
