#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
swift build -c release
bin=$(swift build -c release --show-bin-path)
app=dist/Airglide.app
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp "$bin/Airglide" "$app/Contents/MacOS/"
cp Airglide.plist "$app/Contents/Info.plist"
cp Airglide.icns "$app/Contents/Resources/"
codesign --force --sign "${SIGN_IDENTITY:--}" "$app"
codesign --verify --strict "$app"
ditto -c -k --keepParent "$app" dist/Airglide-Mac.zip
