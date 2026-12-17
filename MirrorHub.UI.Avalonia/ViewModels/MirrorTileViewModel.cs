using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MirrorHub.Core.Adb;
using MirrorHub.Core.Models;
using MirrorHub.Core.Scrcpy;
using MirrorHub.Core.Settings;
using MirrorHub.Streaming.Control;
using MirrorHub.Streaming.Decoder;
using MirrorHub.Streaming.Frames;
using MirrorHub.Streaming.Protocol;
using MirrorHub.Streaming.Recording;
using MirrorHub.Streaming.Session;
using MirrorHub.Core.Access;

namespace MirrorHub.UI.Avalonia.ViewModels;

/// <summary>
/// One mirrored device: owns its streaming session and exposes what the tile
/// binds to.
/// </summary>
public sealed partial class MirrorTileViewModel : ObservableObject, IBroadcastRecipient, IAsyncDisposable
{
    private readonly AdbService _adb;
    private readonly string _adbPath;
    private readonly string _serverJarPath;
    private ScrcpyStreamSession? _session;

    public AndroidDevice Device { get; }
    public string Serial => Device.Serial;
    public string Title => string.IsNullOrWhiteSpace(Device.Model) ? Device.Serial : Device.Model!;

    [ObservableProperty] private FramePipeline? _pipeline;
    [ObservableProperty] private ControlSocket? _controlSocket;
    [ObservableProperty] private string _status = "Idle";
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isConnecting;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private int _videoWidth;
    [ObservableProperty] private int _videoHeight;

    private RecordingSession? _recording;
    private DateTime _recordingStartedUtc;

    [ObservableProperty] private bool _isRecording;
    [ObservableProperty] private bool _isRecordingPaused;
    [ObservableProperty] private string? _recordingElapsed;


    /// <summary>Where the recording is being written, once one has started.</summary>
    public string? RecordingPath => _recording?.Segments.FirstOrDefault();

    /// <summary>Rolling log for the spike harness — decode and drop counters, server output.</summary>
    public ObservableCollection<string> Log { get; } = new();

    public MirrorTileViewModel(AndroidDevice device, AdbService adb, string adbPath, string serverJarPath)
    {
        Device = device;
        _adb = adb;
        _adbPath = adbPath;
        _serverJarPath = serverJarPath;
    }

    public async Task StartAsync(ScrcpyOptions? options, CancellationToken ct = default)
    {
        if (_session is not null) return;

        IsConnecting = true;
        Error = null;
        Status = "Starting…";

        // maxCapacity 1: live mirroring wants the newest frame, and anything
        // buffered is latency we would have to pay back on every gesture.
        var pipeline = new FramePipeline(maxCapacity: 1);
        var session = new ScrcpyStreamSession(
            _adb, _adbPath, _serverJarPath, Serial,
            new FFmpegVideoDecoder(),
            pipeline,
            ReconnectPolicy.Default,
            App.ForwardRegistry);

        session.LogMessage += Append;
        session.SessionError += ex => Append($"error: {ex.Message}");
        session.Reconnecting += attempt => OnUi(() => Status = $"Reconnecting (attempt {attempt})…");
        session.ReconnectFailed += () => OnUi(() =>
        {
            IsConnected = false;
            Status = "Disconnected";
            Error = "The device stopped responding and could not be reconnected.";
        });

        session.VideoSizeChanged += size => OnUi(() =>
        {
            VideoWidth = size.Width;
            VideoHeight = size.Height;
            Status = $"{size.Width}×{size.Height}";
        });

        session.SessionConnected += _ => OnUi(() =>
        {
            IsConnected = true;
            IsConnecting = false;
            ControlSocket = session.Control;
        });

        session.SessionDisconnected += () => OnUi(() =>
        {
            IsConnected = false;
            Status = "Disconnected";
        });

        // Kept as it goes past, rather than taken from the pipeline on demand.
        // TryGetLatestFrame dequeues, so a second caller would be stealing
        // frames from the renderer and both would stutter. FrameAvailable is
        // multicast and every subscriber sees the same frame.
        pipeline.FrameAvailable += frame => LatestFrame = frame;

        _session = session;
        Pipeline = pipeline;

        try
        {
            await session.StartAsync(options, ct);
        }
        catch (Exception ex)
        {
            // StartAsync already tore the half-built session down; all that is
            // left is to say why and let the user retry.
            IsConnecting = false;
            IsConnected = false;
            Status = "Failed";
            Error = ex.Message;

            _session = null;
            Pipeline = null;
            pipeline.Dispose();
            session.Dispose();
        }
    }

