using System.Net.Sockets;
using MirrorHub.Core.Adb;
using MirrorHub.Core.Scrcpy;
using MirrorHub.Streaming.Control;
using MirrorHub.Streaming.Decoder;
using MirrorHub.Streaming.Demuxer;
using MirrorHub.Streaming.Frames;
using MirrorHub.Streaming.Protocol;
using MirrorHub.Streaming.Server;

namespace MirrorHub.Streaming.Session;

/// <summary>
/// One mirroring session for one device: deploys and launches scrcpy-server,
/// connects the video and control sockets, and drives packets through a
/// decoder into a <see cref="FramePipeline"/>.
/// </summary>
public sealed class ScrcpyStreamSession : IDisposable
{
    private readonly AdbService _adbService;
    private readonly string _adbPath;
    private readonly string _serverJarPath;
    private readonly string _serial;
    private readonly IVideoDecoder _decoder;
    private readonly FramePipeline _framePipeline;
    private readonly List<DecodedFrame> _decodeScratch = new(4);
    private readonly ReconnectPolicy _reconnectPolicy;
    private readonly ForwardRegistry? _forwardRegistry;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private ScrcpyServerDeployer? _deployer;
    private TcpClient? _videoClient;
    private TcpClient? _controlClient;
    private VideoDemuxer? _demuxer;
    private ControlSocket? _controlSocket;
    private CancellationTokenSource? _sessionCts;
    private Task? _demuxTask;
    private Task? _controlReceiveTask;
    private Task? _reconnectTask;
    private CancellationTokenSource? _reconnectCts;
    private ScrcpyOptions? _lastOptions;
    private CancellationToken _callerToken = CancellationToken.None;
    private uint _codecId;
    private volatile bool _stopping;
    private volatile bool _shutdown;
    private bool _disposed;

    public string Serial => _serial;

    /// <summary>Device name and codec, available once the session has connected.</summary>
    public DeviceMetadata? Metadata { get; private set; }

    /// <summary>
    /// Current encoded video size. Changes when the device rotates — bind to
    /// <see cref="VideoSizeChanged"/> rather than reading this once.
    /// </summary>
    public SessionMetadata? VideoSize { get; private set; }

    public FramePipeline Pipeline => _framePipeline;
    public ControlSocket? Control => _controlSocket;
    public bool IsConnected => _videoClient is { Connected: true };

    public event Action<DeviceMetadata>? SessionConnected;

    /// <summary>
    /// Raised when the stream ends for a reason other than a caller-initiated
    /// <see cref="StopAsync"/> — device unplugged, server killed, adb tunnel
    /// lost. Not raised on an orderly stop, so a handler can use it to drive
    /// reconnect without having to distinguish the two itself.
    /// </summary>
    public event Action? SessionDisconnected;

    /// <summary>The rotation signal. Fires at connect and on every encoder restart.</summary>
    public event Action<SessionMetadata>? VideoSizeChanged;

    /// <summary>Raised before each reconnect attempt, with the 1-based attempt number.</summary>
    public event Action<int>? Reconnecting;

    /// <summary>Raised when the reconnect policy has been exhausted and the session is finished.</summary>
    public event Action? ReconnectFailed;

    public event Action<DecodedFrame>? FrameReady;

    /// <summary>
    /// Every encoded packet, before it reaches the decoder.
    /// </summary>
    /// <remarks>
    /// This is what recording taps. The device has already produced H.264, so
    /// a recorder writes these straight to a container rather than taking
    /// decoded frames and encoding them again — which would cost a core per
    /// device and lose quality for nothing.
    ///
    /// Config packets are included: a recorder needs the parameter sets to
    /// declare its stream, and without them the file is unplayable.
    /// </remarks>
    public event Action<VideoPacket>? VideoPacketReceived;
    public event Action<Exception>? SessionError;
    public event Action<string>? LogMessage;

