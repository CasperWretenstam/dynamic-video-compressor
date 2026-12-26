#!/usr/bin/env bash
#
# Builds a minimal libmpv-2.dll for 64-bit Windows, for the desktop app to
# play video with, along with everything its LGPL licence asks to go with it:
# the exact sources and this recipe.
#
# Runs inside the container described by the Dockerfile next to it, which
# provides the mingw-w64 cross-compiler. Build it from the repository root:
#
#   docker build --output build/mpv/out build/mpv
#
# The app loads this DLL into its own process, so it must never contain GPL
# code: that could require the whole app to be offered under the GPL. mpv is
# built with -Dgpl=false, and FFmpeg without --enable-gpl, --enable-version3
# or --enable-nonfree, which makes the result LGPL v2.1 or later. The build
# fails if either ends up configured otherwise. (The app's ffmpeg.exe is a
# separate GPL build, which is fine for a program run on its own.)
#
# The DLL contains, for playback only:
#   - mpv's player library, drawing through OpenGL or in software, with
#     sound through WASAPI
#   - FFmpeg's decoders and demuxers, and decoding on the GPU through
#     Direct3D 11. No encoders, muxers, network protocols or capture devices
#   - dav1d, an AV1 decoder, since FFmpeg has no software one of its own
#   - zlib, for MOV files with compressed headers and PNG-based codecs
#   - libplacebo and libass, which mpv requires, and the libraries libass
#     needs to draw text: FreeType, FriBidi and HarfBuzz
#
# Everything is linked statically into the one DLL, and threads use Windows'
# own API rather than a pthreads library.
#
# Writes to the folder given as the first argument (default /out):
#   mpv-<version>-<revision>-win64.zip   libmpv-2.dll, the licence texts and
#                                        BUILDINFO.txt
#   mpv-<version>-<revision>-source.tar  the source archive of each component
#                                        and this recipe
#   SHA256SUMS                           checksums of the two files above
#
# The pinned versions and checksums are in versions.sh.

set -euo pipefail

recipe=$(cd "$(dirname "$0")" && pwd)
# shellcheck source=versions.sh
source "$recipe/versions.sh"

out=${1:-/out}
work=/build
src=$work/src
logs=$work/logs
prefix=$work/prefix
host=x86_64-w64-mingw32
jobs=$(nproc)
name="mpv-${MPV_VERSION}-${BUILD_REVISION}"

mkdir -p "$src" "$logs" "$prefix" "$out"

# Only the libraries built here, never the container's own.
export PKG_CONFIG_LIBDIR="$prefix/lib/pkgconfig"
export PKG_CONFIG_PATH=

step() { printf '\n==> %s\n' "$*"; }

# Runs functions at the same time, each writing to a log of its own, which is
# shown if it fails.
together() {
    local task failed=0
    local -A pids=()
    for task in "$@"; do
        "$task" > "$logs/$task.log" 2>&1 &
        pids[$task]=$!
    done
    for task in "$@"; do
        if wait "${pids[$task]}"; then
            echo "$task: done"
        else
            echo "$task: failed" >&2
            tail -n 80 "$logs/$task.log" >&2
            failed=1
        fi
    done
    return $failed
}

# Downloads a source archive, fails unless it matches its pinned checksum,
# and unpacks it.
fetch() {
    local url=$1 sha256=$2 file
    file=$src/$(basename "$url")
    curl --fail --silent --show-error --location --retry 3 --output "$file" "$url"
    echo "$sha256  $file" | sha256sum --check --strict -
    tar -C "$src" -xf "$file"
}

# Fetches one commit of a repository, and packs it for the source package.
# The commit hash is its checksum.
clone() {
    local name=$1 repo=$2 commit=$3
    git init --quiet "$src/$name"
    git -C "$src/$name" fetch --quiet --depth 1 "$repo" "$commit"
    git -C "$src/$name" -c advice.detachedHead=false checkout --quiet FETCH_HEAD
    if [ "$(git -C "$src/$name" rev-parse HEAD)" != "$commit" ]; then
        echo "$name checked out at the wrong commit" >&2
        return 1
    fi
    git -C "$src/$name" archive --format=tar --prefix="$name/" HEAD | xz -T0 > "$src/$name.tar.xz"
}

