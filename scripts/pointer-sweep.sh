#!/bin/bash
# Launches the built app in several states and sweeps the pointer over it.
# Fails when the app dies or leaves a crash report.
set -uo pipefail
cd "$(dirname "$0")/.."

binary=dist/Airglide.app/Contents/MacOS/Airglide
out=${1:-dist/pointer-sweep}
reports=~/Library/Logs/DiagnosticReports
mkdir -p "$out" "$reports"
marker=$(mktemp)
status=0

swiftc -O -o "$out/sweep" scripts/pointer-sweep.swift || exit 1

run() {
    local name=$1 finished=$2 mode=$3
    shift 3
    echo "::group::Pointer sweep: $name"
    defaults write io.github.castor639.airglide finishedAccessSetup -bool "$finished"
    mkdir -p "$out/$name"
    "$binary" "$@" > "$out/$name/app.log" 2>&1 &
    local pid=$!
    sleep 4
    if ! kill -0 "$pid" 2>/dev/null; then
        echo "The app did not stay up after launch."
        status=1
    else
        "$out/sweep" "$pid" "$out/$name" "$mode" || status=1
    fi
    if kill -0 "$pid" 2>/dev/null; then
        kill "$pid"
        wait "$pid" 2>/dev/null
    else
        wait "$pid"
        echo "The app exited with status $?."
        status=1
    fi
    echo "--- app output"
    tail -n 60 "$out/$name/app.log"
    echo "::endgroup::"
}

run overlay true idle
run preview true idle --demo
run first-launch false idle
# Work in progress while the pointer moves: previews, replies, two assistants,
# an app opening, coaching, a pending review and listening without a microphone.
run tasks true tasks
# A borderless side desk panel on the main screen, under the pointer.
run side-desk true idle --side-desk-preview
# The same at 2x when the display offers a Retina mode, as on most Macs.
if swift scripts/display-mode.swift; then
    sleep 3
    run tasks-2x true tasks
    run side-desk-2x true idle --side-desk-preview
    osascript -e 'tell application "Calculator" to quit' 2>/dev/null
fi
osascript -e 'tell application "Calculator" to quit' 2>/dev/null

sleep 12
found=$(find "$reports" -newer "$marker" \( -name 'Airglide*' -o -name 'sweep*' \) 2>/dev/null)
if [ -n "$found" ]; then
    echo "New crash reports:"
    for report in $found; do
        echo "=== $report"
        head -c 60000 "$report"
        cp "$report" "$out/"
    done
    status=1
else
    echo "No new crash report."
fi
rm -f "$marker" "$out/sweep"
exit $status
