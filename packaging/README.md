# Packaging

| Platform | Artefact | Script | State |
|---|---|---|---|
| Windows | `.exe` installer + ZIP | `build-release.ps1`, `build-installer.ps1` | Shipping |
| Linux | `.deb` | `packaging/linux/build-deb.sh` | Built and published by `release.yml` |
| Linux | AppImage | `packaging/linux/build-appimage.sh` | Built and launch-checked in CI |
| macOS | `.app` / `.dmg` | `packaging/macos/build-app.sh` | Shape checked in CI; **needs FFmpeg and signing** |

Bundled binaries come from `setup-scrcpy.ps1` on Windows and `setup-scrcpy.sh`
everywhere else.

## FFmpeg on macOS and Linux

MirrorHub decodes the video stream itself rather than embedding the scrcpy
window, so it needs `libavcodec` and `libavutil` to decode, and `libavformat`
to remux a recording into MP4. On Windows these come from the scrcpy release,
which bundles them as DLLs.

The Unix releases do not bundle them. Verified against v4.1 — both archives
contain exactly seven files:

```
scrcpy-server  LICENSE  disconnected.png  scrcpy.png  scrcpy  scrcpy.1  adb
```

`scrcpy` there is a single statically linked binary. There are no shared
libraries to take.

### What is needed

FFmpeg **8** shared libraries. The majors are not a guess — they are the ones
the Windows bundle already carries, and `FFmpeg.AutoGen` 8.1.0 binds them:

| Windows, bundled today | Linux | macOS |
|---|---|---|
| `avcodec-62.dll` | `libavcodec.so.62` | `libavcodec.62.dylib` |
| `avutil-60.dll` | `libavutil.so.60` | `libavutil.60.dylib` |
| `avformat-62.dll` | `libavformat.so.62` | `libavformat.62.dylib` |

`libswscale` is *not* required. The YUV→BGRA conversion is managed code in
`MirrorHub.Streaming/Decoder/PixelConversion.cs`, which is why the Windows
bundle works without it. `swresample` is audio only, and audio forwarding is
off.

They go in `MirrorHub.App/Resources/scrcpy/<rid>/`, next to `adb` and
`scrcpy-server`, which is where `FFmpegVideoDecoder.TryConfigureSearchPath`
already looks.

The distributions cannot supply these yet. Ubuntu 24.04 ships FFmpeg 6
(`libavcodec60`); Debian 13 and Fedora 41 ship FFmpeg 7 (`libavcodec61`).
Depending on the distribution package would resolve against a major the
bindings do not speak, so the libraries have to be bundled.

`build-deb.sh` refuses to build without them rather than producing a package
that installs, opens, lists devices, connects, and shows nothing.
`MIRRORHUB_ALLOW_INCOMPLETE=1` overrides that, which is only for looking at a
package's shape — never for one anybody installs.

### Which FFmpeg, and why it is not the obvious one

**Decided: an LGPL shared build with OpenH264.** `fetch-ffmpeg.sh` pulls it
from BtbN/FFmpeg-Builds, pinned to a dated release rather than `latest`, whose
assets are replaced in place — a build that changes underneath us changes which
codecs exist, and would do it silently. Checked against the release's published
`checksums.sha256`.

The licence is the whole of the choice. The readily available "full" FFmpeg
packages are `--enable-gpl`, and linking against one would place MirrorHub
itself under the GPL. Verified from the build's own embedded configure line
rather than from its file name:

```
--enable-version3 --enable-shared --enable-libopenh264
--disable-libx264 --disable-libx265 --disable-libxavs2 --disable-libxvid
```

No `--enable-gpl`, no `--enable-nonfree`, x264 and x265 explicitly off. It is
LGPL **v3** — that is what `--enable-version3` means, and it comes from
libsoxr and opencore-amr being in the build. Dynamic linking still carries no
source-disclosure obligation on MirrorHub, which is why the libraries are
shipped as separate `.so` files and never linked in.

CI re-reads that configure line out of the shipped `libavutil` on every run and
fails the build if `--enable-gpl` ever appears or `--enable-libopenh264` ever
disappears. A GPL FFmpeg and an LGPL one are the same seven files with the same
names; the configure line is the only thing that tells them apart.

**What this unblocks.** `--enable-libopenh264` is an H.264 *encoder*, and the
build carries the full demuxer set. That is combined recording and the
gallery's durations and thumbnails, both of which were blocked on the Windows
bundle having 0 H.264 encoders and 1 demuxer. Per-device recording never
needed either — it remuxes the device's own packets without decoding them.

### The bundles differ, so the app asks

`FFmpegProbe` in `MirrorHub.Streaming` asks FFmpeg what it has rather than
inferring it from the platform or from which script fetched the libraries.
Measured against the bundle currently shipping on Windows:

| | scrcpy's build (10 MB) | LGPL build (125 MB) |
|---|---|---|
| H.264 decode | yes | yes |
| H.264 encode | **no** | yes, OpenH264 |
| Read an MP4 back | **no** | yes |
| Write an MP4 | yes | yes |

Both are correct builds; they are for different jobs. scrcpy's is
`--disable-everything` with eleven decoders, five muxers and
`--enable-demuxer=image2` — exactly what scrcpy needs and nothing else.

So combined recording and the gallery's durations cannot be decided at compile
time. The first-run check reports the limitation when there is one and says
nothing when there is not, and it says so as a property of the build rather
than as something to fix — there is no command that would change it.

