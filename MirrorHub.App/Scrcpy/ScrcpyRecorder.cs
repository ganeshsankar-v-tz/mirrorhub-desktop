using System.Diagnostics;
using System.IO;
using MirrorHub.App.Interop;
using MirrorHub.Core.Scrcpy;

namespace MirrorHub.App.Scrcpy;

/// <summary>
/// Records the device screen to a single MP4 file. scrcpy is launched with a
/// borderless window titled uniquely so we can find its HWND and:
///  - immediately hide it (SW_HIDE) so the user never sees it;
///  - on stop, PostMessage(WM_CLOSE) so scrcpy's SDL loop exits cleanly and
///    the MP4 trailer is written properly. Without this the file is
///    truncated and most players refuse it.
/// A hard Kill is used only as a fallback after a graceful-shutdown timeout.
/// </summary>
public sealed class ScrcpyRecorder : IDisposable
{
    private readonly string _scrcpyPath;
    private readonly string _serial;
    private readonly string _outputPath;
    private readonly string _windowTitle;
    private readonly ScrcpyOptions? _options;
    private Process? _process;
    private IntPtr _hwnd = IntPtr.Zero;
    private int _stopping;

    public string OutputPath => _outputPath;
    public string Serial => _serial;
    public bool IsRunning => _process is { HasExited: false };

    public event Action<string>? ErrorReceived;
    public event Action? Exited;

    /// <param name="options">
    /// The user's video settings (resolution, bit rate, codec, audio), already
    /// merged with any per-device override. Null records
    /// at scrcpy's own defaults.
    /// </param>
    public ScrcpyRecorder(string scrcpyPath, string serial, string outputPath,
        ScrcpyOptions? options = null)
    {
        _scrcpyPath = scrcpyPath;
        _serial = serial;
        _outputPath = outputPath;
        _options = options;
        _windowTitle = $"MirrorHubRec-{serial.Replace(':', '_')}-{Guid.NewGuid():N}";
    }

    public void Start()
    {
        if (_process is not null) throw new InvalidOperationException("Already started");
        if (!File.Exists(_scrcpyPath))
            throw new FileNotFoundException($"scrcpy.exe not found at '{_scrcpyPath}'.");

        Directory.CreateDirectory(Path.GetDirectoryName(_outputPath)!);

        var psi = new ProcessStartInfo(_scrcpyPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(_scrcpyPath)!,
        };
        psi.ArgumentList.Add("-s");                psi.ArgumentList.Add(_serial);
        psi.ArgumentList.Add("--window-title");    psi.ArgumentList.Add(_windowTitle);
        psi.ArgumentList.Add("--window-borderless");
        psi.ArgumentList.Add("--window-x=-32000"); // off-screen fallback
        psi.ArgumentList.Add("--window-y=-32000");
        psi.ArgumentList.Add("--no-audio-playback");

        // Use the same device settings as the mirror and keep the output path last.
        if (_options is not null)
            foreach (var a in _options.ToRecordingArgs()) psi.ArgumentList.Add(a);

        psi.ArgumentList.Add("--record");          psi.ArgumentList.Add(_outputPath);

        _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _process.OutputDataReceived += (_, _) => { };
        _process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Data))
                ErrorReceived?.Invoke(e.Data);
        };
        _process.Exited += (_, _) => Exited?.Invoke();

        _process.Start();
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        // Hide the window as soon as SDL creates it.
        _ = Task.Run(HideWhenReadyAsync);
    }

    private async Task HideWhenReadyAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && IsRunning)
        {
            var hwnd = User32.FindWindow(null, _windowTitle);
            if (hwnd != IntPtr.Zero)
            {
                _hwnd = hwnd;
                try { User32.ShowWindow(hwnd, 0 /* SW_HIDE */); } catch { }
                return;
            }
            await Task.Delay(150);
        }
    }

    /// <summary>
    /// Requests a graceful stop. Returns immediately; finalisation happens on
    /// the thread pool. If scrcpy doesn't exit within ~4 seconds it is killed.
    /// </summary>
    public void Stop() => _ = StopAsync();

    private Task? _stopTask;

    /// <summary>
    /// Graceful stop that can be awaited, so a caller can be sure the MP4
    /// trailer is on disk before it moves on — which is what makes the file
    /// playable. Used when MirrorHub is closing and when a tile carrying a live
    /// recording is removed. Repeat calls return the first stop's task rather
    /// than completing immediately, so every waiter sees the real finish.
    /// </summary>
    public Task StopAsync(int gracefulTimeoutMs = 4000)
    {
        if (Interlocked.Exchange(ref _stopping, 1) == 1)
            return _stopTask ?? Task.CompletedTask;

        var p = _process;
        var hwnd = _hwnd;
        _process = null;
        if (p is null) return _stopTask = Task.CompletedTask;

        return _stopTask = Task.Run(() =>
        {
            try
            {
                if (!p.HasExited)
                {
                    // Post WM_CLOSE so scrcpy finalizes the file trailer.
                    if (hwnd != IntPtr.Zero)
                        User32.PostMessage(hwnd, User32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

                    if (!p.WaitForExit(gracefulTimeoutMs))
                    {
                        try { p.Kill(entireProcessTree: true); } catch { }
                        p.WaitForExit(2000);
                    }
                }
            }
            catch { }
            try { p.Dispose(); } catch { }
        });
    }

    public void Dispose() => Stop();
}
