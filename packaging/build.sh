#!/bin/sh
# Builds release files into dist/. Usage: packaging/build.sh [linux] [windows]
# Needs the .NET 10 SDK; the .deb is put together with ar and tar, so it can be built on any distribution.
set -eu
cd "$(dirname "$0")/.."
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' src/WingProfiler.App/WingProfiler.App.csproj)
publish() { rm -rf "dist/$1"; dotnet publish src/WingProfiler.App -c Release -r "$1" --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o "dist/$1" --nologo -v quiet; rm -f dist/"$1"/*.pdb; }

linux() {
  publish linux-x64
  cc -shared -fPIC -O2 -s -o dist/linux-x64/libnofpe.so packaging/nofpe.c
  work=$(mktemp -d "$PWD/dist/deb.XXXXXX"); trap 'rm -rf "$work"' EXIT
  sh packaging/stage.sh dist/linux-x64 "$work/root"
  mkdir "$work/control"
  cat > "$work/control/control" <<END
Package: wing-profiler
Version: $version
Section: graphics
Priority: optional
Architecture: amd64
Depends: libc6, libstdc++6, libgcc-s1, libfontconfig1, libx11-6, libice6, libsm6, zlib1g
Suggests: xfoil
Installed-Size: $(du -sk "$work/root" | cut -f1)
Maintainer: Wing Profiler developers <noreply@users.noreply.github.com>
Description: Design model aircraft wings and export files for CNC machines
 Airfoil library, neural and XFOIL polars, wing analysis, ribs, spars and
 foam cores, with DXF, SVG, HPGL, PDF, STL and checked G-code for laser
 cutters, routers and four-axis hot-wire machines.
END
  (cd "$work/root" && find usr -type f -exec md5sum {} + > "$work/control/md5sums")
  tar -C "$work/control" --owner=0 --group=0 --numeric-owner -czf "$work/control.tar.gz" .
  tar -C "$work/root" --owner=0 --group=0 --numeric-owner -cJf "$work/data.tar.xz" .
  echo 2.0 > "$work/debian-binary"
  deb="$PWD/dist/wing-profiler_${version}_amd64.deb"; rm -f "$deb"
  (cd "$work" && ar rc "$deb" debian-binary control.tar.gz data.tar.xz)
  # The same files as a plain archive with its own installer, for every other distribution.
  mkdir "$work/wing-profiler-$version"
  cp dist/linux-x64/wing-profiler dist/linux-x64/libnofpe.so "$work/wing-profiler-$version/"
  cp -r --parents packaging/stage.sh packaging/wing-profiler.desktop packaging/wing-profiler.xml src/WingProfiler.App/Assets/icon.png src/WingProfiler.App/Assets/icon.svg licenses LICENSE install.sh "$work/wing-profiler-$version/"
  tar -C "$work" --owner=0 --group=0 --numeric-owner -czf "dist/wing-profiler-$version-linux-x64.tar.gz" "wing-profiler-$version"
}

windows() {
  publish win-x64
  cp dist/win-x64/wing-profiler.exe "dist/wing-profiler-$version-windows-x64.exe"
}

mkdir -p dist
for target in "${@:-linux}"; do "$target"; done
ls -l dist
