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

print_log() {
    find "$player_data" -name '*.log' -print -exec cat {} \; 2>/dev/null || true
}

fail() {
    echo "$1" >&2
    print_log >&2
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

# Starts with empty player data. Any arguments go to open, before the app.
start_app() {
    rm -rf -- "$player_data"
    # Mark today's anonymous usage check-in as sent, so test runs are not counted as players.
    mkdir -p "$player_data/cross-platform/usage"
    echo '{"Id":"00000000000000000000000000000000","LastAttemptDay":"9999-12-31"}' \
        >"$player_data/cross-platform/usage/local-user.json"
    open -n "$@" "$app"
    wait_for 90 log_contains "Overlay presentation:" || fail "SrvSurvey did not finish starting."
}

# An empty window is a single color. The app's own screens have far more.
window_is_drawn() {
    swift - "$screenshot" <<'SWIFT'
import AppKit

let screenshot = URL(fileURLWithPath: CommandLine.arguments.last!)
for _ in 0..<60 {
    try Process.run(URL(fileURLWithPath: "/usr/sbin/screencapture"), arguments: ["-x", screenshot.path]).waitUntilExit()
    if let image = NSBitmapImageRep(data: try Data(contentsOf: screenshot)) {
        var colors = Set<[Int]>()
        for x in stride(from: image.pixelsWide / 4, to: image.pixelsWide * 3 / 4, by: 4) {
            for y in stride(from: image.pixelsHigh / 6, to: image.pixelsHigh * 3 / 4, by: 4) {
                var pixel = [0, 0, 0, 0]
                image.getPixel(&pixel, atX: x, y: y)
                colors.insert(pixel)
            }
        }
        if colors.count > 50 {
            exit(0)
        }
    }
    sleep(1)
}
exit(1)
SWIFT
}

quit_app() {
    swift - "$bundle_identifier" <<'SWIFT' || fail "SrvSurvey could not be asked to quit."
import AppKit

guard let app = NSRunningApplication.runningApplications(withBundleIdentifier: CommandLine.arguments.last!).first else {
    print("SrvSurvey is not registered as a running app.")
    exit(1)
}
guard app.localizedName == "SrvSurvey", app.activationPolicy == .regular else {
    print("macOS shows the app as '\(app.localizedName ?? "")' with activation policy \(app.activationPolicy.rawValue).")
    exit(1)
}
exit(app.terminate() ? 0 : 1)
SWIFT
    wait_for 60 has_quit || fail "SrvSurvey kept running after it was asked to quit."
    log_contains "Application exit" || fail "SrvSurvey quit without finishing its shutdown work."
}

hdiutil attach -quiet -nobrowse -readonly -mountpoint "$work_root/image" "$disk_image"
ditto "$work_root/image/SrvSurvey.app" "$app"
hdiutil detach -quiet "$work_root/image"
codesign --verify --deep --strict --verbose=2 "$app"

start_app
if ! window_is_drawn; then
    echo "::warning::The window stayed empty on this Mac. Trying again with software drawing."
    print_log
    quit_app
    start_app --env SRVSURVEY_SOFTWARE_RENDERING=1
    window_is_drawn || fail "SrvSurvey opened an empty window."
fi
is_running || fail "SrvSurvey closed by itself after starting."

# No sign-in is waiting, so reaching this message means macOS delivered the link to the running app.
open "srvsurvey://frontier-auth?code=test&state=test"
wait_for 30 log_contains "No Frontier authorization is waiting for this callback." \
    || fail "SrvSurvey did not receive the Frontier sign-in link."
quit_app
echo "SrvSurvey installed, started, and quit cleanly."
