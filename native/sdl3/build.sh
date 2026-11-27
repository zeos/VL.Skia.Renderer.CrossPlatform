#!/usr/bin/env bash
# Builds libSDL3.so for Renderer (Cross-Platform) on Linux and copies it to runtimes/<rid>/native.
#
# Usage: ZIG=<path to zig 0.13> native/sdl3/build.sh <linux-x64|linux-arm64>
#
# Only what the renderer uses: video (X11, Wayland, KMS/DRM), EGL/OpenGL ES, events, mouse, keyboard, touch.
# No audio, joystick, haptics, sensors, camera, GPU API or 2D renderer. Built with Zig against glibc 2.28 (Debian 10,
# Ubuntu 20.04, Raspberry Pi OS bullseye and newer), from a Debian or Ubuntu host. SDL loads libX11, libwayland-*, libxkbcommon,
# libdecor, libdrm, libgbm and libEGL at run time (dlopen), so they are not link dependencies: the build only needs
# their headers. Those come from Ubuntu 24.04's -dev packages (apt-get download from the signed archive, extracted into
# a folder next to this script, no root and nothing installed); the same headers serve both architectures. The host
# must be Debian or Ubuntu (apt-get, dpkg) on x86_64 or arm64; it may build for either architecture.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
rid="${1:?usage: native/sdl3/build.sh <linux-x64|linux-arm64>}"
zig="${ZIG:?set ZIG to the zig executable (0.13)}"
# shellcheck source=VERSION
source "$here/VERSION"

case "$rid" in
    linux-x64)   arch=x86_64 ;;
    linux-arm64) arch=aarch64 ;;
    *) echo "Unsupported runtime identifier: $rid" >&2; exit 1 ;;
esac

# The host's packages (their tools run here): their libraries and pkg-config files are under the host's triplet
for tool in apt-get dpkg dpkg-deb cmake objdump; do
    command -v "$tool" >/dev/null || { echo "$tool not found: build on Debian or Ubuntu with cmake and binutils" >&2; exit 1; }
done
case "$(dpkg --print-architecture)" in
    amd64) host=x86_64-linux-gnu ;;
    arm64) host=aarch64-linux-gnu ;;
    *) echo "Unsupported host architecture $(dpkg --print-architecture): amd64 or arm64" >&2; exit 1 ;;
esac

