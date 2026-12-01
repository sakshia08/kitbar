#!/usr/bin/env bash
# Dev helper: (re)launches the Debug build in portable mode (settings in kitbar-smoke\data), never touching %APPDATA%.
# Usage: tools/smoke.sh [app args...]
set -euo pipefail
S=/mnt/c/Users/Sakshi/dev/kitbar-smoke
taskkill.exe /IM Kitbar.exe /F >/dev/null 2>&1 || true
sleep 1
mkdir -p "$S"
cp -r /mnt/c/Users/Sakshi/dev/kitbar/src/Kitbar.App/bin/Debug/net10.0-windows10.0.19041.0/* "$S/"
touch "$S/portable.txt"
cd "$S" && (./Kitbar.exe "$@" >/dev/null 2>&1 &)
sleep 6
tail -n 20 "$S/data/logs/kitbar.log" | tr -d '\r'