    /// <param name="decoder">
    /// Required. There is deliberately no default: the only decoder that could
    /// serve as one is <see cref="SoftwarePassthroughDecoder"/>, which renders
    /// grey rectangles and would turn a missing-FFmpeg misconfiguration into a
    /// session that looks alive and shows nothing.
    /// </param>
    public ScrcpyStreamSession(
        AdbService adbService,
        string adbPath,
        string serverJarPath,
        string serial,
        IVideoDecoder decoder,
        FramePipeline? pipeline = null,
        ReconnectPolicy? reconnectPolicy = null,
        ForwardRegistry? forwardRegistry = null)
    {
        _adbService = adbService ?? throw new ArgumentNullException(nameof(adbService));
        _adbPath = adbPath ?? throw new ArgumentNullException(nameof(adbPath));
        _serverJarPath = serverJarPath ?? throw new ArgumentNullException(nameof(serverJarPath));
        _serial = serial ?? throw new ArgumentNullException(nameof(serial));
        _decoder = decoder ?? throw new ArgumentNullException(nameof(decoder));
        _framePipeline = pipeline ?? new FramePipeline();
        _reconnectPolicy = reconnectPolicy ?? ReconnectPolicy.Default;
        _forwardRegistry = forwardRegistry;

        _framePipeline.FrameAvailable += frame => FrameReady?.Invoke(frame);
    }

    public async Task StartAsync(ScrcpyOptions? options = null, CancellationToken ct = default)
    {
        if (IsConnected) throw new InvalidOperationException("Session already connected");

        // Remembered so a reconnect reproduces the same session rather than
        // silently dropping the caller's caps and codec choice.
        _lastOptions = options;
        _callerToken = ct;

        await ConnectAsync(options, ct);
    }

