#!/usr/bin/env bash
# Builds the Windows app from WSL using the Windows .NET SDK.
# Usage: ./build.sh [build|test|run|publish]
set -euo pipefail
SRC="$(cd "$(dirname "$0")" && pwd)"
WIN_USER_DIR="${KITBAR_WIN_DIR:-/mnt/c/Users/Sakshi/dev/kitbar}"
DOTNET="/mnt/c/Program Files/dotnet/dotnet.exe"
mkdir -p "$WIN_USER_DIR"
rsync -a --delete --exclude .git --exclude bin --exclude obj --exclude artifacts "$SRC/" "$WIN_USER_DIR/"
cd "$WIN_USER_DIR"
cmd="${1:-build}"
case "$cmd" in
  build)   "$DOTNET" build Kitbar.slnx -c Debug -nologo -v:q ;;
  test)    "$DOTNET" test tests/Kitbar.Tests/Kitbar.Tests.csproj -nologo -v:q ;;
  publish) "$DOTNET" publish src/Kitbar.App/Kitbar.App.csproj -c Release -r win-x64 --self-contained false -o artifacts/publish -nologo -v:q ;;
  run)     "$DOTNET" build src/Kitbar.App/Kitbar.App.csproj -c Debug -nologo -v:q
           ./src/Kitbar.App/bin/Debug/net10.0-windows10.0.19041.0/Kitbar.exe & ;;
  *) echo "unknown command: $cmd"; exit 2 ;;
esac
