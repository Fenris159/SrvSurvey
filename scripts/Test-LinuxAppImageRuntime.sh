#!/usr/bin/env bash
set -euo pipefail
# Keep readelf/ldd diagnostics stable when validating on localized desktops.
export LC_ALL=C

if [[ $# -ne 1 ]]; then
    echo "Usage: $0 APPIMAGE_PATH" >&2
    exit 2
fi

appimage=$(realpath "$1")
if [[ ! -x "$appimage" ]]; then
    echo "The AppImage is missing or is not executable: '$appimage'." >&2
    exit 1
fi

for command_name in file ldd readelf setsid timeout xvfb-run; do
    if ! command -v "$command_name" >/dev/null 2>&1; then
        echo "Required validation command is unavailable: '$command_name'." >&2
        exit 1
    fi
done

work_root=$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/srvsurvey-appimage-runtime.XXXXXXXX")
cleanup() {
    # Xvfb can finish writing its transient files just after the smoke process
    # exits. Leave the working directory and retry so that this best-effort
    # teardown cannot turn a successful runtime validation into a failed job.
    cd "${RUNNER_TEMP:-${TMPDIR:-/tmp}}" 2>/dev/null || cd /
    local attempt
    for attempt in 1 2 3 4 5; do
        if rm -rf -- "$work_root" 2>/dev/null; then
            return 0
        fi
        sleep 0.2
    done
    echo "Warning: unable to completely remove temporary AppImage validation files: '$work_root'." >&2
    return 0
}
trap cleanup EXIT

cd "$work_root"
"$appimage" --appimage-extract >/dev/null
app_dir="$work_root/squashfs-root"
app_library_directory="$app_dir/usr/lib/srvsurvey"
system_library_directory="$app_dir/usr/lib"
openxr_library_directory="$app_library_directory/OpenXR"
library_path="$openxr_library_directory:$app_library_directory:$system_library_directory"

openxr_loader="$openxr_library_directory/libopenxr_loader.so.1"
if [[ ! -s "$openxr_loader" ]] \
    || ! readelf --dynamic "$openxr_loader" | grep -Fq 'Library soname: [libopenxr_loader.so.1]'; then
    echo "The AppImage must contain the pinned OpenXR loader with SONAME libopenxr_loader.so.1." >&2
    exit 1
fi
for notice in Khronos-OpenXR-LICENSE JsonCpp-LICENSE; do
    if [[ ! -s "$openxr_library_directory/$notice" ]] \
        || [[ ! -s "$app_dir/usr/share/licenses/srvsurvey/$notice" ]]; then
        echo "Missing OpenXR dependency notice: '$notice'." >&2
        exit 1
    fi
done
if readelf --dynamic "$openxr_loader" | grep -Fiq 'Shared library: [libjsoncpp'; then
    echo "The portable OpenXR loader must use its vendored JsonCpp, not a distro JsonCpp ABI." >&2
    exit 1
fi

# Refuse to raise the Ubuntu 24.04 baseline accidentally when updating the SDK
# or building packages on a newer distribution. Ignore defined symbol versions.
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
        && ! grep -Eq "not a dynamic executable|statically linked" \
            <<<"$dependency_output"; then
        echo "Dependency inspection failed for '$candidate':" >&2
        echo "$dependency_output" >&2
        dependency_failure=1
    fi
done < <(find "$app_dir" -type f -print0)

if [[ $dependency_failure -ne 0 ]]; then
    exit 1
fi

# Exercise the real managed Check connection -> native probe -> private loader
# path, without a headset, game, GPU device, or installed OpenXR runtime. The
# explicit manifest with a missing runtime also checks XR_RUNTIME_JSON handling.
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
    timeout 25s "$app_dir/AppRun" --check-linux-openxr wivrn >"$probe_log" 2>&1
probe_status=$?
set -e
if [[ $probe_status -ne 1 ]] \
    || ! grep -Fq "calling init: $openxr_loader" "$probe_log" \
    || ! grep -Fq '"RuntimeAvailable":true,"HeadsetPresent":false' "$probe_log" \
    || ! grep -Fq 'The active OpenXR runtime could not be opened.' "$probe_log"; then
    echo "The packaged managed OpenXR probe did not reach runtime discovery through the private loader." >&2
    cat "$probe_log" >&2
    exit 1
fi
echo "Packaged Check connection reached OpenXR runtime discovery (the test runtime library is intentionally absent)."

# App logs can include NULs from native X11 chatter; always search as text.
log_contains() {
    local needle=$1
    shift
    local root
    for root in "$@"; do
        if [[ -d "$root" ]] \
            && grep -R -a -F -q -- "$needle" "$root" 2>/dev/null; then
            return 0
        fi
    done
    return 1
}

dump_logs() {
    local process_log=$1
    local data_root=$2
    if [[ -f "$process_log" ]]; then
        cat "$process_log" >&2 || true
    fi
    if [[ -d "$data_root" ]]; then
        find "$data_root" -maxdepth 5 -type f -print -exec sed -n '1,200p' {} \; >&2 || true
    fi
}

stop_smoke_process_group() {
    local process_group_id=$1
    if [[ ! "$process_group_id" =~ ^[0-9]+$ ]] \
        || (( process_group_id <= 1 )); then
        echo "Refusing to stop an invalid smoke-test process group: '$process_group_id'." >&2
        return 1
    fi

    # xvfb-run is a wrapper. Stopping only its PID can leave Xvfb and SrvSurvey
    # alive, so own each smoke run as a session and stop the whole process group.
    kill -TERM -- "-$process_group_id" 2>/dev/null || true
    sleep 1
    kill -KILL -- "-$process_group_id" 2>/dev/null || true

    local wait_status=0
    set +e
    wait "$process_group_id" 2>/dev/null
    wait_status=$?
    set -e
    SMOKE_WAIT_STATUS=$wait_status
}

# Start the AppImage under Xvfb and wait until expected log markers appear
# (or until the deadline). Avalonia/X11 init can take longer than a fixed
# 8s kill window under busy CI runners.
run_smoke_until_logs() {
    local process_log=$1
    local data_root=$2
    local deadline_seconds=$3
    shift 3
    local markers=("$@")

    set +e
    setsid --wait xvfb-run --auto-servernum --server-args="-screen 0 1280x800x24" \
        env \
            HOME="$smoke_root/home" \
            XDG_CONFIG_HOME="$smoke_root/config" \
            XDG_DATA_HOME="$data_root" \
            XDG_CACHE_HOME="$smoke_root/cache" \
            XDG_RUNTIME_DIR="$smoke_root/runtime" \
            XDG_SESSION_TYPE=wayland \
            WAYLAND_DISPLAY=wayland-ci \
            ${EXTRA_SMOKE_ENV:-} \
            "$app_dir/AppRun" >"$process_log" 2>&1 &
    local app_pid=$!
    set -e

    local elapsed=0
    local all_found=0
    while (( elapsed < deadline_seconds )); do
        if ! kill -0 "$app_pid" 2>/dev/null; then
            wait "$app_pid" || true
            echo "The AppImage exited before smoke markers were observed (after ${elapsed}s)." >&2
            dump_logs "$process_log" "$data_root"
            return 1
        fi

        all_found=1
        local marker
        for marker in "${markers[@]}"; do
            if ! log_contains "$marker" "$data_root/SrvSurvey/logs" "$data_root"; then
                all_found=0
                break
            fi
        done
        if (( all_found == 1 )); then
            break
        fi

        sleep 1
        elapsed=$((elapsed + 1))
    done

    if (( all_found != 1 )); then
        stop_smoke_process_group "$app_pid"
        echo "Timed out after ${deadline_seconds}s waiting for AppImage log markers:" >&2
        printf '  - %s\n' "${markers[@]}" >&2
        dump_logs "$process_log" "$data_root"
        return 1
    fi

    # Markers observed while the process is still alive — success for this phase.
    stop_smoke_process_group "$app_pid"
    # 143 = 128+SIGTERM is expected; 0 if it exited cleanly after TERM.
    if [[ $SMOKE_WAIT_STATUS -ne 0 \
        && $SMOKE_WAIT_STATUS -ne 143 \
        && $SMOKE_WAIT_STATUS -ne 137 ]]; then
        # Still accept if markers were found; native shutdown can be noisy.
        :
    fi
    return 0
}

smoke_root="$work_root/smoke"
mkdir -p \
    "$smoke_root/home" \
    "$smoke_root/config" \
    "$smoke_root/data" \
    "$smoke_root/cache" \
    "$smoke_root/runtime"
chmod 0700 "$smoke_root/runtime"
smoke_log="$smoke_root/process.log"
smoke_deadline_seconds=${SRVSURVEY_APPIMAGE_SMOKE_SECONDS:-25}

unset EXTRA_SMOKE_ENV
if ! run_smoke_until_logs \
    "$smoke_log" \
    "$smoke_root/data" \
    "$smoke_deadline_seconds" \
    "Display host: LinuxXWayland" \
    "X11 overlay window policy: utility windows with standard topmost stacking." \
    "Overlay presentation: MultipleWindows"; then
    echo "The AppImage did not initialize utility-window overlays with standard topmost stacking." >&2
    exit 1
fi

gamescope_log="$smoke_root/gamescope-process.log"
# Fresh data dir so combined-host selection is observed in a new session log.
gamescope_data="$smoke_root/gamescope-data"
mkdir -p "$gamescope_data"
export EXTRA_SMOKE_ENV="GAMESCOPE_WAYLAND_DISPLAY=gamescope-ci"
if ! run_smoke_until_logs \
    "$gamescope_log" \
    "$gamescope_data" \
    "$smoke_deadline_seconds" \
    "Overlay presentation: CombinedWindow"; then
    echo "The Gamescope smoke run did not select the combined overlay host." >&2
    exit 1
fi

echo "AppImage OpenXR loader, dependency closure, ordinary XWayland behavior, and Gamescope combined-host selection passed."
