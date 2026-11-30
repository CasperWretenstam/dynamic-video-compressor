#!/usr/bin/env bash
#
# Builds a minimal ffmpeg.exe and ffprobe.exe for 64-bit Windows, for the
# desktop app to ship, along with everything their GPL licence asks to go
# with them: the exact sources and this recipe.
#
# Runs inside the container described by the Dockerfile next to it, which
# provides the mingw-w64 cross-compiler. Build it from the repository root:
#
#   docker build --output build/ffmpeg/out build/ffmpeg
#
# The build contains FFmpeg's own decoders, demuxers, filters and encoders,
# plus:
#   - x264, the H.264 encoder the app compresses with (GPL v2 or later)
#   - dav1d, an AV1 decoder, since FFmpeg has no software one of its own
#   - zlib, for MOV files with compressed headers and PNG-based codecs
# Network protocols, capture devices, hardware acceleration, ffplay and the
# docs are left out. FFmpeg is configured with --enable-gpl (needed for x264)
# but not --enable-version3, so the result is GPL v2 or later.
#
# Everything is linked statically, so each exe stands alone, and threads use
# Windows' own API rather than a pthreads library.
#
# Writes to the folder given as the first argument (default /out):
#   ffmpeg-<version>-<revision>-win64.zip   ffmpeg.exe and ffprobe.exe in
#                                           bin/, the licence texts and
#                                           BUILDINFO.txt
#   ffmpeg-<version>-<revision>-source.tar  the source archive of each component
#                                           and this recipe
#   SHA256SUMS                              checksums of the two files above
#
# The pinned versions and checksums are in versions.sh.

set -euo pipefail

recipe=$(cd "$(dirname "$0")" && pwd)
# shellcheck source=versions.sh
source "$recipe/versions.sh"

out=${1:-/out}
work=/build
src=$work/src
prefix=$work/prefix
host=x86_64-w64-mingw32
jobs=$(nproc)
name="ffmpeg-${FFMPEG_VERSION}-${BUILD_REVISION}"

mkdir -p "$src" "$prefix" "$out"

# Only the libraries built here, never the container's own.
export PKG_CONFIG_LIBDIR="$prefix/lib/pkgconfig"
export PKG_CONFIG_PATH=

step() { printf '\n==> %s\n' "$*"; }

# Downloads a source archive and fails unless it matches its pinned checksum.
fetch() {
    local url=$1 sha256=$2 file
    file=$src/$(basename "$url")
    curl --fail --silent --show-error --location --retry 3 --output "$file" "$url"
    echo "$sha256  $file" | sha256sum --check --strict -
}

step "Downloading sources"
fetch "$ZLIB_URL" "$ZLIB_SHA256"
fetch "$DAV1D_URL" "$DAV1D_SHA256"
fetch "$FFMPEG_URL" "$FFMPEG_SHA256"

git clone --quiet --no-checkout "$X264_REPO" "$src/x264"
git -C "$src/x264" checkout --quiet "$X264_COMMIT"
if [ "$(git -C "$src/x264" rev-parse HEAD)" != "$X264_COMMIT" ]; then
    echo "x264 checked out at the wrong commit" >&2
    exit 1
fi
# The x264 source as built, for the source package. The git hash is its
# checksum.
git -C "$src/x264" archive --format=tar --prefix="x264-${X264_COMMIT}/" HEAD | xz -9 > "$src/x264-${X264_COMMIT}.tar.xz"

cd "$src"
tar -xf "zlib-${ZLIB_VERSION}.tar.xz"
tar -xf "dav1d-${DAV1D_VERSION}.tar.xz"
tar -xf "ffmpeg-${FFMPEG_VERSION}.tar.xz"

step "Building zlib ${ZLIB_VERSION}"
make -C "zlib-${ZLIB_VERSION}" -f win32/Makefile.gcc -j"$jobs" PREFIX="${host}-" libz.a
make -C "zlib-${ZLIB_VERSION}" -f win32/Makefile.gcc PREFIX="${host}-" \
    BINARY_PATH="$prefix/bin" INCLUDE_PATH="$prefix/include" LIBRARY_PATH="$prefix/lib" install

step "Building x264 ${X264_COMMIT}"
(
    cd x264
    ./configure --host="$host" --cross-prefix="${host}-" --prefix="$prefix" \
        --enable-static --disable-cli --disable-opencl
    make -j"$jobs"
    make install
)

step "Building dav1d ${DAV1D_VERSION}"
(
    cd "dav1d-${DAV1D_VERSION}"
    meson setup build --cross-file package/crossfiles/x86_64-w64-mingw32.meson \
        --prefix="$prefix" --libdir=lib --buildtype=release --default-library=static \
        -Denable_tools=false -Denable_tests=false -Denable_examples=false
    ninja -C build install
)

