# The pinned inputs of the ffmpeg build (build.sh sources this file).
#
# To update a component, change its version and checksum together. Take the
# checksum from the publisher (dav1d's .sha256 file) or compute it from a
# download whose signature has been checked (FFmpeg's and zlib's .asc files).
# Then bump BUILD_REVISION back to 1 for a new FFmpeg version, or up by one
# for any other change, so every published build has its own name.

FFMPEG_VERSION=8.1.3
FFMPEG_URL="https://ffmpeg.org/releases/ffmpeg-${FFMPEG_VERSION}.tar.xz"
FFMPEG_SHA256=7138d28c96d9d3e3af4ee3d8cad72741f8ffb40da90c1112235dea3ecd3178a3

# x264 has no numbered releases: its stable branch is the release channel,
# so the build pins a commit on it. Cloned rather than downloaded, since
# x264's own version string (e.g. "core 165 r3223") is worked out from the
# git history.
X264_REPO=https://code.videolan.org/videolan/x264.git
X264_COMMIT=b35605ace3ddf7c1a5d67a2eb553f034aef41d55

DAV1D_VERSION=1.5.5
DAV1D_URL="https://downloads.videolan.org/pub/videolan/dav1d/${DAV1D_VERSION}/dav1d-${DAV1D_VERSION}.tar.xz"
DAV1D_SHA256=ca96b1d0ba3f01f55de7231d775892b64994ba061aaeeaaa4f662a390b3abf9e

ZLIB_VERSION=1.3.2
ZLIB_URL="https://github.com/madler/zlib/releases/download/v${ZLIB_VERSION}/zlib-${ZLIB_VERSION}.tar.xz"
ZLIB_SHA256=d7a0654783a4da529d1bb793b7ad9c3318020af77667bcae35f95d0e42a792f3

BUILD_REVISION=1
