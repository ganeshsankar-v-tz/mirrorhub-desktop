#!/usr/bin/env bash
#
# Fetches the bundled binaries for macOS and Linux — the Unix counterpart of
# setup-scrcpy.ps1.
#
#   ./setup-scrcpy.sh              # for this machine
#   ./setup-scrcpy.sh linux-x64    # for a specific runtime identifier
#
# What it takes from the scrcpy release, and what it does not:
#
#   scrcpy-server   the only thing that runs on the device. Architecture- and
#                   OS-independent — the same file on every host.
#   adb             bundled rather than left to the distribution, so a machine
#                   without android-tools installed still works out of the box.
#   scrcpy          NOT taken. We launch scrcpy-server directly and render the
#                   stream ourselves, so the desktop binary is dead weight.
#
# FFmpeg is not here either, and unlike scrcpy that is a gap rather than a
# choice. The Windows release bundles avcodec/avutil/avformat as DLLs, which is
# where the Windows build gets them; the Linux and macOS releases ship a single
# statically linked scrcpy with no shared libraries to take. See
# packaging/README.md.

set -euo pipefail

# Keep in lockstep with MirrorHub.Streaming.Protocol.ScrcpyProtocol.ServerVersion.
# The server compares the version the client sends against its own build and
# refuses to start on a mismatch, so a different release here breaks streaming
# while the app still launches.
VERSION="v4.1"

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

# ------------------------------------------------------------------ which RID
detect_rid() {
    local os arch
    case "$(uname -s)" in
        Darwin) os="osx" ;;
        Linux)  os="linux" ;;
        *) echo "Unsupported host: $(uname -s). Use setup-scrcpy.ps1 on Windows." >&2; exit 1 ;;
    esac

    case "$(uname -m)" in
        arm64|aarch64) arch="arm64" ;;
        x86_64|amd64)  arch="x64" ;;
        *) echo "Unsupported architecture: $(uname -m)" >&2; exit 1 ;;
    esac

    echo "$os-$arch"
}

RID="${1:-$(detect_rid)}"

# The scrcpy release asset for each RID. Named by the platform's own
# conventions rather than .NET's, which is why this is a table and not string
# surgery.
case "$RID" in
    linux-x64)  asset="scrcpy-linux-x86_64-$VERSION.tar.gz" ;;
    osx-arm64)  asset="scrcpy-macos-aarch64-$VERSION.tar.gz" ;;
    osx-x64)    asset="scrcpy-macos-x86_64-$VERSION.tar.gz" ;;
    *) echo "No scrcpy release for runtime identifier '$RID'." >&2; exit 1 ;;
esac

target="$script_dir/MirrorHub.App/Resources/scrcpy/$RID"
base="https://github.com/Genymobile/scrcpy/releases/download/$VERSION"

echo "Runtime identifier: $RID"
echo "Target:             $target"

mkdir -p "$target"

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

# ------------------------------------------------------------------ download
echo "Downloading $asset …"
curl -fsSL -o "$tmp/$asset" "$base/$asset"

# Checked rather than trusted. This is a binary that will be run on the
# developer's machine and then shipped inside a package, fetched over a
# redirect chain; the release publishes sums, so there is no reason not to.
echo "Verifying checksum …"
curl -fsSL -o "$tmp/SHA256SUMS.txt" "$base/SHA256SUMS.txt"

expected="$(awk -v name="$asset" '$2 == name || $2 == "*" name { print $1 }' "$tmp/SHA256SUMS.txt" | head -1)"
if [ -z "$expected" ]; then
    echo "  $asset is not listed in SHA256SUMS.txt — refusing to continue." >&2
    exit 1
fi

if command -v sha256sum >/dev/null 2>&1; then
    actual="$(sha256sum "$tmp/$asset" | awk '{print $1}')"
else
    actual="$(shasum -a 256 "$tmp/$asset" | awk '{print $1}')"
fi

if [ "$expected" != "$actual" ]; then
    echo "  Checksum mismatch for $asset." >&2
    echo "    expected $expected" >&2
    echo "    actual   $actual" >&2
    exit 1
fi
echo "  OK"

# ------------------------------------------------------------------ extract
tar -xzf "$tmp/$asset" -C "$tmp"
inner="$(find "$tmp" -mindepth 1 -maxdepth 1 -type d | head -1)"

for file in scrcpy-server adb; do
    if [ ! -f "$inner/$file" ]; then
        echo "  $file is missing from the release archive." >&2
        exit 1
    fi
    cp -f "$inner/$file" "$target/$file"
done

# A binary out of a tar keeps its mode, but out of a zip it does not, and the
# failure when it has lost the bit reads like a missing file rather than a
# permissions problem. Set it either way.
chmod +x "$target/adb"

echo
echo "In place:"
ls -la "$target"

# ------------------------------------------------------------------ FFmpeg
# Said plainly rather than left for the app to discover. MirrorHub decodes the
# stream itself, so without these it lists devices, connects, and shows
# nothing — the first-run check reports it, but a developer who has just run
# this script deserves to hear it here.
missing_ffmpeg=0
for lib in libavcodec libavutil libavformat; do
    if ! ls "$target/$lib".* >/dev/null 2>&1; then
        missing_ffmpeg=1
    fi
done

if [ "$missing_ffmpeg" = "1" ]; then
    cat <<'EOF'

FFmpeg is not bundled yet for this platform.

The scrcpy Unix releases ship a single statically linked binary, so unlike the
Windows release there are no shared libraries to take from them. MirrorHub
decodes the video stream itself and cannot mirror without them.

Required, matching the majors the Windows bundle already carries:

  libavcodec   62      decode
  libavutil    60      decode
  libavformat  62      remux a recording into MP4

On macOS there is no source for these yet: BtbN builds Linux and Windows only,
and Homebrew's ffmpeg is --enable-gpl and cannot be bundled.

libswscale is not needed — the YUV to BGRA conversion is managed code.

See packaging/README.md.
EOF
fi