step "Building FFmpeg ${FFMPEG_VERSION}"
(
    cd "ffmpeg-${FFMPEG_VERSION}"
    ./configure \
        --prefix="$prefix" \
        --enable-cross-compile --arch=x86_64 --target-os=mingw32 --cross-prefix="${host}-" \
        --pkg-config=pkg-config --pkg-config-flags=--static \
        --extra-cflags="-I$prefix/include" --extra-ldflags="-L$prefix/lib -static" \
        --disable-autodetect --enable-w32threads \
        --enable-gpl --enable-libx264 --enable-libdav1d --enable-zlib \
        --disable-ffplay --disable-doc --disable-debug --disable-network --disable-avdevice
    make -j"$jobs"
)

step "Checking the exes"
ffmpeg_src=$src/ffmpeg-${FFMPEG_VERSION}
# A static build should need only DLLs that ship with Windows. A MinGW
# runtime DLL here (libwinpthread, libgcc_s, libstdc++) would mean the exes
# don't run on their own.
dlls=$("${host}-objdump" -p "$ffmpeg_src/ffmpeg.exe" "$ffmpeg_src/ffprobe.exe" | awk '/DLL Name/ { print $3 }' | sort -u)
echo "$dlls"
if echo "$dlls" | grep -qiE 'winpthread|libgcc|libstdc|zlib1|libx264|dav1d'; then
    echo "The exes depend on a DLL that doesn't ship with Windows" >&2
    exit 1
fi

step "Packaging"
package=$work/$name-win64
mkdir -p "$package/bin"
cp "$ffmpeg_src/ffmpeg.exe" "$ffmpeg_src/ffprobe.exe" "$package/bin/"
# The GPL v2 covers the build as a whole. dav1d's BSD licence asks for its
# copyright notice to go with every binary copy, so its text goes in too, and
# zlib's alongside it for completeness.
cp "$ffmpeg_src/COPYING.GPLv2" "$package/LICENSE.txt"
cp "$src/dav1d-${DAV1D_VERSION}/COPYING" "$package/LICENSE.dav1d.txt"
cp "$src/zlib-${ZLIB_VERSION}/LICENSE" "$package/LICENSE.zlib.txt"

configuration=$(sed -n 's/^#define FFMPEG_CONFIGURATION "\(.*\)"$/\1/p' "$ffmpeg_src/config.h")
x264_build=$(sed -n 's/^#define X264_POINTVER "\(.*\)"$/\1/p' "$src/x264/x264_config.h")
{
    echo "FFmpeg ${FFMPEG_VERSION}, build revision ${BUILD_REVISION}, for 64-bit Windows"
    echo
    echo "This build is free software, licensed under the GNU General Public License,"
    echo "version 2 or later (LICENSE.txt). Its complete source code, and the recipe that"
    echo "built it, are in ${name}-source.tar, published alongside it."
    echo
    echo "It includes dav1d and zlib, whose own licences and copyright notices are in"
    echo "LICENSE.dav1d.txt and LICENSE.zlib.txt."
    echo
    echo "Components:"
    component() { printf '  %-7s %-20s %-41s %s\n' "$@"; }
    component FFmpeg "$FFMPEG_VERSION" https://ffmpeg.org "LGPL 2.1 or later; GPL 2 or later as built"
    component x264 "$x264_build" https://code.videolan.org/videolan/x264 "GPL 2 or later"
    component dav1d "$DAV1D_VERSION" https://code.videolan.org/videolan/dav1d "BSD 2-clause"
    component zlib "$ZLIB_VERSION" https://zlib.net "zlib licence"
    echo "  (x264 is commit ${X264_COMMIT} of its stable branch.)"
    echo
    echo "FFmpeg configuration:"
    echo "  ${configuration}"
    echo
    echo "Toolchain (Ubuntu packages):"
    dpkg-query --show --showformat='  ${Package} ${Version}\n' \
        gcc-mingw-w64-x86-64-win32 binutils-mingw-w64-x86-64 mingw-w64-x86-64-dev nasm meson ninja-build
    echo
    echo "DLLs the exes load (all part of Windows):"
    echo "$dlls" | sed 's/^/  /'
    echo
    echo "SHA-256:"
    (cd "$package/bin" && sha256sum ffmpeg.exe ffprobe.exe | sed 's/^/  /')
} > "$package/BUILDINFO.txt"
cat "$package/BUILDINFO.txt"

(cd "$work" && zip -q -r -X "$out/$name-win64.zip" "$name-win64")

sources=$work/$name-source
mkdir -p "$sources/recipe"
cp "$src/ffmpeg-${FFMPEG_VERSION}.tar.xz" "$src/x264-${X264_COMMIT}.tar.xz" \
    "$src/dav1d-${DAV1D_VERSION}.tar.xz" "$src/zlib-${ZLIB_VERSION}.tar.xz" "$sources/"
cp "$recipe/Dockerfile" "$recipe/build.sh" "$recipe/versions.sh" "$sources/recipe/"
tar -C "$work" -cf "$out/$name-source.tar" "$name-source"

(cd "$out" && sha256sum "$name-win64.zip" "$name-source.tar" > SHA256SUMS && cat SHA256SUMS)
