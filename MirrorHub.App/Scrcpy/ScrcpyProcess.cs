using System.Diagnostics;
using System.IO;
using System.Text;
using MirrorHub.App.Interop;
using MirrorHub.Core.Scrcpy;

namespace MirrorHub.App.Scrcpy;

/// <summary>
/// Wraps a single scrcpy.exe instance for one device. The scrcpy window is
/// launched with a unique title so we can find its HWND and reparent it.
/// </summary>
public sealed class ScrcpyProcess : IDisposable
{
    private const int MaxStderrChars = 64 * 1024;

    /// <summary>
    /// Where the scrcpy window is created: far outside any monitor, so it is
    /// never visible before it gets reparented into its tile.
    /// </summary>
    private const int OffScreenPosition = -32000;

    private readonly string _scrcpyPath;
    private readonly string _serial;
    private readonly ScrcpyOptions _options;
    private readonly string _windowTitle;
    private readonly StringBuilder _stderrBuffer = new();
    private readonly StringBuilder _stdoutBuffer = new();
    private Process? _process;

    public string Serial => _serial;
    public string WindowTitle => _windowTitle;
    public IntPtr WindowHandle { get; private set; } = IntPtr.Zero;
    public bool IsRunning => _process is { HasExited: false };
    public string StdErr { get { lock (_stderrBuffer) return _stderrBuffer.ToString(); } }

    /// <summary>
    /// scrcpy writes most of its own diagnostics (including the fatal ones) to
    /// stdout, not stderr — discarding it used to leave every failure looking
    /// like a silent exit.
    /// </summary>
    public string StdOut { get { lock (_stdoutBuffer) return _stdoutBuffer.ToString(); } }

    /// <summary>Exit code once the process has exited, else null.</summary>
    public int? ExitCode { get; private set; }

    /// <summary>How long the window took to appear, for diagnostics.</summary>
    public TimeSpan? WindowFoundAfter { get; private set; }

    /// <summary>
    /// True once scrcpy has reported its video texture — a frame has been
    /// decoded and the renderer knows the content size.
    ///
    /// This gate matters: reparenting or resizing the SDL window before the
    /// first frame kills scrcpy 4.x instantly with an integer divide-by-zero
    /// (exit code 0xC0000094), because its resize handler derives the content
    /// rect from a frame size that is still 0x0. The window exists for a second
    /// or more before that point, so "window found" alone is not "safe to
    /// embed".
    /// </summary>
    public bool FirstFrameSeen => _firstFrameSeen;

    private volatile bool _firstFrameSeen;

    /// <summary>
    /// How long to wait for the first-frame signal before embedding anyway. A
    /// tile that never shows anything is worse than the residual risk, and a
    /// scrcpy build that words the line differently must still work.
    /// </summary>
    public static readonly TimeSpan FirstFrameGrace = TimeSpan.FromSeconds(10);

    public event Action? Exited;
    public event Action<IntPtr>? WindowReady;
    public event Action<string>? ErrorReceived;
    public event Action<string>? OutputReceived;

    /// <summary>
    /// Raised when the window never appeared within <see cref="WindowSearchTimeout"/>
    /// while scrcpy was still alive, so the UI can stop waiting silently.
    /// </summary>
    public event Action? WindowSearchTimedOut;

    public static readonly TimeSpan WindowSearchTimeout = TimeSpan.FromSeconds(60);

    public ScrcpyProcess(string scrcpyPath, string serial, ScrcpyOptions options)
    {
        _scrcpyPath = scrcpyPath;
        _serial = serial;
        _options = options;
        _windowTitle = $"MirrorHub-{serial.Replace(':', '_')}-{Guid.NewGuid():N}";
    }