get_ffmpeg() { fetch "$FFMPEG_URL" "$FFMPEG_SHA256"; }
get_dav1d() { fetch "$DAV1D_URL" "$DAV1D_SHA256"; }
get_zlib() { fetch "$ZLIB_URL" "$ZLIB_SHA256"; }
get_libass() { fetch "$LIBASS_URL" "$LIBASS_SHA256"; }
get_freetype() { fetch "$FREETYPE_URL" "$FREETYPE_SHA256"; }
get_fribidi() { fetch "$FRIBIDI_URL" "$FRIBIDI_SHA256"; }
get_harfbuzz() { fetch "$HARFBUZZ_URL" "$HARFBUZZ_SHA256"; }
get_mpv() { clone "mpv-${MPV_VERSION}" "$MPV_REPO" "$MPV_COMMIT"; }
get_libplacebo() { clone "libplacebo-${LIBPLACEBO_VERSION}" "$LIBPLACEBO_REPO" "$LIBPLACEBO_COMMIT"; }
get_vulkan_headers() { clone "vulkan-headers-${VULKAN_HEADERS_COMMIT}" "$VULKAN_HEADERS_REPO" "$VULKAN_HEADERS_COMMIT"; }

cat > "$work/mingw.ini" <<EOF
[binaries]
c = '${host}-gcc'
cpp = '${host}-g++'
ar = '${host}-ar'
nm = '${host}-nm'
strip = '${host}-strip'
windres = '${host}-windres'
dlltool = '${host}-dlltool'
pkg-config = 'pkg-config'
nasm = 'nasm'

[host_machine]
system = 'windows'
cpu_family = 'x86_64'
cpu = 'x86_64'
endian = 'little'
EOF

# Sets up, builds and installs a Meson project as a static library, with
# every optional feature off unless the options given turn it on.
meson_install() {
    local dir=$1
    shift
    meson setup "$dir/build" "$dir" --cross-file "$work/mingw.ini" \
        --prefix="$prefix" --libdir=lib --buildtype=release --default-library=static \
        --prefer-static --wrap-mode=nodownload --auto-features=disabled "$@"
    ninja -C "$dir/build" install
}

build_zlib() {
    cd "$src/zlib-${ZLIB_VERSION}"
    make -f win32/Makefile.gcc -j"$jobs" PREFIX="${host}-" libz.a
    make -f win32/Makefile.gcc PREFIX="${host}-" \
        BINARY_PATH="$prefix/bin" INCLUDE_PATH="$prefix/include" LIBRARY_PATH="$prefix/lib" install
}

build_dav1d() {
    meson_install "$src/dav1d-${DAV1D_VERSION}" -Denable_tools=false -Denable_tests=false -Denable_examples=false
}

# Without zlib, which it only needs for compressed bitmap fonts.
build_freetype() { meson_install "$src/freetype-${FREETYPE_VERSION}" -Dzlib=none -Dharfbuzz=disabled; }

build_fribidi() { meson_install "$src/fribidi-${FRIBIDI_VERSION}" -Dbin=false -Dtests=false -Ddocs=false; }

# Only the text shaping libass uses, without HarfBuzz's own drawing, font
# subsetting, tools and tests.
build_harfbuzz() {
    meson_install "$src/harfbuzz-${HARFBUZZ_VERSION}" -Dtests=disabled -Dutilities=disabled -Dsubset=disabled \
        -Draster=disabled -Dvector=disabled -Dgpu=disabled
}

# mpv draws through its own OpenGL code here, so libplacebo needs none of its
# GPU backends. It only needs the Vulkan headers to compile, and finds them
# where its own submodule would be.
build_libplacebo() {
    cp -r "$src/vulkan-headers-${VULKAN_HEADERS_COMMIT}/." "$src/libplacebo-${LIBPLACEBO_VERSION}/3rdparty/Vulkan-Headers/"
    meson_install "$src/libplacebo-${LIBPLACEBO_VERSION}" -Ddemos=false
}

# Finds fonts through DirectWrite, which is part of Windows.
build_libass() { meson_install "$src/libass-${LIBASS_VERSION}" -Ddirectwrite=enabled -Dasm=enabled; }

# The filters are the ones mpv uses by itself: converting formats, turning
# rotated video, deinterlacing and mixing sound channels.
build_ffmpeg() {
    cd "$src/ffmpeg-${FFMPEG_VERSION}"
    ./configure \
        --prefix="$prefix" \
        --enable-cross-compile --arch=x86_64 --target-os=mingw32 --cross-prefix="${host}-" \
        --pkg-config=pkg-config --pkg-config-flags=--static \
        --extra-cflags="-I$prefix/include" --extra-ldflags="-L$prefix/lib -static" \
        --enable-static --disable-shared \
        --disable-autodetect --enable-w32threads --enable-d3d11va \
        --enable-libdav1d --enable-zlib \
        --disable-programs --disable-doc --disable-debug --disable-network --disable-avdevice \
        --disable-encoders --disable-muxers --disable-filters \
        --enable-filter=aformat,anull,aresample,format,null,pan,scale,bwdif,yadif,hflip,vflip,rotate,transpose
    make -j"$jobs" install
}

