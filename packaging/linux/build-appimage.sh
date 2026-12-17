#!/usr/bin/env bash
#
# Builds a MirrorHub AppImage.
#
#   ./packaging/linux/build-appimage.sh --version 0.2.0
#
# Produces dist/MirrorHub-<version>-x86_64.AppImage.
#
# The .deb is the better package where it can be installed: it pulls in
# Debian's Android udev rules and ships one of its own, which is the difference
# between "plug the phone in" and an afternoon lost to a device that is listed
# and silently refuses to work. An AppImage can do neither — it is one file
# that is never installed and has no hooks — so it is for the case the .deb
# cannot serve: a distribution that is not Debian, or a machine where the user
# has no root.
#
# MirrorHub already handles the consequence. The first-run check detects the
# "device seen but not permitted" state and prints the exact commands, which on
# this route is the only way the user will ever be told.

set -euo pipefail

VERSION=""
RID="linux-x64"

while [ $# -gt 0 ]; do
    case "$1" in
        --version)     VERSION="$2"; shift 2 ;;
        --rid)         RID="$2"; shift 2 ;;
        *) echo "Unknown argument: $1" >&2; exit 1 ;;
    esac
done

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$root"

[ -n "$VERSION" ] || { echo "--version is required." >&2; exit 1; }

case "$RID" in
    linux-x64)   ARCH="x86_64" ;;
    linux-arm64) ARCH="aarch64" ;;
    *) echo "Unsupported runtime identifier '$RID'." >&2; exit 1 ;;
esac

echo "MirrorHub $VERSION → $RID / $ARCH"

appdir="$root/dist/AppDir"
rm -rf "$appdir"
mkdir -p "$appdir/usr/bin" "$appdir/usr/share/applications" \
         "$appdir/usr/share/icons/hicolor/256x256/apps"

# ------------------------------------------------------------------ publish
echo "Publishing …"
dotnet publish MirrorHub.UI.Avalonia/MirrorHub.UI.Avalonia.csproj \
    -c Release \
    -r "$RID" \
    --self-contained true \
    -p:Version="$VERSION" \
    -p:PublishSingleFile=false \
    -p:DebugType=none \
    -o "$appdir/usr/bin" \
    --nologo

# ------------------------------------------------------------------ bundled binaries
bundled="$root/MirrorHub.App/Resources/scrcpy/$RID"
if [ -d "$bundled" ]; then
    mkdir -p "$appdir/usr/bin/Resources/scrcpy/$RID"
    cp -f "$bundled"/* "$appdir/usr/bin/Resources/scrcpy/$RID/"
    chmod +x "$appdir/usr/bin/Resources/scrcpy/$RID/adb" 2>/dev/null || true
fi

missing=""
[ -f "$appdir/usr/bin/Resources/scrcpy/$RID/scrcpy-server" ] || missing="$missing scrcpy-server"
ls "$appdir/usr/bin/Resources/scrcpy/$RID"/libavcodec.* >/dev/null 2>&1 || missing="$missing libavcodec"

if [ -n "$missing" ] && [ "${MIRRORHUB_ALLOW_INCOMPLETE:-}" != "1" ]; then
    echo >&2
    echo "Refusing to package: missing$missing" >&2
    echo "Run ./setup-scrcpy.sh $RID and ./fetch-ffmpeg.sh $RID first." >&2
    exit 1
fi

chmod +x "$appdir/usr/bin/MirrorHub.UI.Avalonia"

# ------------------------------------------------------------------ AppDir metadata
# The desktop entry and icon have to be at the AppDir root as well as in
# usr/share — appimagetool reads them from the root, and desktop environments
# that install the AppImage read them from usr/share. Both, rather than one and
# a symlink, because some tooling follows links out of the AppDir and some does
# not.
cp -f packaging/linux/mirrorhub.desktop "$appdir/usr/share/applications/mirrorhub.desktop"
cp -f packaging/linux/mirrorhub.desktop "$appdir/mirrorhub.desktop"

if command -v icotool >/dev/null 2>&1 && [ -f MirrorHub.App/Resources/mirrorhub.ico ]; then
    icotool -x -w 256 -o "$appdir/usr/share/icons/hicolor/256x256/apps" \
        MirrorHub.App/Resources/mirrorhub.ico 2>/dev/null || true
    extracted="$(find "$appdir/usr/share/icons/hicolor/256x256/apps" -name '*.png' | head -1)"
    if [ -n "$extracted" ]; then
        mv -f "$extracted" "$appdir/usr/share/icons/hicolor/256x256/apps/mirrorhub.png"
        cp -f "$appdir/usr/share/icons/hicolor/256x256/apps/mirrorhub.png" "$appdir/mirrorhub.png"
    fi
fi

# appimagetool refuses an AppDir with no icon at its root, so an empty one is
# better than a failed build over artwork.
[ -f "$appdir/mirrorhub.png" ] || printf '' > "$appdir/mirrorhub.png"

# ------------------------------------------------------------------ AppRun
# exec, not a subshell: the AppImage runtime signals this process, and a
# wrapper that forked would leave the real application unreachable by anything
# trying to close it.
cat > "$appdir/AppRun" <<'EOF'
#!/bin/sh
HERE="$(dirname "$(readlink -f "$0")")"

# The bundled FFmpeg carries $ORIGIN as its runtime path, so it finds itself
# without this. Set anyway for anything else that ships alongside, and
# appended rather than replacing: a user with their own LD_LIBRARY_PATH set it
# for a reason.
export LD_LIBRARY_PATH="$HERE/usr/bin:${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"

exec "$HERE/usr/bin/MirrorHub.UI.Avalonia" "$@"
EOF
chmod 0755 "$appdir/AppRun"

# ------------------------------------------------------------------ build
mkdir -p "$root/dist"
output="$root/dist/MirrorHub-${VERSION}-${ARCH}.AppImage"

tool="${APPIMAGETOOL:-}"
if [ -z "$tool" ]; then
    tool="$root/dist/appimagetool-$ARCH.AppImage"

    if [ ! -f "$tool" ]; then
        echo "Fetching appimagetool …"
        curl -fsSL -o "$tool" \
            "https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-$ARCH.AppImage"
        chmod +x "$tool"
    fi
fi

# --appimage-extract-and-run because a build agent has no FUSE, and an
# AppImage is itself a FUSE mount. Without it appimagetool fails with a
# message about libfuse that reads like a missing dependency rather than a
# container without /dev/fuse.
ARCH="$ARCH" "$tool" --appimage-extract-and-run "$appdir" "$output"

echo
ls -la "$output"
echo "Built $output"
