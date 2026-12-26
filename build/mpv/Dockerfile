# The container the desktop app's libmpv is built in: Ubuntu 26.04 with the
# mingw-w64 cross-compiler for 64-bit Windows. See build.sh for what it
# builds. From the repository root:
#
#   docker build --output build/mpv/out build/mpv
#
# The base image is pinned by digest, so the same recipe always starts from
# the same system. The packages come from Ubuntu's archive at build time;
# their exact versions are recorded in the build's BUILDINFO.txt.

FROM ubuntu:26.04@sha256:a8417def3fc37c2d8cf513fe69ef871d415a45a27847779fae461c5047710edd AS build

# The "win32" variant of the cross-compilers uses Windows' own threads, so
# nothing needs the winpthreads DLL. The Linux gcc builds the small helper
# tools FFmpeg runs during its own build, and libplacebo generates some of
# its code with Jinja.
RUN apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get install --yes --no-install-recommends \
        ca-certificates curl git xz-utils zip make pkg-config python3 python3-jinja2 \
        gcc libc6-dev nasm meson ninja-build \
        gcc-mingw-w64-x86-64-win32 g++-mingw-w64-x86-64-win32 \
        binutils-mingw-w64-x86-64 mingw-w64-x86-64-dev \
    && rm -rf /var/lib/apt/lists/*

COPY Dockerfile build.sh versions.sh /recipe/
RUN bash /recipe/build.sh /out

# Only the build's results leave the container.
FROM scratch AS export
COPY --from=build /out/ /