# The player library without the mpv program. plain-gl is what lets an app
# draw the video in an OpenGL context of its own.
#
# mpv's own Direct3D code (d3d-hwaccel) doesn't link without its Direct3D 11
# output, which needs two shader compilers. Without it, mpv has FFmpeg set up
# GPU decoding instead, which works for the modes that copy each decoded
# frame back from the GPU (hwdec=auto-copy), the ones the app uses.
#
# The C++ runtime is for libplacebo and HarfBuzz, since mpv itself is C.
build_mpv() {
    meson_install "$src/mpv-${MPV_VERSION}" --default-library=shared \
        "-Dc_link_args=['-static', '-lstdc++']" -Dcpp_link_args=-static \
        -Dgpl=false -Dlibmpv=true -Dcplayer=false -Dbuild-date=false \
        -Dgl=enabled -Dplain-gl=enabled -Dwasapi=enabled \
        -Dwin32-threads=enabled -Dvector=enabled -Dzlib=enabled
}

step "Downloading sources"
together get_ffmpeg get_dav1d get_zlib get_libass get_freetype get_fribidi get_harfbuzz \
    get_mpv get_libplacebo get_vulkan_headers

step "Building the libraries"
together build_zlib build_dav1d build_freetype build_fribidi build_harfbuzz build_libplacebo
together build_libass build_ffmpeg

step "Building mpv"
together build_mpv

dll=$work/libmpv-2.dll
"${host}-strip" -o "$dll" "$prefix/bin/libmpv-2.dll"

step "Checking the licence"
ffmpeg_config=$src/ffmpeg-${FFMPEG_VERSION}/config.h
mpv_config=$src/mpv-${MPV_VERSION}/build/config.h
for setting in CONFIG_GPL CONFIG_VERSION3 CONFIG_NONFREE; do
    if ! grep -qx "#define $setting 0" "$ffmpeg_config"; then
        echo "FFmpeg is configured with $setting, so the DLL isn't LGPL v2.1 or later" >&2
        exit 1
    fi
done
if ! grep -qx '#define HAVE_GPL 0' "$mpv_config"; then
    echo "mpv is configured with its GPL parts, so the DLL isn't LGPL" >&2
    exit 1
fi
# Whatever mpv links has to be a library whose licence has been looked at.
expected="dav1d freetype2 fribidi harfbuzz libass libavcodec libavfilter libavformat libavutil libplacebo libswresample libswscale zlib"
installed=$(cd "$prefix/lib/pkgconfig" && ls | sed 's/\.pc$//' | grep -vE '^(harfbuzz-.*|mpv)$' | sort | xargs)
if [ "$installed" != "$expected" ]; then
    echo "The DLL's libraries changed. Check their licences." >&2
    echo "  expected: $expected" >&2
    echo "  found:    $installed" >&2
    exit 1
fi
sed -n 's/^#define FFMPEG_LICENSE "\(.*\)"$/FFmpeg: \1/p' "$ffmpeg_config"
echo "mpv: LGPL version 2.1 or later (-Dgpl=false)"

step "Checking the DLL"
# A static build should need only DLLs that ship with Windows. A MinGW
# runtime DLL here (libwinpthread, libgcc_s, libstdc++) would mean it doesn't
# load on its own.
dlls=$("${host}-objdump" -p "$dll" | awk '/DLL Name/ { print $3 }' | sort -uf)
echo "$dlls"
if echo "$dlls" | grep -qiE '^lib|winpthread|zlib1|dav1d'; then
    echo "The DLL depends on a DLL that doesn't ship with Windows" >&2
    exit 1
fi

