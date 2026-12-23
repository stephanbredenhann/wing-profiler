#!/bin/sh
# Installs Wing Profiler from an unpacked release archive, or from a source checkout after packaging/build.sh.
#   ./install.sh              for you only, in ~/.local
#   sudo ./install.sh /usr/local   for everyone
#   ./install.sh --remove [prefix]
set -eu
cd "$(dirname "$0")"
if [ "${1:-}" = --remove ]; then
  prefix=${2:-$HOME/.local}
  rm -rf "$prefix/lib/wing-profiler" "$prefix/share/doc/wing-profiler"
  rm -f "$prefix/bin/wing-profiler" "$prefix/share/applications/wing-profiler.desktop" "$prefix/share/mime/packages/wing-profiler.xml" \
    "$prefix/share/icons/hicolor/256x256/apps/wing-profiler.png" "$prefix/share/icons/hicolor/scalable/apps/wing-profiler.svg"
  echo "Removed from $prefix. Your projects and saved airfoils were not touched."; exit
fi
prefix=${1:-$HOME/.local}; pub=.; [ -x ./wing-profiler ] || pub=dist/linux-x64
[ -x "$pub/wing-profiler" ] || { echo "Build it first: packaging/build.sh linux" >&2; exit 1; }
sh packaging/stage.sh "$pub" "" "$prefix"
update-desktop-database "$prefix/share/applications" 2>/dev/null || true
update-mime-database "$prefix/share/mime" 2>/dev/null || true
echo "Installed. Start it with $prefix/bin/wing-profiler or from your application menu."
