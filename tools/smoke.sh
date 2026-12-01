#!/usr/bin/env bash
# Dev helper: (re)launches the Debug build in portable mode (settings in kitbar-smoke\data), never touching %APPDATA%.
# Usage: tools/smoke.sh [app args...]
set -euo pipefail
S=/mnt/c/Users/Sakshi/dev/kitbar-smoke
B="${KITBAR_WIN_DIR:-/mnt/c/Users/Sakshi/dev/kitbar}"
# Ask a running copy to quit cleanly (restores system settings it changed), then force if needed.
(cd "$S" 2>/dev/null && ./Kitbar.exe --quit >/dev/null 2>&1) || true
for _ in 1 2 3 4 5 6 7 8 9 10; do tasklist.exe /FI "IMAGENAME eq Kitbar.exe" 2>/dev/null | grep -q Kitbar.exe || break; sleep 0.5; done
taskkill.exe /IM Kitbar.exe /F >/dev/null 2>&1 || true
sleep 1
mkdir -p "$S"
cp -r "$B"/src/Kitbar.App/bin/Debug/net10.0-windows10.0.19041.0/* "$S/"
touch "$S/portable.txt"
cd "$S" && (./Kitbar.exe "$@" >/dev/null 2>&1 &)
sleep 6
tail -n 20 "$S/data/logs/kitbar.log" | tr -d '\r'
