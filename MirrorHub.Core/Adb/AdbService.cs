using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using MirrorHub.Core.Models;

namespace MirrorHub.Core.Adb;

public sealed class AdbService
{
    private readonly string _adbPath;

    public AdbService(string adbPath) => _adbPath = adbPath;

    public async Task StartServerAsync(CancellationToken ct = default)
        => await RunAsync("start-server", ct);

    public async Task<IReadOnlyList<AndroidDevice>> ListDevicesAsync(CancellationToken ct = default)
    {
        var output = await RunAsync("devices -l", ct);
        return Parse(output);
    }

    public async Task<string> ShellAsync(string serial, string command, CancellationToken ct = default)
        => await RunAsync($"-s {serial} shell {command}", ct);

    /// <summary>
    /// Injects a key event on the device via `adb shell input keyevent`.
    /// Common codes: 3=HOME, 4=BACK, 24=VOL+, 25=VOL-, 26=POWER, 82=MENU, 187=RECENTS.
    /// </summary>
    public Task<string> KeyEventAsync(string serial, int keyCode, CancellationToken ct = default)
        => ShellAsync(serial, $"input keyevent {keyCode}", ct);

    /// <summary>
    /// Types text into the currently focused input field on the device via
    /// `adb shell input text`. Spaces are encoded as %s, and shell-special
    /// characters are backslash-escaped so the phone receives the string
    /// verbatim.
    /// </summary>
    public Task<string> InputTextAsync(string serial, string text, CancellationToken ct = default)
    {
        var encoded = EncodeForInputText(text);
        return ShellAsync(serial, $"input text \"{encoded}\"", ct);
    }