    private async Task ConnectAsync(ScrcpyOptions? options, CancellationToken ct)
    {
        _stopping = false;
        _sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sessionToken = _sessionCts.Token;

        // The scid names the abstract socket, so it has to be unique across
        // concurrent sessions on the same host. The server parses it as hex and
        // rejects negatives, hence the positive range.
        var scid = Random.Shared.Next(1, int.MaxValue).ToString("x8");
        LogMessage?.Invoke($"Starting scrcpy streaming session for {_serial} (scid={scid})");

        _deployer = new ScrcpyServerDeployer(_adbService, _serverJarPath, _serial, _forwardRegistry);
        _deployer.ServerOutput += msg => LogMessage?.Invoke($"[server-out] {msg}");
        _deployer.ServerError += msg => LogMessage?.Invoke($"[server-err] {msg}");
        _deployer.ServerExited += () =>
        {
            LogMessage?.Invoke("scrcpy-server process exited");
            // Task.Run, not a bare discard: this runs from the demux task's own
            // finally and from an adb process-exit callback, and the handler
            // awaits those very tasks while tearing down. Hopping to the pool
            // keeps it from re-entering the thing it is waiting for.
            if (!_stopping) _ = Task.Run(HandleUnexpectedDisconnectAsync);
        };

        try
        {
            if (!await _deployer.PushServerJarAsync(sessionToken))
                throw new IOException($"Could not push scrcpy-server to {_serial}.");

            var port = await _deployer.SetupTunnelAsync(scid, 0, sessionToken);
            LogMessage?.Invoke($"Tunnel established on 127.0.0.1:{port}");

            _deployer.LaunchServer(_adbPath, scid, options);

            var controlEnabled = options is null || !options.NoControl;

            // Every socket is connected before a single byte is read, and the
            // order matters: the server accepts video, then audio, then
            // control, on the same abstract socket.
            //
            // The "before a byte is read" half is not a preference — it is a
            // deadlock otherwise. DesktopConnection.open() performs all of its
            // accepts up front and only then sends the device metadata, so a
            // client that connects the video socket and immediately blocks
            // reading metadata is waiting for a server that is itself blocked
            // accepting the control socket the client has not opened yet.
            // Nothing times out; both sides simply stop.
            //
            // expectDummyByte: the server writes one byte on the first socket
            // it accepts, which is the only reliable signal that it is really
            // there. See the method's remarks.
            _videoClient = await ConnectSocketWithRetryAsync(port, 30, sessionToken, expectDummyByte: true);
            _demuxer = new VideoDemuxer(_videoClient.GetStream());

            if (controlEnabled)
            {
                // No retry and no greeting: the server is provably up by now —
                // it just sent the dummy byte — and it is already waiting in
                // accept() for exactly this connection.
                _controlClient = await ConnectSocketWithRetryAsync(port, 10, sessionToken);
                _controlSocket = new ControlSocket(_controlClient.GetStream());
            }

            // Sockets are all up, so the server has left accept() and started
            // sending. Safe to read.
            Metadata = await _demuxer.ReadMetadataHeaderAsync(hasDummyByte: false, sessionToken);
            _codecId = Metadata.CodecId;

            VideoSize = await _demuxer.ReadFirstSessionMetadataAsync(sessionToken);
            LogMessage?.Invoke(
                $"Device metadata: {Metadata.DeviceName}, {Metadata.CodecName}, {VideoSize.Width}x{VideoSize.Height}");

            if (!_decoder.Initialize(_codecId, VideoSize.Width, VideoSize.Height))
                throw new NotSupportedException(
                    $"No decoder available for {Metadata.CodecName}. Check that the FFmpeg libraries are present.");

            if (_controlSocket is not null)
            {
                // The device blocks writing clipboard messages if nobody reads
                // them, which stalls the control socket in both directions.
                _controlReceiveTask = Task.Run(() => _controlSocket.ReceiveLoopAsync(sessionToken), sessionToken);
            }

            _demuxer.PacketReceived += OnPacketReceived;
            _demuxer.SessionMetadataChanged += OnSessionMetadataChanged;

            _demuxTask = Task.Run(async () =>
            {
                try
                {
                    await _demuxer.RunAsync(sessionToken);
                }
                catch (Exception ex) when (!_stopping)
                {
                    SessionError?.Invoke(ex);
                }
                finally
                {
                    // Task.Run, not a bare discard: this runs from the demux task's own
            // finally and from an adb process-exit callback, and the handler
            // awaits those very tasks while tearing down. Hopping to the pool
            // keeps it from re-entering the thing it is waiting for.
            if (!_stopping) _ = Task.Run(HandleUnexpectedDisconnectAsync);
                }
            }, sessionToken);

            // scrcpy has no server-side turn-screen-off option: the client asks
            // for it over the control channel once connected, which is why this
            // happens here and not in the launch arguments.
            if (controlEnabled && options is { TurnScreenOff: true } && _controlSocket is not null)
                await _controlSocket.SetDisplayPowerAsync(false, sessionToken);

            VideoSizeChanged?.Invoke(VideoSize);
            SessionConnected?.Invoke(Metadata);
        }
        catch
        {
            // A half-built session leaves an adb forward and a server process
            // on the device. Tear them down before the exception escapes.
            await StopInternalAsync(notifyDisconnected: false);
            throw;
        }
    }

    private void OnPacketReceived(VideoPacket packet)
    {
        VideoPacketReceived?.Invoke(packet);

        try
        {
            _decodeScratch.Clear();
            _decoder.DecodePacket(packet, _decodeScratch);

            foreach (var frame in _decodeScratch)
                _framePipeline.Enqueue(frame);
        }
        catch (Exception ex)
        {
            SessionError?.Invoke(ex);
        }
    }

    /// <summary>
    /// The device rotated (or was resized). The encoder has restarted and will
    /// re-send a config packet, so the decoder is rebuilt at the new size and
    /// the pipeline is cleared — a frame from the previous orientation would
    /// otherwise be presented into a surface that has already been re-laid out.
    /// </summary>
    private void OnSessionMetadataChanged(SessionMetadata session)
    {
        VideoSize = session;
        LogMessage?.Invoke($"Video size changed to {session.Width}x{session.Height}");

        try
        {
            _framePipeline.Clear();

            if (!_decoder.Initialize(_codecId, session.Width, session.Height))
                SessionError?.Invoke(new NotSupportedException(
                    $"Could not re-initialise the decoder at {session.Width}x{session.Height}."));
        }
        catch (Exception ex)
        {
            SessionError?.Invoke(ex);
        }

        VideoSizeChanged?.Invoke(session);
    }