# Headers (and pkg-config files, wayland-scanner, pkgconf) from the host's Ubuntu 24.04 packages; the runtime packages
# only for their file names (SDL records each library's soname for dlopen)
sysroot="$here/.sysroot"
if [ ! -f "$sysroot/.done" ]; then
    rm -rf "$sysroot" "$here/.debs"
    mkdir -p "$sysroot" "$here/.debs"
    (cd "$here/.debs" && apt-get download \
        libx11-dev x11proto-dev libxext-dev libxrandr-dev libxrender-dev libxcursor-dev libxi-dev libxfixes-dev \
        libxss-dev libxcb1-dev libxau-dev libxdmcp-dev libwayland-dev libwayland-bin wayland-protocols \
        libxkbcommon-dev libegl-dev libgles-dev libgl-dev libglx-dev libdrm-dev libgbm-dev libdecor-0-dev \
        libffi-dev pkgconf pkgconf-bin libpkgconf3         libx11-6 libxext6 libxrandr2 libxrender1 libxcursor1 libxi6 libxfixes3 libxss1 libwayland-client0         libwayland-cursor0 libwayland-egl1 libxkbcommon0 libdecor-0-0 libegl1 libgles2 libdrm2 libgbm1 libffi8)
    for deb in "$here"/.debs/*.deb; do dpkg-deb -x "$deb" "$sysroot"; done
    touch "$sysroot/.done"
fi
export PATH="$sysroot/usr/bin:$PATH"
export LD_LIBRARY_PATH="$sysroot/usr/lib/$host${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
export PKG_CONFIG="$sysroot/usr/bin/pkgconf"
export PKG_CONFIG_SYSROOT_DIR="$sysroot"
export PKG_CONFIG_LIBDIR="$sysroot/usr/lib/$host/pkgconfig:$sysroot/usr/share/pkgconfig"

# The pinned SDL release
src="$here/.src/$SDL_COMMIT"
if [ ! -f "$src/include/SDL3/SDL.h" ]; then
    rm -rf "$src"
    git init -q "$src"
    git -C "$src" remote add origin "$SDL_REPO"
    git -C "$src" fetch -q --depth 1 origin "$SDL_COMMIT"
    git -C "$src" checkout -q FETCH_HEAD
fi

# SDL is written against its own copy of the core Wayland protocol (wayland-protocols/wayland.xml, newer than Ubuntu
# 24.04's libwayland-dev): the core protocol header comes from that copy
wayland-scanner client-header "$src/wayland-protocols/wayland.xml" "$sysroot/usr/include/wayland-client-protocol.h"

# Zig as the compiler, against glibc 2.28: no debug info, stripped, folders mapped to neutral names. Zig must sit in a
# folder without a user name (/opt/zig, /tmp/zig), it ends up in no binary but keeps the build folders clean.
build="$here/.build/$rid"
mkdir -p "$build"
printf '#!/bin/sh\nexec "%s" cc -target %s-linux-gnu.2.28 -g0 -s -ffile-prefix-map="%s"=src -ffile-prefix-map="%s"=build -ffile-prefix-map="%s"=zig -isystem "%s" -isystem "%s" "$@"\n' \
    "$zig" "$arch" "$src" "$build" "$(dirname "$zig")" "$sysroot/usr/include" "$sysroot/usr/include/$host" > "$build/zig-cc"
chmod +x "$build/zig-cc"

cmake -S "$src" -B "$build" -G "Unix Makefiles" \
    -DCMAKE_BUILD_TYPE=Release -DCMAKE_SYSTEM_NAME=Linux -DCMAKE_SYSTEM_PROCESSOR="$arch" \
    -DCMAKE_C_COMPILER="$build/zig-cc" -DCMAKE_FIND_ROOT_PATH="$sysroot" \
    -DCMAKE_FIND_ROOT_PATH_MODE_PROGRAM=NEVER -DCMAKE_FIND_ROOT_PATH_MODE_LIBRARY=ONLY -DCMAKE_FIND_ROOT_PATH_MODE_INCLUDE=ONLY \
    -DCMAKE_LIBRARY_PATH="$sysroot/usr/lib/$host" \
    -DSDL_SHARED=ON -DSDL_STATIC=OFF -DSDL_TEST_LIBRARY=OFF -DSDL_TESTS=OFF -DSDL_EXAMPLES=OFF -DSDL_INSTALL=OFF \
    -DSDL_AUDIO=OFF -DSDL_JOYSTICK=OFF -DSDL_HAPTIC=OFF -DSDL_HIDAPI=OFF -DSDL_SENSOR=OFF -DSDL_CAMERA=OFF \
    -DSDL_GPU=OFF -DSDL_RENDER=OFF -DSDL_VULKAN=OFF -DSDL_DIALOG=OFF -DSDL_LIBUDEV=OFF -DSDL_DBUS=OFF -DSDL_IBUS=OFF \
    -DSDL_FCITX=OFF -DSDL_PIPEWIRE=OFF -DSDL_PULSEAUDIO=OFF -DSDL_ALSA=OFF -DSDL_JACK=OFF -DSDL_SNDIO=OFF \
    -DSDL_LIBURING=OFF -DSDL_OPENGL=ON -DSDL_OPENGLES=ON \
    -DSDL_X11=ON -DSDL_X11_SHARED=ON -DSDL_X11_XTEST=OFF -DSDL_WAYLAND=ON -DSDL_WAYLAND_SHARED=ON -DSDL_WAYLAND_LIBDECOR=ON \
    -DSDL_WAYLAND_LIBDECOR_SHARED=ON -DSDL_KMSDRM=ON -DSDL_KMSDRM_SHARED=ON -DSDL_DEPS_SHARED=ON
cmake --build "$build" --parallel

# The video drivers and EGL the renderer needs must be in (a missing -dev header turns one off silently): checked before
# the library is copied
config="$(find "$build" -name SDL_build_config.h -path '*include-config-release*' | head -1)"
missing=""
for define in SDL_VIDEO_DRIVER_X11 SDL_VIDEO_DRIVER_WAYLAND SDL_VIDEO_DRIVER_KMSDRM SDL_VIDEO_DRIVER_OFFSCREEN SDL_VIDEO_OPENGL_EGL; do
    grep -q "^#define $define 1" "$config" || missing="$missing $define"
done
if [ -n "$missing" ]; then
    echo "libSDL3.so is built without:$missing (see $config)" >&2
    exit 1
fi

out="$root/runtimes/$rid/native"
mkdir -p "$out"
cp -L "$build/libSDL3.so.0" "$out/libSDL3.so"

glibc="$(objdump -T "$out/libSDL3.so" | grep -o 'GLIBC_[0-9.]*' | sort -uV | tail -1)"
if [ "$(printf '%s\nGLIBC_2.28\n' "$glibc" | sort -V | tail -1)" != "GLIBC_2.28" ]; then
    echo "libSDL3.so needs $glibc, more than the glibc 2.28 target" >&2
    exit 1
fi
echo "Built $out/libSDL3.so (SDL $SDL_TAG, ${SDL_COMMIT:0:7}), requires $glibc"
echo "Needed: $(objdump -p "$out/libSDL3.so" | awk '/NEEDED/ {print $2}' | paste -sd ' ' -)"
echo "Video drivers: X11, Wayland, KMS/DRM, offscreen; EGL"