**The Windows bundle is unchanged.** Switching it to the LGPL build would add
about 115 MB to the installer, and that trade has not been made. The
consequence is that combined recording is available where the LGPL libraries
are and not where scrcpy's are, which is why the capability is probed rather
than assumed.

### Two things that bite

**The sonames are symlinks in the archive.** `libavcodec.so.62` points at
`libavcodec.so.62.28.103`. The real file is installed *under the soname*, so
there is no symlink for a packaging step to flatten and no unversioned
development symlink to ship by accident.

**The libraries have no rpath.** `libavformat` needs `libavcodec.so.62` and
would resolve it through the ordinary search path — which does not include
ours, and on a machine with FFmpeg 6 installed contains a `libavcodec.so.60`
that will not answer. `fetch-ffmpeg.sh` sets `$ORIGIN` on each with `patchelf`
so they find each other next to the application. CI asserts it, because the
failure only appears on a machine that has some other FFmpeg.

### Size

About 125 MB of libraries per platform, most of it `libavcodec`, which carries
every codec statically linked in. MirrorHub uses one decoder and one encoder.
If the package size becomes a problem, a `--disable-everything` build enabling
only h264 and the mp4/matroska muxers would cut it by an order of magnitude —
at the cost of owning an FFmpeg build pipeline for three platforms.

### macOS is still open

BtbN builds Linux and Windows only. macOS needs another supplier or a build of
its own, and it has to be LGPL — Homebrew's `ffmpeg` is `--enable-gpl` and
cannot be bundled. `fetch-ffmpeg.sh` refuses an `osx-*` argument and says so
rather than fetching something unusable.

## The macOS bundle

`build-app.sh` produces `MirrorHub.app` and, where `hdiutil` is available, a
`.dmg` with the Applications symlink that makes "drag to install" a gesture
rather than an instruction.

Two things it does that are easy to get wrong and only fail at launch. The
executable is renamed from `MirrorHub.UI.Avalonia` to `MirrorHub`, because
`Info.plist` names it and the Dock and the force-quit dialog show it — an
assembly name there is a name nobody recognises. And `NSHighResolutionCapable`
is set, without which every window opens at half resolution on a Retina display
and looks soft, which is a bug nobody files and everybody notices.

CI builds it on macOS with `MIRRORHUB_ALLOW_INCOMPLETE=1` and checks the shape:
`plutil` parses the plist the way macOS will, the executable the plist names
actually exists under that name and is executable, and the Retina flag is set.
A malformed plist does not fail a build — it fails an application opening.

**Two things stand between this and something shippable**, and neither is code.
FFmpeg, as above. And signing: the bundle is not signed or notarised, so
Gatekeeper refuses it on any Mac but the one that built it. That needs an Apple
Developer membership ($99/yr), a Developer ID certificate and credentials that
do not belong in a repository.

## Two Linux routes, and why

The `.deb` is the better one wherever it can be installed: it pulls in
Debian's Android udev rules and ships one of its own, which is the difference
between plugging a phone in and an afternoon lost to a device that is listed
and silently refuses to work.

An AppImage can do neither. It is one file, never installed, with no hooks —
so it is for the cases the `.deb` cannot serve: a distribution that is not
Debian, or a machine where the user has no root. MirrorHub already handles the
consequence: the first-run check detects "device seen but not permitted" and
prints the exact commands, which on this route is the only way anyone will be
told.

Its `AppRun` uses `exec` rather than forking. The AppImage runtime signals that
process, and a wrapper that forked would leave the real application
unreachable by anything trying to close it — CI asserts it.

`appimagetool` is run with `--appimage-extract-and-run`, because a build agent
has no FUSE and an AppImage is itself a FUSE mount. Without it the failure is
a message about libfuse that reads like a missing dependency rather than a
container without `/dev/fuse`.

## Linux USB access

Two separate problems, and fixing one without the other still leaves a device
that is listed and silently refuses to work.

**The vendor list.** `Depends: android-sdk-platform-tools-common` — Debian's
own maintained package, which installs `51-android.rules`. Depending on it
beats shipping a rules file with vendor ids pasted into it, which works once
and is wrong by the next handset.

**Group membership.** Those rules grant access through the `plugdev` group.
Ubuntu adds the first account to it, Debian does not. So the package also
ships `60-mirrorhub-android.rules`, which tags the device `uaccess` — the
mechanism that makes webcams and smartcard readers work for whoever is logged
in, without anyone joining a group. It matches on the ADB interface descriptor
(`ff4201`) rather than a vendor id, so there is no list to keep current.

`postinst` reloads and re-triggers udev, so a phone that was already plugged in
when the package was installed works without unplugging it.

**Not yet verified on hardware.** The rule is additive — `TAG+=` cannot take
access away from anything — but whether it grants it has not been tried against
a real device on a real Linux desktop. The vendor-list half is Debian's own
package and is not in doubt.

## The .deb layout

```
/opt/mirrorhub/                     the published application
/opt/mirrorhub/Resources/scrcpy/<rid>/   adb, scrcpy-server, FFmpeg
/usr/bin/mirrorhub                  symlink
/usr/share/applications/mirrorhub.desktop
/usr/lib/udev/rules.d/60-mirrorhub-android.rules
```

Published without `PublishSingleFile`. A single-file bundle extracts itself to
a temporary directory on first run, so every user on the machine pays the
extraction and the files being executed stop being the ones the package
manager installed — which is the opposite of what a distribution package is
for.