step "Packaging"
package=$work/$name-win64
mkdir -p "$package"
cp "$dll" "$package/"
# The LGPL v2.1 covers the DLL as a whole. The other licences ask for their
# notices to go with every binary copy.
cp "$src/mpv-${MPV_VERSION}/LICENSE.LGPL" "$package/LICENSE.txt"
cp "$src/mpv-${MPV_VERSION}/Copyright" "$package/COPYRIGHT.mpv.txt"
cp "$src/dav1d-${DAV1D_VERSION}/COPYING" "$package/LICENSE.dav1d.txt"
cp "$src/libass-${LIBASS_VERSION}/COPYING" "$package/LICENSE.libass.txt"
cp "$src/freetype-${FREETYPE_VERSION}/docs/FTL.TXT" "$package/LICENSE.freetype.txt"
cp "$src/harfbuzz-${HARFBUZZ_VERSION}/COPYING" "$package/LICENSE.harfbuzz.txt"
cp "$src/zlib-${ZLIB_VERSION}/LICENSE" "$package/LICENSE.zlib.txt"
cp /usr/share/doc/mingw-w64-x86-64-dev/copyright "$package/LICENSE.mingw-w64.txt"

ffmpeg_configuration=$(sed -n 's/^#define FFMPEG_CONFIGURATION "\(.*\)"$/\1/p' "$ffmpeg_config")
mpv_configuration=$(sed -n 's/^#define CONFIGURATION "\(.*\)"$/\1/p' "$mpv_config")
{
    echo "libmpv ${MPV_VERSION}, build revision ${BUILD_REVISION}, for 64-bit Windows"
    echo
    echo "This build is free software, licensed under the GNU Lesser General Public"
    echo "License, version 2.1 or later (LICENSE.txt). You may replace libmpv-2.dll with a"
    echo "build of your own. Its complete source code, and the recipe that built it, are in"
    echo "${name}-source.tar, published alongside it."
    echo
    echo "Components:"
    component() { printf '  %-10s %-9s %-46s %s\n' "$@"; }
    component mpv "$MPV_VERSION" https://mpv.io "LGPL 2.1 or later as built"
    component FFmpeg "$FFMPEG_VERSION" https://ffmpeg.org "LGPL 2.1 or later as built"
    component libplacebo "$LIBPLACEBO_VERSION" https://code.videolan.org/videolan/libplacebo "LGPL 2.1 or later"
    component FriBidi "$FRIBIDI_VERSION" https://github.com/fribidi/fribidi "LGPL 2.1 or later"
    component libass "$LIBASS_VERSION" https://github.com/libass/libass "ISC"
    component FreeType "$FREETYPE_VERSION" https://freetype.org "FreeType License"
    component HarfBuzz "$HARFBUZZ_VERSION" https://github.com/harfbuzz/harfbuzz "MIT-style"
    component dav1d "$DAV1D_VERSION" https://code.videolan.org/videolan/dav1d "BSD 2-clause"
    component zlib "$ZLIB_VERSION" https://zlib.net "zlib licence"
    echo "  (mpv is commit ${MPV_COMMIT},"
    echo "  libplacebo ${LIBPLACEBO_COMMIT}.)"
    echo
    echo "It also contains parts of the compiler's own runtime libraries: MinGW-w64's"
    echo "(LICENSE.mingw-w64.txt) and GCC's, whose runtime library exception lets programs"
    echo "built with GCC include them under any licence."
    echo
    echo "FFmpeg configuration:"
    echo "  ${ffmpeg_configuration}"
    echo
    echo "mpv configuration:"
    echo "  ${mpv_configuration}"
    echo
    echo "Toolchain (Ubuntu packages):"
    dpkg-query --show --showformat='  ${Package} ${Version}\n' \
        gcc-mingw-w64-x86-64-win32 g++-mingw-w64-x86-64-win32 binutils-mingw-w64-x86-64 mingw-w64-x86-64-dev \
        nasm meson ninja-build
    echo
    echo "DLLs it loads (all part of Windows):"
    echo "$dlls" | sed 's/^/  /'
    echo
    echo "SHA-256:"
    (cd "$package" && sha256sum libmpv-2.dll | sed 's/^/  /')
} > "$package/BUILDINFO.txt"
cat "$package/BUILDINFO.txt"

(cd "$work" && zip -q -r -X "$out/$name-win64.zip" "$name-win64")

sources=$work/$name-source
mkdir -p "$sources/recipe"
cp "$src"/*.tar.xz "$sources/"
cp "$recipe/Dockerfile" "$recipe/build.sh" "$recipe/versions.sh" "$sources/recipe/"
tar -C "$work" -cf "$out/$name-source.tar" "$name-source"

(cd "$out" && sha256sum "$name-win64.zip" "$name-source.tar" > SHA256SUMS && cat SHA256SUMS)
ls -l "$dll" "$out"