    /// <summary>
    /// The session ended without anyone asking it to. Tears down what is left
    /// and, if the policy allows, tries to bring it back.
    /// </summary>
    /// <remarks>
    /// Reached from two places that can race — the demux loop finishing and the
    /// adb process exiting are usually the same event observed twice — so the
    /// lifecycle lock plus the <see cref="_stopping"/> flag make the second
    /// arrival a no-op rather than a second teardown or a duplicate reconnect.
    /// </remarks>
    private async Task HandleUnexpectedDisconnectAsync()
    {
        if (_disposed || _shutdown) return;

        await _lifecycleLock.WaitAsync();
        try
        {
            // The demux loop ending and the adb process exiting are usually the
            // same event seen twice. _stopping is already set by the first
            // arrival's teardown, so the second one falls out here.
            if (_stopping || _disposed || _shutdown) return;

            await StopInternalAsync(notifyDisconnected: true);

            if (_reconnectPolicy.MaxAttempts <= 0) return;
            if (_callerToken.IsCancellationRequested || _shutdown) return;

            _reconnectCts?.Dispose();
            _reconnectCts = CancellationTokenSource.CreateLinkedTokenSource(_callerToken);
            _reconnectTask = ReconnectLoopAsync(_reconnectCts.Token);
        }
        catch (Exception ex)
        {
            SessionError?.Invoke(ex);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task ReconnectLoopAsync(CancellationToken ct)
    {
        for (var attempt = 1; attempt <= _reconnectPolicy.MaxAttempts && !_shutdown; attempt++)
        {
            var delay = _reconnectPolicy.DelayFor(attempt);
            LogMessage?.Invoke(
                $"Reconnecting to {_serial} in {delay.TotalSeconds:0.#}s (attempt {attempt} of {_reconnectPolicy.MaxAttempts})");

            try
            {
                await Task.Delay(delay, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_disposed || _shutdown || ct.IsCancellationRequested) return;

            Reconnecting?.Invoke(attempt);

            try
            {
                await ConnectAsync(_lastOptions, ct);
                LogMessage?.Invoke($"Reconnected to {_serial}");
                return;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                LogMessage?.Invoke($"Reconnect attempt {attempt} failed: {ex.Message}");
            }
        }

        if (_shutdown) return;

        LogMessage?.Invoke($"Giving up on {_serial} after {_reconnectPolicy.MaxAttempts} reconnect attempts");
        ReconnectFailed?.Invoke();
    }

    /// <summary>
    /// Opens a socket through the adb forward, retrying until the server is
    /// really there.
    /// </summary>
    /// <param name="expectDummyByte">
    /// Read the server's one-byte greeting before treating the connection as
    /// established.
    /// </param>
    /// <remarks>
    /// <para>
    /// A successful TCP connect proves nothing here. adb accepts on the
    /// forwarded port the moment the forward exists, then tries to open the
    /// abstract socket on the device — and if the server has not created it
    /// yet, adb closes the connection it just accepted. So every attempt
    /// "succeeds" and hands back a socket that is already dead, which surfaces
    /// much later as an unexplained end-of-stream while reading metadata.
    /// </para>
    /// <para>
    /// That is exactly what <c>send_dummy_byte</c> is for: the server writes
    /// one byte on the first socket it accepts precisely so the client can read
    /// it and tell a real connection from adb's optimistic accept. Reading it
    /// here is what makes the retry loop mean anything.
    /// </para>
    /// </remarks>
    private static async Task<TcpClient> ConnectSocketWithRetryAsync(
        int port, int maxAttempts, CancellationToken ct, bool expectDummyByte = false)
    {
        for (var i = 0; i < maxAttempts; i++)
        {
            ct.ThrowIfCancellationRequested();
            var client = new TcpClient();

            try
            {
                await client.ConnectAsync("127.0.0.1", port, ct);

                if (!expectDummyByte) return client;

                if (await TryReadGreetingAsync(client, ct)) return client;
            }
            catch (SocketException)
            {
                // Refused outright — the forward is not up yet.
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // The dummy-byte read timed out; treat as not-yet-ready.
            }
            catch (IOException)
            {
                // adb closed the connection after accepting it.
            }
            catch
            {
                client.Dispose();
                throw;
            }

            client.Dispose();
            await Task.Delay(150, ct);
        }

        throw new TimeoutException($"Failed to connect to scrcpy socket on port {port} after {maxAttempts} attempts");
    }

    /// <summary>
    /// Waits briefly for the server's one-byte greeting.
    /// </summary>
    /// <remarks>
    /// Raced against a timer rather than cancelled with a token, because
    /// <c>NetworkStream.ReadAsync</c> does not reliably honour cancellation
    /// once the read is in flight — the token is checked going in and then the
    /// socket read blocks regardless. A connection that adb accepts and then
    /// neither feeds nor closes would hang startup indefinitely. Disposing the
    /// client is what actually aborts the read.
    /// </remarks>
    private static async Task<bool> TryReadGreetingAsync(TcpClient client, CancellationToken ct)
    {
        var greeting = new byte[1];
        var read = client.GetStream().ReadAsync(greeting, ct).AsTask();

        var finished = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(2), ct));

        if (!ReferenceEquals(finished, read))
        {
            // Timed out. The caller disposes the client, which aborts the read;
            // observe the resulting fault so it is not raised as unhandled.
            _ = read.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
            return false;
        }

        return await read == 1;
    }

    /// <summary>
    /// Stops the session for good. Cancels any reconnect in flight and
    /// suppresses further attempts — <see cref="SessionDisconnected"/> is not
    /// raised, because this is the orderly path.
    /// </summary>
    public async Task StopAsync()
    {
        _shutdown = true;

        // Cancel the backoff sleep before taking the lock: a reconnect waiting
        // out a 30-second delay holds nothing, but it would otherwise keep the
        // caller here until it woke up.
        try { _reconnectCts?.Cancel(); } catch (ObjectDisposedException) { }

        await _lifecycleLock.WaitAsync();
        try
        {
            var pending = _reconnectTask;
            _reconnectTask = null;
            if (pending is not null)
            {
                try { await pending.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            }

            await StopInternalAsync(notifyDisconnected: false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task StopInternalAsync(bool notifyDisconnected)
    {
        _stopping = true;

        if (_sessionCts is not null && !_sessionCts.IsCancellationRequested)
        {
            try { _sessionCts.Cancel(); } catch (ObjectDisposedException) { }
        }

        if (_demuxer is not null)
        {
            _demuxer.PacketReceived -= OnPacketReceived;
            _demuxer.SessionMetadataChanged -= OnSessionMetadataChanged;
        }

        // Dispose the sockets before awaiting the loops: a blocking read only
        // observes cancellation once the underlying stream is closed.
        _controlSocket?.Dispose();
        _controlSocket = null;
        _controlClient?.Dispose();
        _controlClient = null;

        _demuxer?.Dispose();
        _demuxer = null;
        _videoClient?.Dispose();
        _videoClient = null;

        foreach (var task in new[] { _demuxTask, _controlReceiveTask })
        {
            if (task is null) continue;
            try { await task.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
        }

        _demuxTask = null;
        _controlReceiveTask = null;

        if (_deployer is not null)
        {
            await _deployer.StopAsync();
            _deployer.Dispose();
            _deployer = null;
        }

        _decoder.Flush();
        _framePipeline.Clear();

        _sessionCts?.Dispose();
        _sessionCts = null;

        if (notifyDisconnected) SessionDisconnected?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;

        // Set _shutdown before _disposed so a disconnect racing us takes the
        // "stop trying" path rather than the "object is gone" one.
        _shutdown = true;
        _disposed = true;

        try { StopAsync().GetAwaiter().GetResult(); } catch { }

        _decoder.Dispose();
        _framePipeline.Dispose();
        _reconnectCts?.Dispose();
        _lifecycleLock.Dispose();
    }
}
