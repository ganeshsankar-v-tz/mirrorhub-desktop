#!/usr/bin/env bash
#
# Builds MirrorHub.app.
#
#   ./packaging/macos/build-app.sh --version 0.3.8
#   ./packaging/macos/build-app.sh --version 0.3.8 --rid osx-x64
#
# Produces dist/MirrorHub.app, and dist/MirrorHub-<version>-<arch>.dmg when
# create-dmg is available.
#
# Signing and notarisation are NOT done here — see packaging/README.md. This
# produces the bundle; turning it into something Gatekeeper will open needs an
# Apple Developer membership and credentials that do not belong in a script.

set -euo pipefail

VERSION=""
RID=""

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

# Default to the machine's own architecture. An Apple Silicon Mac running an
# x64 bundle under Rosetta works and is measurably worse, and picking it by
# accident is easy.
if [ -z "$RID" ]; then
    case "$(uname -m)" in
        arm64) RID="osx-arm64" ;;
        x86_64) RID="osx-x64" ;;
        *) echo "Unsupported architecture: $(uname -m)" >&2; exit 1 ;;
    esac
fi

case "$RID" in
    osx-arm64) ARCH="arm64" ;;
    osx-x64)   ARCH="x64" ;;
    *) echo "Unsupported runtime identifier '$RID'." >&2; exit 1 ;;
esac

echo "MirrorHub $VERSION → $RID"

app="$root/dist/MirrorHub.app"
rm -rf "$app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"

# ------------------------------------------------------------------ publish
echo "Publishing …"
dotnet publish MirrorHub.UI.Avalonia/MirrorHub.UI.Avalonia.csproj \
    -c Release \
    -r "$RID" \
    --self-contained true \
    -p:Version="$VERSION" \
    -p:PublishSingleFile=false \
    -p:DebugType=none \
    -o "$app/Contents/MacOS" \
    --nologo