    internal static string EncodeForInputText(string text)
    {
        // adb 'input text' quirks: spaces must be %s, and shell-metachars need
        // to be backslash-escaped so we don't spawn subshells or globs.
        var sb = new System.Text.StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            switch (c)
            {
                case ' ':  sb.Append("%s"); break;
                case '\\': sb.Append("\\\\"); break;
                case '"':  sb.Append("\\\""); break;
                case '\'': sb.Append("\\'"); break;
                case '`':  sb.Append("\\`"); break;
                case '$':  sb.Append("\\$"); break;
                case '(':  sb.Append("\\("); break;
                case ')':  sb.Append("\\)"); break;
                case '&':  sb.Append("\\&"); break;
                case '<':  sb.Append("\\<"); break;
                case '>':  sb.Append("\\>"); break;
                case '|':  sb.Append("\\|"); break;
                case ';':  sb.Append("\\;"); break;
                case '*':  sb.Append("\\*"); break;
                case '?':  sb.Append("\\?"); break;
                case '~':  sb.Append("\\~"); break;
                case '#':  sb.Append("\\#"); break;
                default:   sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Installs (or upgrades) an APK on the device. Returns the raw adb
    /// output and a Success flag ("Success" appears in stdout on happy path).
    /// Timeout inherited from RunAsync (10 s) is often too short for large
    /// APKs, so this uses its own no-timeout Process.Start.
    /// </summary>
    public async Task<(bool Success, string Output)> InstallApkAsync(
        string serial, string apkPath, bool reinstall = true, CancellationToken ct = default)
    {
        if (!File.Exists(apkPath))
            throw new FileNotFoundException("APK not found", apkPath);

        var psi = new ProcessStartInfo(_adbPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(serial);
        psi.ArgumentList.Add("install");
        if (reinstall) psi.ArgumentList.Add("-r");
        psi.ArgumentList.Add(apkPath);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start adb");

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        var combined = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}";
        var ok = combined.Contains("Success", StringComparison.OrdinalIgnoreCase);
        return (ok, combined.Trim());
    }

    /// <summary>
    /// Default destination for files dropped onto a tile. The device's own
    /// Downloads folder is the one place every file manager and app picker on
    /// Android will look without the user going hunting.
    /// </summary>
    public const string DefaultPushDirectory = "/sdcard/Download";

    /// <summary>
    /// Copies a local file onto the device with <c>adb push</c>. Like an APK
    /// install this gets its own no-timeout process: a large file over USB 2.0
    /// takes far longer than the 10 s <see cref="RunAsync"/> allows.
    /// </summary>
    public Task<(bool Success, string Output)> PushFileAsync(
        string serial, string localPath, string remoteDirectory = DefaultPushDirectory,
        CancellationToken ct = default)
    {
        if (!File.Exists(localPath))
            throw new FileNotFoundException("File not found", localPath);

        // Always forward slashes: this is a path on the Android device, not on
        // the Windows host that Path.Combine would build for.
        var remotePath = $"{remoteDirectory.TrimEnd('/')}/{Path.GetFileName(localPath)}";
        return PushFileToPathAsync(serial, localPath, remotePath, ct);
    }

    /// <summary>
    /// Same as <see cref="PushFileAsync"/> but the destination names the file
    /// rather than its directory, so the on-device name need not match the
    /// local one.
    /// </summary>
    /// <remarks>
    /// scrcpy-server is the reason this exists: it ships without a <c>.jar</c>
    /// extension but has to land as <c>scrcpy-server.jar</c>, because the
    /// server is launched with that exact path on the CLASSPATH.
    /// </remarks>
    public async Task<(bool Success, string Output)> PushFileToPathAsync(
        string serial, string localPath, string remotePath,
        CancellationToken ct = default)
    {
        if (!File.Exists(localPath))
            throw new FileNotFoundException("File not found", localPath);

        var psi = new ProcessStartInfo(_adbPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(serial);
        psi.ArgumentList.Add("push");
        psi.ArgumentList.Add(localPath);
        psi.ArgumentList.Add(remotePath);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start adb");

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        var combined = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}";

        // adb push reports progress and a "N file(s) pushed" summary on success,
        // and returns a non-zero exit code on failure.
        var ok = proc.ExitCode == 0 && !combined.Contains("adb: error", StringComparison.OrdinalIgnoreCase);
        return (ok, ok ? remotePath : combined.Trim());
    }

    /// <summary>
    /// Captures a PNG screenshot from the device to <paramref name="savePath"/>.
    /// Uses `adb exec-out screencap -p` to stream PNG bytes directly to disk
    /// (avoids CRLF corruption of the older push/pull method).
    /// </summary>
    public async Task ScreenshotAsync(string serial, string savePath, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(_adbPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(serial);
        psi.ArgumentList.Add("exec-out");
        psi.ArgumentList.Add("screencap");
        psi.ArgumentList.Add("-p");

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start adb");

        Directory.CreateDirectory(Path.GetDirectoryName(savePath)!);
        await using (var file = File.Create(savePath))
            await proc.StandardOutput.BaseStream.CopyToAsync(file, ct);

        await proc.WaitForExitAsync(ct);
    }

    public async Task<bool> ConnectAsync(string hostPort, CancellationToken ct = default)
    {
        var output = await RunAsync($"connect {hostPort}", ct);
        return output.Contains("connected", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<string> GetMdnsServicesAsync(CancellationToken ct = default)
    {
        try { return await RunAsync("mdns services", ct); }
        catch { return string.Empty; }
    }

    public async Task DisconnectAsync(string hostPort, CancellationToken ct = default)
        => await RunAsync($"disconnect {hostPort}", ct);

    /// <summary>
    /// Pairs with a device advertising a pairing service (Android 11+ wireless
    /// debugging: Developer options → Wireless debugging → Pair device with
    /// pairing code). The phone displays a "pair" IP:port and a 6-digit code;
    /// both must be entered here. On success, adb records the pairing so the
    /// device can be connected on its normal debug port afterwards.
    /// </summary>
    public async Task<(bool Success, string Output)> PairAsync(
        string pairHostPort, string code, CancellationToken ct = default)
    {
        // `adb pair` accepts the code either as a second arg (non-interactive)
        // or from stdin. Passing as arg is simpler and quotes-safe here since
        // the code is always 6 digits.
        var output = await RunAsync($"pair {pairHostPort} {code}", ct);
        var ok = output.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase);
        return (ok, output.Trim());
    }

    public Task<string> ForwardAsync(string serial, string local, string remote, CancellationToken ct = default)
        => RunAsync($"-s {serial} forward {local} {remote}", ct);

    public Task<string> RemoveForwardAsync(string serial, string local, CancellationToken ct = default)
        => RunAsync($"-s {serial} forward --remove {local}", ct);

    public Task<string> ReverseAsync(string serial, string remote, string local, CancellationToken ct = default)
        => RunAsync($"-s {serial} reverse {remote} {local}", ct);

    public Task<string> RemoveReverseAsync(string serial, string remote, CancellationToken ct = default)
        => RunAsync($"-s {serial} reverse --remove {remote}", ct);

    internal static IReadOnlyList<AndroidDevice> Parse(string adbDevicesOutput)
    {
        var devices = new List<AndroidDevice>();
        var lines = adbDevicesOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("*")) continue;

            var parts = Regex.Split(line, "\\s+");
            if (parts.Length < 2) continue;

            var serial = parts[0];

            // "no permissions (user is not in the plugdev group); see <url>"
            // is several whitespace-separated words, so it cannot be matched on
            // parts[1] alone the way the single-word states can.
            var rest = line[serial.Length..].TrimStart();

            var state = parts[1] switch
            {
                "device"       => DeviceState.Online,
                "offline"      => DeviceState.Offline,
                "unauthorized" => DeviceState.Unauthorized,
                _ when rest.StartsWith("no permissions", StringComparison.OrdinalIgnoreCase)
                               => DeviceState.NoPermissions,
                _              => DeviceState.Unknown,
            };
            var transport = serial.Contains(':') ? DeviceTransport.Tcp : DeviceTransport.Usb;

            string? model = null, product = null;
            for (var i = 2; i < parts.Length; i++)
            {
                var kv = parts[i].Split(':', 2);
                if (kv.Length != 2) continue;
                if (kv[0] == "model") model = kv[1];
                if (kv[0] == "product") product = kv[1];
            }
            devices.Add(new AndroidDevice(serial, state, transport, model, product));
        }
        return devices;
    }

    private async Task<string> RunAsync(string args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(_adbPath, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start adb");

        // Drain both streams concurrently — otherwise stderr can fill its 4KB
        // pipe buffer and block adb (adb daemon messages go to stderr).
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);

        // Hard timeout so a hung adb doesn't wedge the whole watcher loop.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"adb {args} timed out");
        }

        var stdout = await stdoutTask;
        _ = stderrTask; // observed, ignored
        return stdout;
    }
}