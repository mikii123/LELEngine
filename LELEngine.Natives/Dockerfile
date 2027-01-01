# The Linux and the macOS libraries, both built in one Linux image. From this folder:
#
#   docker build --platform linux/amd64 --target linux --output type=local,dest=<out>/linux-x64 .
#   docker build --platform linux/amd64 --target macos --output type=local,dest=<out>/osx-arm64 .
#
# Debian 11 has glibc 2.31, so the libraries load on any distribution of 2020 or later. The image is pinned by digest and
# its packages by the date of the Debian snapshot.

FROM debian@sha256:e5b6442dd2e9684cf5e87d8338b5968f3b348636fc0be6d7850a381e3731a2bd AS sources
RUN printf '%s\n' \
	'deb http://snapshot.debian.org/archive/debian/20260824T000000Z bullseye main' \
	'deb http://snapshot.debian.org/archive/debian-security/20260824T000000Z bullseye-security main' \
	'deb http://snapshot.debian.org/archive/debian/20260824T000000Z bullseye-updates main' > /etc/apt/sources.list \
 && printf 'Acquire::Check-Valid-Until "false";\nAcquire::Retries "5";\n' > /etc/apt/apt.conf.d/99snapshot \
 && apt-get update \
 && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends ca-certificates curl git python3 unzip xz-utils
COPY versions.env scripts/fetch.sh /natives/
RUN bash /natives/fetch.sh

FROM sources AS linux-build
RUN DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends gcc g++ libc6-dev pkg-config \
	libwayland-dev libxkbcommon-dev libx11-dev libxcursor-dev libxi-dev libxinerama-dev libxrandr-dev
COPY vma /natives/vma
COPY shaderc /natives/shaderc
COPY scripts/build-linux.sh /natives/
# --build-arg CMAKE_BUILD_PARALLEL_LEVEL=8 limits how many compilers run at once.
ARG CMAKE_BUILD_PARALLEL_LEVEL
RUN bash /natives/build-linux.sh

FROM sources AS macos-build
COPY vma /natives/vma
COPY scripts/build-macos.sh scripts/zig-toolchain.cmake /natives/
RUN bash /natives/build-macos.sh

FROM scratch AS linux
COPY --from=linux-build /out /

FROM scratch AS macos
COPY --from=macos-build /out /
