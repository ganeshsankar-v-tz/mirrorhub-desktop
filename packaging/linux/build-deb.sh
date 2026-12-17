#!/usr/bin/env bash
#
# Builds a MirrorHub .deb.
#
#   ./packaging/linux/build-deb.sh --version 0.2.0
#   ./packaging/linux/build-deb.sh --version 0.2.0 --rid linux-arm64
#
# Produces dist/mirrorhub_<version>_<arch>.deb.
#
# Why a .deb at all, when the AppImage is more portable: a package can install
# udev rules and pull in a dependency, and on Linux that is the difference
# between "plug the phone in" and an afternoon lost to a device that appears
# in the list and silently refuses to work. The AppImage cannot do either.

set -euo pipefail

VERSION=""
RID="linux-x64"

while [ $# -gt 0 ]; do
    case "$1" in
        --version) VERSION="$2"; shift 2 ;;
        --rid)     RID="$2"; shift 2 ;;
        *) echo "Unknown argument: $1" >&2; exit 1 ;;
    esac
done

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$root"

if [ -z "$VERSION" ]; then
    echo "--version is required." >&2
    exit 1
fi

# dpkg's names for architectures, not .NET's.
case "$RID" in
    linux-x64)   DEB_ARCH="amd64" ;;
    linux-arm64) DEB_ARCH="arm64" ;;
    *) echo "Unsupported runtime identifier '$RID'." >&2; exit 1 ;;
esac

echo "MirrorHub $VERSION → $RID / $DEB_ARCH"

stage="$root/dist/deb/$RID"
rm -rf "$stage"

install_dir="$stage/opt/mirrorhub"
mkdir -p "$install_dir" \
         "$stage/usr/bin" \
         "$stage/usr/share/applications" \
         "$stage/usr/share/icons/hicolor/256x256/apps" \
         "$stage/usr/share/doc/mirrorhub" \
         "$stage/usr/lib/udev/rules.d" \
         "$stage/DEBIAN"

# ------------------------------------------------------------------ publish
# Not single-file. A single-file bundle extracts itself to a temporary
# directory on first run, which on a multi-user machine means each user pays
# the extraction and the package's own files stop being what is executing —
# a packaged application should be the files the package manager installed.
echo "Publishing …"
dotnet publish MirrorHub.UI.Avalonia/MirrorHub.UI.Avalonia.csproj \
    -c Release \
    -r "$RID" \
    --self-contained true \
    -p:Version="$VERSION" \
    -p:PublishSingleFile=false \
    -p:DebugType=none \
    -o "$install_dir" \
    --nologo

