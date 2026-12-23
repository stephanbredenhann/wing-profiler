#!/bin/sh
# Lays the published Linux program out under a folder, the way every Linux package wants it.
# Usage: packaging/stage.sh <publish folder> <root> [prefix]
set -eu
here=$(cd "$(dirname "$0")" && pwd); pub=$1; root=$2; prefix=${3:-/usr}
install -Dm755 "$pub/wing-profiler" "$root$prefix/lib/wing-profiler/wing-profiler"
[ ! -f "$pub/libnofpe.so" ] || install -Dm644 "$pub/libnofpe.so" "$root$prefix/lib/wing-profiler/libnofpe.so"
install -d "$root$prefix/bin"
ln -sf ../lib/wing-profiler/wing-profiler "$root$prefix/bin/wing-profiler"
install -Dm644 "$here/wing-profiler.desktop" "$root$prefix/share/applications/wing-profiler.desktop"
install -Dm644 "$here/wing-profiler.xml" "$root$prefix/share/mime/packages/wing-profiler.xml"
install -Dm644 "$here/../src/WingProfiler.App/Assets/icon.png" "$root$prefix/share/icons/hicolor/256x256/apps/wing-profiler.png"
install -Dm644 "$here/../src/WingProfiler.App/Assets/icon.svg" "$root$prefix/share/icons/hicolor/scalable/apps/wing-profiler.svg"
for f in "$here/../LICENSE" "$here"/../licenses/*; do install -Dm644 "$f" "$root$prefix/share/doc/wing-profiler/$(basename "$f")"; done
