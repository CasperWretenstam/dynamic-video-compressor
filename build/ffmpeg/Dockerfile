# The container the desktop app's ffmpeg is built in: Ubuntu 24.04 with the
# mingw-w64 cross-compiler for 64-bit Windows. See build.sh for what it
# builds. From the repository root:
#
#   docker build --output build/ffmpeg/out build/ffmpeg
#
# The base image is pinned by digest, so the same recipe always starts from
# the same system. The packages come from Ubuntu's archive at build time;
# their exact versions are recorded in the build's BUILDINFO.txt.

FROM ubuntu:24.04@sha256:562111b88caa79c71391c0c4d3c2114a7d5c35915c20561fd893cb1e07929e6b AS build

# The "win32" variant of the cross-compiler uses Windows' own threads, so
# nothing needs the winpthreads DLL. The Linux gcc builds the small helper
# tools FFmpeg runs during its own build.
RUN apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get install --yes --no-install-recommends \
        ca-certificates curl git xz-utils zip make pkg-config python3 \
        gcc libc6-dev nasm meson ninja-build \
        gcc-mingw-w64-x86-64-win32 binutils-mingw-w64-x86-64 mingw-w64-x86-64-dev \
    && rm -rf /var/lib/apt/lists/*

COPY Dockerfile build.sh versions.sh /recipe/
RUN bash /recipe/build.sh /out

# Only the build's results leave the container.
FROM scratch AS export
COPY --from=build /out/ /