# ------------------------------------------------------------------ bundled binaries
# BundledTools looks in Resources/scrcpy/<rid>/ first and the flat folder
# second, so the per-RID layout is what a cross-platform package wants.
bundled="$root/MirrorHub.App/Resources/scrcpy/$RID"
if [ -d "$bundled" ]; then
    mkdir -p "$install_dir/Resources/scrcpy/$RID"
    cp -f "$bundled"/* "$install_dir/Resources/scrcpy/$RID/"
    chmod +x "$install_dir/Resources/scrcpy/$RID/adb" 2>/dev/null || true
else
    echo "  warning: $bundled does not exist — run ./setup-scrcpy.sh $RID first." >&2
fi

# Refuse to build a package that cannot mirror. The failure is otherwise
# discovered by whoever installs it: the app opens, lists devices, connects,
# and shows nothing.
missing=""
[ -f "$install_dir/Resources/scrcpy/$RID/scrcpy-server" ] || missing="$missing scrcpy-server"
ls "$install_dir/Resources/scrcpy/$RID"/libavcodec.* >/dev/null 2>&1 || missing="$missing libavcodec"

if [ -n "$missing" ] && [ "${MIRRORHUB_ALLOW_INCOMPLETE:-}" != "1" ]; then
    echo >&2
    echo "Refusing to package: missing$missing" >&2
    echo "See packaging/README.md. Set MIRRORHUB_ALLOW_INCOMPLETE=1 to build anyway." >&2
    exit 1
fi

chmod +x "$install_dir/MirrorHub.UI.Avalonia"

# ------------------------------------------------------------------ desktop integration
ln -sf /opt/mirrorhub/MirrorHub.UI.Avalonia "$stage/usr/bin/mirrorhub"

cp -f packaging/linux/mirrorhub.desktop "$stage/usr/share/applications/mirrorhub.desktop"
cp -f packaging/linux/udev/60-mirrorhub-android.rules "$stage/usr/lib/udev/rules.d/"
cp -f LICENSE "$stage/usr/share/doc/mirrorhub/copyright" 2>/dev/null || true

# Best effort: the package installs and runs perfectly well with the desktop
# environment's generic icon, and failing the build over artwork would be a
# poor trade.
if command -v icotool >/dev/null 2>&1 && [ -f MirrorHub.App/Resources/mirrorhub.ico ]; then
    icotool -x -w 256 -o "$stage/usr/share/icons/hicolor/256x256/apps" \
        MirrorHub.App/Resources/mirrorhub.ico 2>/dev/null || true
    extracted="$(find "$stage/usr/share/icons/hicolor/256x256/apps" -name '*.png' | head -1)"
    [ -n "$extracted" ] && mv -f "$extracted" "$stage/usr/share/icons/hicolor/256x256/apps/mirrorhub.png"
else
    echo "  note: icotool not found, packaging without an icon."
fi

# ------------------------------------------------------------------ control
installed_kb="$(du -sk "$stage" | cut -f1)"

cat > "$stage/DEBIAN/control" <<EOF
Package: mirrorhub
Version: $VERSION
Section: devel
Priority: optional
Architecture: $DEB_ARCH
Installed-Size: $installed_kb
Maintainer: MirrorHub Desktop <147139990+ganeshsankar-v-tz@users.noreply.github.com>
Depends: libx11-6, libice6, libsm6, libfontconfig1, libicu72 | libicu74 | libicu76 | libicu70, android-sdk-platform-tools-common
Description: Mirror and control several Android devices at once
 MirrorHub shows any number of Android devices side by side in one window and
 lets you drive them from the keyboard and mouse. It records to MP4, installs
 an APK dropped onto a tile, and broadcasts typed text to every mirror at
 once.
 .
 It speaks scrcpy's protocol directly and decodes the video stream itself,
 rather than embedding the scrcpy window.
EOF

# android-sdk-platform-tools-common is what brings Debian's maintained
# 51-android.rules, which is the half of the USB problem that is a vendor
# list. The other half is group membership, which the shipped
# 60-mirrorhub-android.rules covers with uaccess.

cat > "$stage/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e

case "$1" in
    configure)
        # A rule that has been installed but not loaded does nothing until the
        # next boot, and "reboot and try again" is a poor first impression. The
        # trigger reapplies it to devices that are already plugged in, so a
        # phone connected during the install works without unplugging it.
        if command -v udevadm >/dev/null 2>&1; then
            udevadm control --reload-rules || true
            udevadm trigger --subsystem-match=usb || true
        fi

        if command -v update-desktop-database >/dev/null 2>&1; then
            update-desktop-database -q /usr/share/applications || true
        fi

        if command -v gtk-update-icon-cache >/dev/null 2>&1; then
            gtk-update-icon-cache -qtf /usr/share/icons/hicolor || true
        fi
        ;;
esac

exit 0
EOF

cat > "$stage/DEBIAN/postrm" <<'EOF'
#!/bin/sh
set -e

case "$1" in
    remove|purge)
        if command -v udevadm >/dev/null 2>&1; then
            udevadm control --reload-rules || true
        fi

        if command -v update-desktop-database >/dev/null 2>&1; then
            update-desktop-database -q /usr/share/applications || true
        fi
        ;;
esac

exit 0
EOF

chmod 0755 "$stage/DEBIAN/postinst" "$stage/DEBIAN/postrm"

# ------------------------------------------------------------------ build
mkdir -p "$root/dist"
output="$root/dist/mirrorhub_${VERSION}_${DEB_ARCH}.deb"

# Owned by root, as an installed file must be. fakeroot is not needed under a
# --root-owner-group build, which also makes the package reproducible from a
# checkout owned by anyone.
dpkg-deb --root-owner-group --build "$stage" "$output"

echo
dpkg-deb --info "$output"
echo "Built $output"