    public void Start()
    {
        if (_process is not null) throw new InvalidOperationException("Already started");

        if (!File.Exists(_scrcpyPath))
            throw new FileNotFoundException(
                $"scrcpy.exe not found at '{_scrcpyPath}'. " +
                "Copy the scrcpy Windows release into Resources/scrcpy/.",
                _scrcpyPath);

        var args = new List<string>
        {
            "-s", _serial,
            "--window-title", _windowTitle,

            // The window is going to live inside a tile, so it must never be
            // seen as a window of its own. SDL would otherwise create it
            // centred on the desktop, and it stayed visible there for a few
            // hundred milliseconds before being reparented — a distracting
            // flash of a full-size window per device on every start.
            // Borderless also means there is no title bar to strip later.
            // The "=" form matters: a separate "-32000" argument would be
            // parsed as an option.
            "--window-borderless",
            $"--window-x={OffScreenPosition}",
            $"--window-y={OffScreenPosition}",
        };
        args.AddRange(_options.ToArgs());

        var psi = new ProcessStartInfo(_scrcpyPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(_scrcpyPath)!,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Data)) return;
            NoteFirstFrame(e.Data);
            Append(_stdoutBuffer, e.Data);
            OutputReceived?.Invoke(e.Data);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Data)) return;
            NoteFirstFrame(e.Data);
            Append(_stderrBuffer, e.Data);
            ErrorReceived?.Invoke(e.Data);
        };
        proc.Exited += (_, _) =>
        {
            // Read the code off the local handle: Stop() nulls the field.
            try { ExitCode = proc.ExitCode; } catch { /* already reaped */ }
            Exited?.Invoke();
        };

        _process = proc;
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        _ = Task.Run(WaitForWindowAsync);
    }

    /// <summary>
    /// scrcpy prints "INFO: Texture: 1600x1000" once the first frame has been
    /// decoded and the renderer's texture exists. Checked on both streams
    /// because which one carries it depends on the scrcpy build.
    /// </summary>
    private void NoteFirstFrame(string line)
    {
        if (_firstFrameSeen) return;
        if (line.Contains("Texture:", StringComparison.Ordinal))
            _firstFrameSeen = true;
    }

    private static void Append(StringBuilder buffer, string line)
    {
        lock (buffer)
        {
            buffer.AppendLine(line);
            if (buffer.Length > MaxStderrChars)
                buffer.Remove(0, buffer.Length - MaxStderrChars);
        }
    }

    private async Task WaitForWindowAsync()
    {
        // SDL creates the window only after the first frame arrives, which can
        // take a few seconds (device negotiation + server push + first frame) —
        // and much longer when several devices start at once, as "Mirror all"
        // does. Poll tightly at first so a fast device is picked up in tens of
        // milliseconds, then back off to keep the cost negligible while waiting.
        var start = DateTime.UtcNow;
        var deadline = start + WindowSearchTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (!IsRunning) return; // process died — Exited event already fired

            var hwnd = FindOwnWindow();
            if (hwnd != IntPtr.Zero)
            {
                await WaitUntilRenderReadyAsync(hwnd);
                if (!IsRunning) return;

                // Narrow the exposure further. SDL re-shows its window on its
                // own, so this is not a guarantee by itself — the off-screen
                // launch position above is what actually keeps the window off
                // the user's display until MirrorHost reparents it.
                try { User32.ShowWindow(hwnd, User32.SW_HIDE); } catch { }

                WindowFoundAfter = DateTime.UtcNow - start;
                WindowHandle = hwnd;
                WindowReady?.Invoke(hwnd);
                return;
            }

            var elapsed = DateTime.UtcNow - start;
            await Task.Delay(elapsed < TimeSpan.FromSeconds(3) ? 50 : 200);
        }

        if (IsRunning) WindowSearchTimedOut?.Invoke();
    }

    /// <summary>
    /// Locates our scrcpy instance's window. The unique title is the primary
    /// key; the PID scan is the fallback for the window existing before SDL has
    /// applied the title (which leaves the title lookup failing indefinitely).
    /// </summary>
    private IntPtr FindOwnWindow()
    {
        var byTitle = User32.FindWindow(null, _windowTitle);
        if (byTitle != IntPtr.Zero) return byTitle;

        try
        {
            var p = _process;
            if (p is null || p.HasExited) return IntPtr.Zero;
            return User32.FindTopLevelWindowForProcess(p.Id);
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    /// <summary>
    /// Waits until scrcpy's window is safe to reparent and resize: it reports a
    /// real size and the first frame has been decoded. See
    /// <see cref="FirstFrameSeen"/> for why the frame matters — without this
    /// wait, embedding usually kills scrcpy outright.
    /// </summary>
    private async Task WaitUntilRenderReadyAsync(IntPtr hwnd)
    {
        var deadline = DateTime.UtcNow + FirstFrameGrace;
        while (DateTime.UtcNow < deadline)
        {
            if (!IsRunning) return; // died while we waited

            if (_firstFrameSeen && HasRealSize(hwnd))
            {
                // One extra tick so SDL finishes its own initial layout and has
                // rendered at least once at that size.
                await Task.Delay(150);
                return;
            }
            await Task.Delay(50);
        }
        // No first-frame signal within the grace period: embed anyway rather
        // than leaving a permanently blank tile.
    }

    private static bool HasRealSize(IntPtr hwnd)
        => User32.GetWindowRect(hwnd, out var r) && r.Width > 1 && r.Height > 1;

    private int _stopping;

    /// <summary>
    /// Kills scrcpy without blocking. Safe to call from the UI thread.
    /// The Process object is disposed on a background thread after the OS
    /// finishes tearing down the process tree.
    /// </summary>
    public void Stop()
    {
        if (Interlocked.Exchange(ref _stopping, 1) == 1) return;
        var p = _process;
        _process = null;
        if (p is null) return;

        try
        {
            if (!p.HasExited)
                p.Kill(entireProcessTree: true);
        }
        catch { /* ignored */ }

        // Dispose on the thread pool so the caller isn't blocked by WaitForExit.
        _ = Task.Run(() =>
        {
            try { p.WaitForExit(3000); } catch { }
            try { p.Dispose(); } catch { }
        });
    }

    /// <summary>
    /// Synchronously stops and disposes scrcpy during application shutdown.
    /// </summary>
    public void StopSync(int timeoutMs = 1500)
    {
        if (Interlocked.Exchange(ref _stopping, 1) == 1) return;
        var p = _process;
        _process = null;
        if (p is null) return;

        try
        {
            if (!p.HasExited)
                p.Kill(entireProcessTree: true);
            p.WaitForExit(timeoutMs);
        }
        catch { }
        finally
        {
            try { p.Dispose(); } catch { }
        }
    }

    public void Dispose() => Stop();
}