    // --- Recording ----------------------------------------------------------

    /// <summary>
    /// Starts writing this device's video to disk.
    /// </summary>
    /// <remarks>
    /// Taps the encoded packets rather than the decoded frames: the phone has
    /// already produced H.264, so recording costs a file write rather than an
    /// encode. See <see cref="RecordingSession"/>.
    /// </remarks>
    public void StartRecording(RecordingSettings settings)
    {
        if (_recording is not null || _session is null) return;

        var size = _session.VideoSize;
        var codec = _session.Metadata?.CodecId;
        if (size is null || codec is null)
        {
            Append("Cannot record before the video has started.");
            return;
        }

        var path = RecordingPaths.ForDevice(settings, Title);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        _recording = new RecordingSession(
            path,
            requestKeyFrame: () => _ = RequestKeyFrameAsync());

        _recording.Configure(codec.Value, size.Width, size.Height);
        _session.VideoPacketReceived += OnRecordPacket;
        _session.VideoSizeChanged += OnRecordingVideoSizeChanged;

        _recording.Start();
        _recordingStartedUtc = DateTime.UtcNow;
        IsRecording = true;
        IsRecordingPaused = false;

        Append($"Recording to {path}");
    }

    public void PauseRecording()
    {
        if (_recording is null || IsRecordingPaused) return;

        _recording.Pause();
        IsRecordingPaused = true;
    }

    public void ResumeRecording()
    {
        if (_recording is null || !IsRecordingPaused) return;

        _recording.Resume();
        IsRecordingPaused = false;
    }

    /// <summary>Ends the recording and returns the files it produced.</summary>
    public IReadOnlyList<string> StopRecording()
    {
        if (_recording is null) return Array.Empty<string>();

        if (_session is not null)
        {
            _session.VideoPacketReceived -= OnRecordPacket;
            _session.VideoSizeChanged -= OnRecordingVideoSizeChanged;
        }

        _recording.Stop();
        var segments = _recording.Segments.ToList();
        var total = _recording.TotalDuration;

        _recording.Dispose();
        _recording = null;

        IsRecording = false;
        IsRecordingPaused = false;
        RecordingElapsed = null;

        var length = total.ToString(@"mm\:ss");
        Append($"Recorded {StatusLabels.Files(segments.Count)}, {length}");
        return segments;
    }

    private void OnRecordPacket(VideoPacket packet) => _recording?.Offer(packet);

    /// <summary>
    /// A rotation changes the frame size, which a container cannot express
    /// mid-stream.
    /// </summary>
    /// <remarks>
    /// The segment is closed and a new one opened at the new size, so the
    /// recording becomes parts rather than a single file whose second half is
    /// stretched. The device sends fresh parameter sets with the restart, which
    /// is exactly what the next segment needs.
    /// </remarks>
    private void OnRecordingVideoSizeChanged(SessionMetadata size)
    {
        if (_recording is null || _session?.Metadata is null) return;

        var wasPaused = IsRecordingPaused;

        _recording.Pause();
        _recording.Configure(_session.Metadata.CodecId, size.Width, size.Height);

        if (!wasPaused) _recording.Resume();
    }

    private async Task RequestKeyFrameAsync()
    {
        var socket = ControlSocket;
        if (socket is null) return;

        try { await socket.ResetVideoAsync(); }
        catch (ObjectDisposedException) { }
        catch (IOException) { }
    }

    /// <summary>How long the recording has been running, for the tile to show.</summary>
    public void TickRecordingElapsed()
    {
        if (!IsRecording) return;

        RecordingElapsed = (DateTime.UtcNow - _recordingStartedUtc).ToString(@"mm\:ss");
    }

    public async Task StopAsync()
    {
        StopRecording();

        var session = _session;
        _session = null;

        ControlSocket = null;
        IsConnected = false;
        IsConnecting = false;
        Status = "Idle";

        if (session is null) return;

        await session.StopAsync();
        session.Dispose();

        var pipeline = Pipeline;
        Pipeline = null;
        pipeline?.Dispose();
    }

    /// <summary>Frames received, dropped and rendered — the spike's raw numbers.</summary>
    public string Counters => Pipeline is { } p
        ? $"in {p.TotalReceived} · dropped {p.TotalDropped} · shown {p.TotalRendered}"
        : "—";

    // --- Tile toolbar -------------------------------------------------------

