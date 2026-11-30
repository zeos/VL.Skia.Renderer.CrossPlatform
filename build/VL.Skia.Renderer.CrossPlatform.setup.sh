#!/bin/bash
# Run once after copying this exported vvvv app to a Mac:  bash setup.sh
# (works without the executable bit and without Gatekeeper's OK). A folder copied from Windows has lost the executable
# bits, and a downloaded or copied folder carries the quarantine flag, which keeps macOS from starting the app or loading
# its .dylib files. build/VL.Skia.Renderer.CrossPlatform.targets puts this file into every macOS export.
APP="@APP@"

cd "$(dirname "$0")" || exit 1
xattr -dr com.apple.quarantine . 2>/dev/null
chmod +x "$APP" 2>/dev/null
[ -e createdump ] && chmod +x createdump
find . -type f \( -name '*.dylib' -o -name '*.command' -o -name '*.sh' \) -exec chmod +x {} +
echo "Ready: start the app with ./$APP or double-click \"Start $APP.command\"."
