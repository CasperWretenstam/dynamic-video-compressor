# The pinned inputs of the libmpv build (build.sh sources this file).
#
# To update a component, change its version and checksum (or commit)
# together. Take the checksum from the publisher (GitHub shows one for each
# release file, dav1d has a .sha256 file) or compute it from a download whose
# signature has been checked (FFmpeg's .asc and FreeType's .sig files). Then
# bump BUILD_REVISION back to 1 for a new mpv version, or up by one for any
# other change, so every published build has its own name.

# mpv and libplacebo publish no source archives of their own, only the ones
# GitHub and GitLab generate, whose checksums can change. They're cloned at
# the release's commit instead.
MPV_VERSION=0.42.0
MPV_REPO=https://github.com/mpv-player/mpv.git
MPV_COMMIT=b0841e8c4d156b8403dc1876c4cbd9011eb583f3

LIBPLACEBO_VERSION=7.387.0
LIBPLACEBO_REPO=https://code.videolan.org/videolan/libplacebo.git
LIBPLACEBO_COMMIT=275f7dea27924cdd34ab2e6c20e448b6bc4fab65

# libplacebo doesn't compile without these headers, even with Vulkan off. The
# commit is the one its 3rdparty/Vulkan-Headers submodule points at, so it
# changes along with libplacebo.
VULKAN_HEADERS_REPO=https://github.com/KhronosGroup/Vulkan-Headers.git
VULKAN_HEADERS_COMMIT=74d8a6cb930c68ef617b202c3ff3c59d919e086b

FFMPEG_VERSION=8.1.4
FFMPEG_URL="https://ffmpeg.org/releases/ffmpeg-${FFMPEG_VERSION}.tar.xz"
FFMPEG_SHA256=8155bdaf6640bfcec206d543a152832d1737a225eb64edf7d9e4f912f0f04bac

DAV1D_VERSION=1.5.5
DAV1D_URL="https://downloads.videolan.org/pub/videolan/dav1d/${DAV1D_VERSION}/dav1d-${DAV1D_VERSION}.tar.xz"
DAV1D_SHA256=ca96b1d0ba3f01f55de7231d775892b64994ba061aaeeaaa4f662a390b3abf9e

ZLIB_VERSION=1.3.2
ZLIB_URL="https://github.com/madler/zlib/releases/download/v${ZLIB_VERSION}/zlib-${ZLIB_VERSION}.tar.xz"
ZLIB_SHA256=d7a0654783a4da529d1bb793b7ad9c3318020af77667bcae35f95d0e42a792f3

LIBASS_VERSION=0.17.5
LIBASS_URL="https://github.com/libass/libass/releases/download/${LIBASS_VERSION}/libass-${LIBASS_VERSION}.tar.xz"
LIBASS_SHA256=2dca25c0e0c837ddf00b52011b3f82cac1e4ddd3ad018227806b0c2288864acc

FREETYPE_VERSION=2.15.0
FREETYPE_URL="https://download.savannah.gnu.org/releases/freetype/freetype-${FREETYPE_VERSION}.tar.xz"
FREETYPE_SHA256=93cd47eb719c325107f2d3cf087d06299e944c3b48a40b55537302304dea1dd5

FRIBIDI_VERSION=1.0.18
FRIBIDI_URL="https://github.com/fribidi/fribidi/releases/download/v${FRIBIDI_VERSION}/fribidi-${FRIBIDI_VERSION}.tar.xz"
FRIBIDI_SHA256=1de5e8073d035388b71d0b2d452b1da1f8caeea8a7702997b401fe1b6250727f

HARFBUZZ_VERSION=15.2.0
HARFBUZZ_URL="https://github.com/harfbuzz/harfbuzz/releases/download/${HARFBUZZ_VERSION}/harfbuzz-${HARFBUZZ_VERSION}.tar.xz"
HARFBUZZ_SHA256=e2ec49090744383cdbe7df808c1cedaafba06a97be8dc4211fe546ba585f12cb

BUILD_REVISION=1
