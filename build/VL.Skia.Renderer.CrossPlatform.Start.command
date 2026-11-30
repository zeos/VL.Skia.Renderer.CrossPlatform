#!/bin/bash
# Starts the exported vvvv app on macOS. build/VL.Skia.Renderer.CrossPlatform.targets fills in the values below and puts
# this file, as "Start <App>.command", next to the app. Double-click it in Finder; close the Terminal window or press
# Ctrl+C to stop the app. Its output also goes to <App>.log next to it.
APP="@APP@"
SELFCONTAINED="@SELFCONTAINED@"   # 1: the export carries the .NET runtime and starts as ./$APP

cd "$(dirname "$0")" || exit 1

# Files unpacked from a download or copied from another computer carry the quarantine flag, which keeps macOS from
# starting the app or loading its .dylib files; a folder copied from Windows has lost the executable bits
xattr -dr com.apple.quarantine . 2>/dev/null
chmod +x "$APP" "Start $APP.command" 2>/dev/null

if [ "$SELFCONTAINED" = 1 ]; then
  RUN=("./$APP")
else
  DOTNET="$(command -v dotnet)"
  for d in /usr/local/share/dotnet/dotnet /opt/homebrew/bin/dotnet "$HOME/.dotnet/dotnet"; do
    [ -z "$DOTNET" ] && [ -x "$d" ] && DOTNET="$d"
  done
  if [ -z "$DOTNET" ]; then
    echo "No dotnet found. Install the .NET Runtime 10 (or the .NET 10 SDK) for macOS Arm64:"
    echo "  https://dotnet.microsoft.com/download/dotnet/10.0"
    read -r -p "Press Return to close." _
    exit 1
  fi
  if ! "$DOTNET" --list-runtimes 2>/dev/null | grep -q '^Microsoft.NETCore.App 10\.'; then
    echo "dotnet ($DOTNET) has no .NET runtime 10. Install it from https://dotnet.microsoft.com/download/dotnet/10.0"
    read -r -p "Press Return to close." _
    exit 1
  fi
  RUN=("$DOTNET" "$APP.dll")
fi

LOG="$APP.log"
echo "Starting $APP (log: $PWD/$LOG). Ctrl+C stops it."
"${RUN[@]}" 2>&1 | tee "$LOG"
CODE=${PIPESTATUS[0]}
if [ "$CODE" != 0 ]; then
  echo "$APP ended with exit code $CODE. See $LOG."
  read -r -p "Press Return to close." _
fi
exit "$CODE"
