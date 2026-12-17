#!/usr/bin/env bash
#
# Fetches the FFmpeg shared libraries MirrorHub decodes and remuxes with.
#
#   ./fetch-ffmpeg.sh              # for this machine
#   ./fetch-ffmpeg.sh linux-x64    # for a specific runtime identifier
#
# Separate from setup-scrcpy.sh because it comes from somewhere else and for a
# different reason. The Windows build gets these from the scrcpy release, which
# bundles them as DLLs; the scrcpy Unix releases ship one statically linked
# binary and no shared libraries at all, so on macOS and Linux they have to be
# sourced independently. Nor can the distributions supply them — Ubuntu 24.04
# is on FFmpeg 6 and Debian 13 on 7, where FFmpeg.AutoGen 8.1.0 binds 8.
#
# LGPL, deliberately, and checked rather than assumed. The build's own
# configure line carries no --enable-gpl and explicitly --disable-libx264, so
# linking against it dynamically puts no source-disclosure obligation on
# MirrorHub. The readily available "full" FFmpeg packages are --enable-gpl and
# would; see packaging/README.md.

set -euo pipefail

# Pinned to a retained month-end release rather than "latest", whose assets are replaced in
# place. A build that changes underneath us changes which codecs exist, and
# would do it silently.
FFMPEG_RELEASE="autobuild-2026-11-30-12-45"
FFMPEG_VERSION="n8.1.3-1018-g945159fc5b"

# Only what is actually loaded. The full build is seven libraries and about
# 170 MB; avfilter, avdevice and swscale are not used — the YUV to BGRA
# conversion is managed code in PixelConversion.cs. swresample is here because
# libavcodec links against it, not because audio is forwarded.
LIBS=(libavutil libswresample libavcodec libavformat)

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

detect_rid() {
    local os arch
    case "$(uname -s)" in
        Darwin) os="osx" ;;
        Linux)  os="linux" ;;
        *) echo "Unsupported host: $(uname -s). On Windows these come from setup-scrcpy.ps1." >&2; exit 1 ;;
    esac
    case "$(uname -m)" in
        arm64|aarch64) arch="arm64" ;;
        x86_64|amd64)  arch="x64" ;;
        *) echo "Unsupported architecture: $(uname -m)" >&2; exit 1 ;;
    esac
    echo "$os-$arch"
}

RID="${1:-$(detect_rid)}"

case "$RID" in
    linux-x64)   asset="ffmpeg-$FFMPEG_VERSION-linux64-lgpl-shared-8.1.tar.xz" ;;
    linux-arm64) asset="ffmpeg-$FFMPEG_VERSION-linuxarm64-lgpl-shared-8.1.tar.xz" ;;
    osx-*)
        cat >&2 <<'EOF'
No macOS build is available from this source.

BtbN/FFmpeg-Builds covers Linux and Windows only. macOS needs either a build
of its own or another supplier, and whichever it is has to be LGPL — Homebrew's
ffmpeg is --enable-gpl and cannot be bundled.

See packaging/README.md.
EOF
        exit 1
        ;;
    *) echo "Unsupported runtime identifier '$RID'." >&2; exit 1 ;;
esac

# The loader resolves a library's own dependencies by SONAME through the
# standard search paths, which will not include ours. libavformat needs
# libavcodec, libavcodec needs libavutil, and without an rpath they would be
# found in /usr/lib if a different major happens to be installed there, or not
# at all. $ORIGIN makes each one look next to itself first.
if ! command -v patchelf >/dev/null 2>&1; then
    cat >&2 <<'EOF'
patchelf is required and was not found.

  Debian/Ubuntu   sudo apt-get install patchelf
  Fedora          sudo dnf install patchelf
  Arch            sudo pacman -S patchelf

It sets $ORIGIN as the runtime search path on the libraries, so they find each
other next to the application rather than resolving against whatever FFmpeg the
system happens to have.
EOF
    exit 1
fi

target="$script_dir/MirrorHub.App/Resources/scrcpy/$RID"
base="https://github.com/BtbN/FFmpeg-Builds/releases/download/$FFMPEG_RELEASE"

echo "Runtime identifier: $RID"
echo "FFmpeg:             $FFMPEG_VERSION (LGPL, shared)"
echo "Target:             $target"

mkdir -p "$target"

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

echo "Downloading $asset …"
curl -fsSL -o "$tmp/$asset" "$base/$asset"

echo "Verifying checksum …"
curl -fsSL -o "$tmp/checksums.sha256" "$base/checksums.sha256"

expected="$(awk -v name="$asset" '$2 == name || $2 == "*" name { print $1 }' "$tmp/checksums.sha256" | head -1)"
if [ -z "$expected" ]; then
    echo "  $asset is not listed in checksums.sha256 — refusing to continue." >&2
    exit 1
fi

actual="$(sha256sum "$tmp/$asset" | awk '{print $1}')"
if [ "$expected" != "$actual" ]; then
    echo "  Checksum mismatch for $asset." >&2
    echo "    expected $expected" >&2
    echo "    actual   $actual" >&2
    exit 1
fi
echo "  OK"

tar -xJf "$tmp/$asset" -C "$tmp"
libdir="$(find "$tmp" -mindepth 2 -maxdepth 2 -type d -name lib | head -1)"
if [ -z "$libdir" ]; then
    echo "  The archive has no lib/ directory." >&2
    exit 1
fi

# ------------------------------------------------------------------ install
# The archive ships libavcodec.so.62 as a symlink to libavcodec.so.62.28.103.
# What goes into the package is the real file under the SONAME, so there is no
# symlink for a packaging step to flatten and no unversioned name to be
# confused for a development symlink.
for lib in "${LIBS[@]}"; do
    soname_link="$(find "$libdir" -maxdepth 1 -name "$lib.so.[0-9]*" -type l | head -1)"
    if [ -z "$soname_link" ]; then
        echo "  $lib is missing from the archive." >&2
        exit 1
    fi

    soname="$(basename "$soname_link")"
    real="$libdir/$(readlink "$soname_link")"

    cp -f "$real" "$target/$soname"
    chmod 0644 "$target/$soname"
    patchelf --set-rpath '$ORIGIN' "$target/$soname"
done

# The licence travels with the binaries. LGPL v3 in this build — the
# --enable-version3 in its configure line — so the text has to be shipped
# alongside them, and a user has to be able to tell which files it covers.
for candidate in "$tmp"/*/LICENSE.txt "$tmp"/*/LICENSE; do
    [ -f "$candidate" ] && cp -f "$candidate" "$target/FFMPEG-LICENSE.txt" && break
done

echo
echo "In place:"
ls -la "$target" | grep -E "libav|libsw|FFMPEG" || true

echo
echo "Runtime search path:"
for lib in "${LIBS[@]}"; do
    file="$(find "$target" -maxdepth 1 -name "$lib.so.[0-9]*" | head -1)"
    [ -n "$file" ] && echo "  $(basename "$file"): $(patchelf --print-rpath "$file")"
done
