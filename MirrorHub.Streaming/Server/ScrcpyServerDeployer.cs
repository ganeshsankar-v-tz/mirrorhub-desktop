using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using MirrorHub.Core.Adb;
using MirrorHub.Core.Scrcpy;
using MirrorHub.Streaming.Protocol;

namespace MirrorHub.Streaming.Server;

/// <summary>
/// Pushes scrcpy-server to the device, opens the adb tunnel and starts the
/// server process.
/// </summary>
public sealed class ScrcpyServerDeployer : IDisposable
{
    private readonly AdbService _adbService;
    private readonly string _serverJarPath;
    private readonly string _serial;
    private readonly ForwardRegistry? _registry;
    private Process? _serverProcess;
    private int? _forwardedPort;
    private bool _disposed;

    public int? ForwardedPort => _forwardedPort;
    public bool IsRunning => _serverProcess is { HasExited: false };

    public event Action<string>? ServerOutput;
    public event Action<string>? ServerError;
    public event Action? ServerExited;

    /// <param name="registry">
    /// Optional. Records the forward so a crash-orphaned one can be swept next
    /// launch — nothing runs in this process when it is killed.
    /// </param>
    public ScrcpyServerDeployer(
        AdbService adbService, string serverJarPath, string serial, ForwardRegistry? registry = null)
    {
        _adbService = adbService ?? throw new ArgumentNullException(nameof(adbService));
        _serverJarPath = serverJarPath ?? throw new ArgumentNullException(nameof(serverJarPath));
        _serial = serial ?? throw new ArgumentNullException(nameof(serial));
        _registry = registry;
    }