    [RelayCommand] private Task Home()       => SendKeyAsync(AndroidKeyCodes.Home);
    [RelayCommand] private Task Back()       => SendKeyAsync(AndroidKeyCodes.Back);
    [RelayCommand] private Task Recents()    => SendKeyAsync(AndroidKeyCodes.AppSwitch);
    [RelayCommand] private Task VolumeUp()   => SendKeyAsync(AndroidKeyCodes.VolumeUp);
    [RelayCommand] private Task VolumeDown() => SendKeyAsync(AndroidKeyCodes.VolumeDown);
    [RelayCommand] private Task Power()      => SendKeyAsync(AndroidKeyCodes.Power);

    [RelayCommand]
    private Task Notifications() => WithControl(c => c.ExpandNotificationPanelAsync());

    [RelayCommand]
    private Task Rotate() => WithControl(c => c.RotateDeviceAsync());

    /// <summary>
    /// Blanks the device's own screen while mirroring continues — the phone on
    /// the desk stays dark and its battery lasts.
    /// </summary>
    [RelayCommand]
    private Task ScreenOff() => WithControl(c => c.SetDisplayPowerAsync(false));

    [RelayCommand]
    private Task ScreenOn() => WithControl(c => c.SetDisplayPowerAsync(true));

    /// <summary>
    /// Saves the current frame straight from the pipeline.
    /// </summary>
    /// <remarks>
    /// The old build shelled out to <c>adb exec-out screencap</c> and waited a
    /// second or more for a PNG to come back over USB. We already hold the
    /// pixels, so a screenshot is a file write — and it captures exactly what
    /// the user is looking at, rather than whatever the device shows by the
    /// time the shell command runs.
    /// </remarks>
    [RelayCommand]
    private void Screenshot()
    {
        if (Pipeline is null) return;
        if (!Pipeline.TryGetLatestFrame(out var frame) || frame is null)
        {
            Append("No frame to capture yet.");
            return;
        }

        LastFrameForCapture = frame;
        ScreenshotRequested?.Invoke(frame);
    }

    /// <summary>The frame a screenshot request captured, for the view to encode and save.</summary>
    public DecodedFrame? LastFrameForCapture { get; private set; }

    /// <summary>
    /// The most recent decoded frame, whether or not anything asked for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What a combined recording composes. Written from the pipeline's pump
    /// thread and read from the recording timer, so it is a plain reference
    /// assignment and nothing more — torn reads are not possible for a
    /// reference, and the worst outcome is composing the frame from a
    /// millisecond ago.
    /// </para>
    /// <para>
    /// Not an <c>[ObservableProperty]</c>. It changes sixty times a second per
    /// device and nothing binds to it; raising a change notification that
    /// often would put the UI thread to work for no one.
    /// </para>
    /// </remarks>
    public DecodedFrame? LatestFrame { get; private set; }

    /// <summary>
    /// Raised when the user asks for a screenshot. The view handles it, because
    /// PNG encoding is the UI framework's job and this type stays portable.
    /// </summary>
    public event Action<DecodedFrame>? ScreenshotRequested;

    /// <summary>
    /// Sends one Android key to this device.
    /// </summary>
    /// <remarks>
    /// Public so the window can route a Ctrl+Alt chord to whichever tile has
    /// the stage, without the shell needing to know which of the tile's own
    /// commands corresponds to a keycode.
    /// </remarks>
    public Task SendDeviceKeyAsync(int keyCode) => SendKeyAsync(keyCode);

    private Task SendKeyAsync(int keyCode)
        => WithControl(c => c.SendKeyClickAsync(keyCode));

    /// <summary>
    /// Runs a control-socket action, tolerating the socket having gone away.
    /// </summary>
    /// <remarks>
    /// Every one of these is reachable from a button the user can press while
    /// the device is being unplugged, so a disposed socket is an ordinary
    /// outcome rather than an error worth surfacing.
    /// </remarks>
    private async Task WithControl(Func<ControlSocket, Task> action)
    {
        var socket = ControlSocket;
        if (socket is null) return;

        try { await action(socket); }
        catch (ObjectDisposedException) { }
        catch (IOException) { }
        catch (OperationCanceledException) { }
    }

    private void Append(string message) => OnUi(() =>
    {
        Log.Add(message);
        // Bounded: server output is chatty and this is a diagnostic pane, not
        // a record.
        while (Log.Count > 200) Log.RemoveAt(0);
    });

    /// <summary>
    /// Session events arrive on socket and pool threads, never the UI thread.
    /// </summary>
    private static void OnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
