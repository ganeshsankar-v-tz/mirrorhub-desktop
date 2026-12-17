# MirrorHub Desktop

Mirror and control Android devices over USB or Wi-Fi. Organize devices into groups, mirror several screens together and record sessions.

This standalone edition uses WPF on Windows and Avalonia for the cross-platform client. Both share MirrorHub.Core. Avalonia uses MirrorHub.Streaming for video and input. No account, server, telemetry, remote access checks or automatic updates are required. Settings and logs are stored locally under MirrorHubDesktop. Install new versions manually.

## Development

Install the .NET 10 SDK for the Avalonia compiler and the .NET 8 SDK for the target runtime and tests. For Windows x64 run `./setup-scrcpy.ps1` in PowerShell, then `dotnet run --project MirrorHub.App`. Use `./build-local.ps1` for the Windows build and packaging pipeline. For Linux packaging follow the dependency and packaging steps in [.github/workflows/ci.yml](.github/workflows/ci.yml).

Enable Android USB debugging and approve the computer on your phone. For wireless debugging on Android 11+, pair first, then connect using the connection port shown on the phone.

## Verification

Run `dotnet test` separately for MirrorHub.Core.Tests, MirrorHub.Streaming.Tests and MirrorHub.UI.Avalonia.Tests. Run MirrorHub.Tests on Windows. After editing docs/design/tokens/tokens.json run `node docs/design/tokens/build-palettes.mjs` and `node docs/design/tokens/check-contrast.mjs`.

## Linux x64

Run these commands from the repository root with Bash. The setup scripts download the Android tools and FFmpeg, so the first build needs internet access.

```sh
./setup-scrcpy.sh linux-x64
./fetch-ffmpeg.sh linux-x64
dotnet run --project MirrorHub.UI.Avalonia
```

## Privacy and distribution

Only connect devices you own or have permission to control. ADB authorizes input, screen capture, file transfer and app installation. Disconnect wireless debugging when finished. Recording files may contain sensitive screen content and microphone audio.

MirrorHub Desktop has no analytics, account registration or update service. It uses local device connections, including network connections to paired Android devices. The installer uses its own Windows application ID and local preferences are separate from previous editions.

The desktop clients use [scrcpy](https://github.com/Genymobile/scrcpy), [ADB](https://developer.android.com/tools/adb) and [FFmpeg](https://ffmpeg.org/). Check the licenses for the actual binaries you redistribute. The included scrcpy license applies to scrcpy.