    /// <summary>
    /// Pushes the JAR to <see cref="ScrcpyProtocol.RemoteServerPath"/>.
    /// </summary>
    /// <remarks>
    /// The destination names the file, not the directory. The bundled asset is
    /// called <c>scrcpy-server</c> with no extension (that is how scrcpy ships
    /// it), so pushing to <c>/data/local/tmp</c> would leave it under that name
    /// while the launch line sets <c>CLASSPATH=/data/local/tmp/scrcpy-server.jar</c>
    /// — the server would start and immediately die with ClassNotFoundException.
    /// </remarks>
    public async Task<bool> PushServerJarAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_serverJarPath))
            throw new FileNotFoundException("scrcpy-server JAR not found", _serverJarPath);

        var (success, output) = await _adbService.PushFileToPathAsync(
            _serial,
            _serverJarPath,
            ScrcpyProtocol.RemoteServerPath,
            ct);

        if (!success)
            ServerError?.Invoke($"Failed to push scrcpy-server: {output}");

        return success;
    }

    /// <summary>
    /// Forwards a local TCP port to the server's abstract socket.
    /// </summary>
    public async Task<int> SetupTunnelAsync(string scid, int localPort = 0, CancellationToken ct = default)
    {
        var socketName = $"localabstract:scrcpy_{scid}";

        if (localPort != 0)
        {
            await _adbService.ForwardAsync(_serial, $"tcp:{localPort}", socketName, ct);
            _forwardedPort = localPort;
            _registry?.Record(_serial, $"tcp:{localPort}");
            return localPort;
        }

        // Probing for a free port then asking adb to bind it is a race: another
        // process can take the port in between. Six devices starting at once
        // makes that likely enough to matter, so retry rather than fail the
        // session on a lost race.
        const int attempts = 8;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            var candidate = FindFreeLoopbackPort();
            var result = await _adbService.ForwardAsync(_serial, $"tcp:{candidate}", socketName, ct);

            if (!LooksLikeForwardFailure(result))
            {
                _forwardedPort = candidate;
                _registry?.Record(_serial, $"tcp:{candidate}");
                return candidate;
            }

            ServerError?.Invoke($"adb forward tcp:{candidate} failed ({result.Trim()}); retrying on another port");
        }

        throw new IOException($"Could not establish an adb forward for {_serial} after {attempts} attempts.");
    }

    private static int FindFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>
    /// adb reports forward failures on stdout/stderr with a zero exit code, so
    /// the text is all there is to go on.
    /// </summary>
    private static bool LooksLikeForwardFailure(string output)
        => output.Contains("error", StringComparison.OrdinalIgnoreCase)
        || output.Contains("cannot bind", StringComparison.OrdinalIgnoreCase)
        || output.Contains("in use", StringComparison.OrdinalIgnoreCase);

    public void LaunchServer(string adbPath, string scid, ScrcpyOptions? options)
    {
        if (_serverProcess is not null) throw new InvalidOperationException("Server process already running");

        var serverArgs = BuildServerCommandLine(scid, options);

        var psi = new ProcessStartInfo(adbPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(_serial);
        psi.ArgumentList.Add("shell");
        psi.ArgumentList.Add($"CLASSPATH={ScrcpyProtocol.RemoteServerPath} app_process / com.genymobile.scrcpy.Server {serverArgs}");

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Data)) ServerOutput?.Invoke(e.Data);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Data)) ServerError?.Invoke(e.Data);
        };
        proc.Exited += (_, _) => ServerExited?.Invoke();

        _serverProcess = proc;
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
    }

    /// <summary>
    /// Whether this stack can forward device audio. False until an audio
    /// demuxer exists — callers should say so rather than letting the user's
    /// audio setting appear to be ignored.
    /// </summary>
    public const bool AudioForwardingSupported = false;

    /// <summary>
    /// Builds the server argument list. Argument 0 is the client version, which
    /// the server compares against its own build and refuses to start on a
    /// mismatch — see <see cref="ScrcpyProtocol.ServerVersion"/>.
    /// </summary>
    public static string BuildServerCommandLine(string scid, ScrcpyOptions? options)
    {
        var list = new List<string>
        {
            ScrcpyProtocol.ServerVersion,
            $"scid={scid}",
            "tunnel_forward=true",
            "video=true",
            // Hard-coded off, and not derived from the user's audio setting.
            //
            // Every enabled stream is a socket the client MUST connect, in
            // order: DesktopConnection.open() accepts video, then audio, then
            // control, before sending anything. Asking for audio without
            // connecting an audio socket means our control socket is accepted
            // as the audio one, the server waits forever for a control socket
            // that will never come, and the session hangs with no error on
            // either side. MirrorHub.Streaming does not consume audio yet, so
            // it must not ask for it. See AudioForwardingSupported.
            "audio=false",
            "send_dummy_byte=true",
            "send_device_meta=true",
            "send_frame_meta=true",
            // send_stream_meta, not send_codec_meta: the option was renamed in
            // scrcpy 4.x when session metadata joined the codec id under the
            // same flag. An unknown key is only warned about, so the old name
            // fails silently by happening to match the default.
            "send_stream_meta=true",
            "raw_stream=false",
        };

        if (options is null)
        {
            list.Add("control=true");
            return string.Join(" ", list);
        }

        // Enforce view-only mode in the server as well as in the UI.
        list.Add($"control={(options.NoControl ? "false" : "true")}");

        if (!string.IsNullOrWhiteSpace(options.MaxSize))
            list.Add($"max_size={options.MaxSize}");

        if (!string.IsNullOrWhiteSpace(options.VideoBitRate))
            list.Add($"video_bit_rate={NormaliseBitRate(options.VideoBitRate!)}");

        if (!string.IsNullOrWhiteSpace(options.VideoCodec))
            list.Add($"video_codec={options.VideoCodec!.ToLowerInvariant()}");

        if (options.StayAwake)
            list.Add("stay_awake=true");

        if (options.NoClipboardAutosync)
            list.Add("clipboard_autosync=false");

        // TurnScreenOff is deliberately absent. There is no server option for
        // it — scrcpy implements it client-side by sending SET_DISPLAY_POWER
        // once the control socket is up, which is what ScrcpyStreamSession
        // does. The previous mapping onto power_off_on_close was a different
        // feature entirely (what happens to the screen when the session ends).

        return string.Join(" ", list);
    }

    /// <summary>
    /// The server wants a plain bit count. Settings carry the scrcpy CLI
    /// spelling ("8M", "2000K"), so expand the suffix rather than passing a
    /// value the server will fail to parse.
    /// </summary>
    internal static string NormaliseBitRate(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length < 2) return trimmed;

        var suffix = trimmed[^1];
        var digits = trimmed[..^1];

        if (!long.TryParse(digits, out var scalar)) return trimmed;

        return suffix switch
        {
            'M' or 'm' => (scalar * 1_000_000L).ToString(),
            'K' or 'k' => (scalar * 1_000L).ToString(),
            _          => trimmed,
        };
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        var proc = _serverProcess;
        _serverProcess = null;
        if (proc is not null)
        {
            try
            {
                if (!proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch { }
            try { proc.Dispose(); } catch { }
        }

        if (_forwardedPort.HasValue)
        {
            try
            {
                await _adbService.RemoveForwardAsync(_serial, $"tcp:{_forwardedPort.Value}", ct);
            }
            catch { }

            _registry?.Forget(_serial, $"tcp:{_forwardedPort.Value}");
            _forwardedPort = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // Fire-and-forget, but observed: an unobserved faulted task from a
        // finalizer-time adb call would otherwise surface as an unrelated
        // TaskScheduler.UnobservedTaskException much later.
        _ = StopAsync().ContinueWith(
            t => ServerError?.Invoke($"Error stopping scrcpy-server: {t.Exception?.GetBaseException().Message}"),
            TaskContinuationOptions.OnlyOnFaulted);
    }
}
