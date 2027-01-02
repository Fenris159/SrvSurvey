#!/usr/bin/env bash
# Copies the app off its disk image, opens it as a player would, then quits it the way Cmd+Q does.
set -euo pipefail

if [[ $# -ne 2 ]]; then
    echo "Usage: $0 DISK_IMAGE SCREENSHOT_PNG" >&2
    exit 2
fi

disk_image=$1
screenshot=$2
bundle_identifier=io.github.fenris159.SrvSurvey
player_data="$HOME/Library/Application Support/SrvSurvey"
if [[ -e "$player_data" ]]; then
    echo "This test needs an account without SrvSurvey data; '$player_data' already exists." >&2
    exit 1
fi

work_root=$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/srvsurvey-mac-test.XXXXXXXX")
app="$work_root/SrvSurvey.app"
cleanup() {
    pkill -KILL -f "$app/Contents/MacOS/SrvSurvey.Desktop" 2>/dev/null || true
    hdiutil detach -quiet -force "$work_root/image" 2>/dev/null || true
    rm -rf -- "$work_root"
}
trap cleanup EXIT

fail() {
    echo "$1" >&2
    find "$player_data" -name '*.log' -print -exec cat {} \; >&2 2>/dev/null || true
    exit 1
}

log_contains() {
    grep -R -a -F -q -- "$1" "$player_data" 2>/dev/null
}

is_running() {
    pgrep -f "$app/Contents/MacOS/SrvSurvey.Desktop" >/dev/null
}

has_quit() {
    ! is_running
}

wait_for() {
    local seconds=$1
    shift
    local elapsed
    for ((elapsed = 0; elapsed < seconds; elapsed++)); do
        if "$@"; then
            return 0
        fi
        sleep 1
    done
    return 1
}

hdiutil attach -quiet -nobrowse -readonly -mountpoint "$work_root/image" "$disk_image"
ditto "$work_root/image/SrvSurvey.app" "$app"
hdiutil detach -quiet "$work_root/image"
codesign --verify --deep --strict --verbose=2 "$app"

# Mark today's anonymous usage check-in as sent, so test runs are not counted as players.
mkdir -p "$player_data/cross-platform/usage"
echo '{"Id":"00000000000000000000000000000000","LastAttemptDay":"9999-12-31"}' \
    >"$player_data/cross-platform/usage/local-user.json"

open -n "$app"
wait_for 90 log_contains "Overlay presentation:" || fail "SrvSurvey did not finish starting."
sleep 10
is_running || fail "SrvSurvey closed by itself after starting."
screencapture -x "$screenshot" || echo "No screenshot was captured." >&2

# No sign-in is waiting, so reaching this message means macOS delivered the link to the running app.
open "srvsurvey://frontier-auth?code=test&state=test"
wait_for 30 log_contains "No Frontier authorization is waiting for this callback." \
    || fail "SrvSurvey did not receive the Frontier sign-in link."

swift - "$bundle_identifier" <<'SWIFT'
import AppKit

let apps = NSRunningApplication.runningApplications(withBundleIdentifier: CommandLine.arguments[1])
guard let app = apps.first, app.localizedName == "SrvSurvey", app.terminate() else {
    print("SrvSurvey was not registered as a running app, or it refused to quit.")
    exit(1)
}
SWIFT
wait_for 60 has_quit || fail "SrvSurvey kept running after it was asked to quit."
log_contains "Application exit" || fail "SrvSurvey quit without finishing its shutdown work."
echo "SrvSurvey installed, started, and quit cleanly."