# ------------------------------------------------------------------ bundled binaries
bundled="$root/MirrorHub.App/Resources/scrcpy/$RID"
if [ -d "$bundled" ]; then
    mkdir -p "$app/Contents/MacOS/Resources/scrcpy/$RID"
    cp -f "$bundled"/* "$app/Contents/MacOS/Resources/scrcpy/$RID/"
    chmod +x "$app/Contents/MacOS/Resources/scrcpy/$RID/adb" 2>/dev/null || true
fi

missing=""
[ -f "$app/Contents/MacOS/Resources/scrcpy/$RID/scrcpy-server" ] || missing="$missing scrcpy-server"
ls "$app/Contents/MacOS/Resources/scrcpy/$RID"/libavcodec.*.dylib >/dev/null 2>&1 \
    || missing="$missing libavcodec"

if [ -n "$missing" ] && [ "${MIRRORHUB_ALLOW_INCOMPLETE:-}" != "1" ]; then
    cat >&2 <<EOF

Refusing to package: missing$missing

Run ./setup-scrcpy.sh $RID for the server and adb. FFmpeg has no source for
macOS yet — BtbN builds Linux and Windows only, and Homebrew's ffmpeg is
--enable-gpl and cannot be bundled. See packaging/README.md.

Set MIRRORHUB_ALLOW_INCOMPLETE=1 to build the bundle anyway, which is useful
for checking its shape and useless for anything else: it will open and be
unable to mirror.
EOF
    exit 1
fi

chmod +x "$app/Contents/MacOS/MirrorHub.UI.Avalonia"

# The executable is named for the app, not the assembly. Info.plist names it,
# the Dock shows it, and "MirrorHub.UI.Avalonia" in a force-quit dialog is not
# a name anyone recognises.
mv -f "$app/Contents/MacOS/MirrorHub.UI.Avalonia" "$app/Contents/MacOS/MirrorHub"

# ------------------------------------------------------------------ icon
# .icns from the Windows .ico, via PNG. Best effort: the bundle runs perfectly
# well with a generic icon, and failing the build over artwork would be a poor
# trade.
if command -v sips >/dev/null 2>&1 && command -v iconutil >/dev/null 2>&1 \
   && [ -f MirrorHub.App/Resources/mirrorhub.ico ]; then

    iconset="$(mktemp -d)/MirrorHub.iconset"
    mkdir -p "$iconset"

    if sips -s format png MirrorHub.App/Resources/mirrorhub.ico \
            --out "$iconset/icon_512x512.png" >/dev/null 2>&1; then

        for size in 16 32 128 256 512; do
            sips -z $size $size "$iconset/icon_512x512.png" \
                 --out "$iconset/icon_${size}x${size}.png" >/dev/null 2>&1 || true
            sips -z $((size * 2)) $((size * 2)) "$iconset/icon_512x512.png" \
                 --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null 2>&1 || true
        done

        iconutil -c icns "$iconset" -o "$app/Contents/Resources/MirrorHub.icns" 2>/dev/null || true
    fi

    rm -rf "$(dirname "$iconset")"
else
    echo "  note: sips/iconutil not available, packaging without an icon."
fi

# ------------------------------------------------------------------ Info.plist
# CFBundleVersion must be numeric-ish, so a tag like 0.3.8-rc1 is trimmed to
# its numeric head. CFBundleShortVersionString carries the full one, which is
# the string a person actually sees.
numeric="$(printf '%s' "$VERSION" | sed 's/[^0-9.].*$//')"
[ -n "$numeric" ] || numeric="0.0.0"

cat > "$app/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key>                 <string>MirrorHub</string>
    <key>CFBundleDisplayName</key>          <string>MirrorHub</string>
    <key>CFBundleIdentifier</key>           <string>com.tamilzorous.mirrorhub</string>
    <key>CFBundleExecutable</key>           <string>MirrorHub</string>
    <key>CFBundleIconFile</key>             <string>MirrorHub</string>
    <key>CFBundlePackageType</key>          <string>APPL</string>
    <key>CFBundleShortVersionString</key>   <string>$VERSION</string>
    <key>CFBundleVersion</key>              <string>$numeric</string>

    <!-- Avalonia draws its own content; without this every window opens at
         half resolution on a Retina display and looks soft. -->
    <key>NSHighResolutionCapable</key>      <true/>

    <key>LSMinimumSystemVersion</key>       <string>11.0</string>
    <key>LSApplicationCategoryType</key>    <string>public.app-category.developer-tools</string>

    <!-- Not an agent: MirrorHub has a Dock icon and a menu bar. -->
    <key>LSUIElement</key>                  <false/>

    <key>NSHumanReadableCopyright</key>     <string>Tamil Zorous</string>

    <!-- Dropping an APK on the Dock icon installs it, which is the same
         gesture as dropping it on the window. -->
    <key>CFBundleDocumentTypes</key>
    <array>
        <dict>
            <key>CFBundleTypeName</key>     <string>Android package</string>
            <key>CFBundleTypeRole</key>     <string>Viewer</string>
            <key>LSItemContentTypes</key>
            <array><string>com.android.package-archive</string></array>
        </dict>
    </array>
</dict>
</plist>
EOF

echo
echo "Built $app"
find "$app" -maxdepth 3 -not -path "*/MacOS/*" | sed "s|$root/||"

# ------------------------------------------------------------------ dmg
if command -v hdiutil >/dev/null 2>&1; then
    dmg="$root/dist/MirrorHub-${VERSION}-${ARCH}.dmg"
    rm -f "$dmg"

    staging="$(mktemp -d)/MirrorHub"
    mkdir -p "$staging"
    cp -R "$app" "$staging/"

    # The Applications symlink is the whole of the "drag to install" gesture.
    # Without it the user is expected to know where to put the bundle, and
    # running it from the disk image is what they do instead — which then
    # breaks on the next mount.
    ln -s /Applications "$staging/Applications"

    hdiutil create -volname "MirrorHub" -srcfolder "$staging" \
        -ov -format UDZO "$dmg" >/dev/null

    rm -rf "$(dirname "$staging")"

    echo
    ls -la "$dmg"
    echo "Built $dmg"
else
    echo
    echo "hdiutil not available; built the bundle without a disk image."
fi

cat <<'EOF'

NOT SIGNED OR NOTARISED. Gatekeeper will refuse to open this on any Mac but
the one that built it. That needs an Apple Developer membership, a Developer
ID certificate and credentials this script deliberately does not carry.
EOF
