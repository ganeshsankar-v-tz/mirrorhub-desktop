using System.Diagnostics;
using System.IO;
using Serilog;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.Mathematics;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Storage.Streams;

namespace MirrorHub.App.Recording;

/// <summary>
/// Records one region of a window to a single MP4 — used for "record every
/// device in one video", where the region is the tile grid and each tile is an
/// embedded scrcpy window owned by another process.
///
/// Windows.Graphics.Capture is what makes that possible: it captures the DWM
/// composition of the window, so the hardware-rendered scrcpy children appear
/// in the frames. A GDI/BitBlt capture of the same window returns black for
/// them.
///
/// Pipeline: capture frame pool -> crop into a persistent GPU buffer ->
/// MediaStreamSource pulls copies of that buffer as D3D surfaces ->
/// MediaTranscoder encodes H.264 into the MP4.
/// </summary>
public sealed class PageRecorder : IAsyncDisposable
{
    /// <summary>Whether this Windows build supports the capture API at all.</summary>
    public static bool IsSupported
    {
        get
        {
            try { return GraphicsCaptureSession.IsSupported(); }
            catch { return false; }
        }
    }

    public string OutputPath { get; }
    public bool IsRunning => _running;
    public bool IsPaused => _paused;

    /// <summary>
    /// Video length recorded so far — i.e. wall-clock time minus everything
    /// spent paused, so it matches the duration of the finished file.
    /// </summary>
    public TimeSpan RecordedDuration => _paused
        ? _pauseStartedAt - _pausedTotal
        : _clock.Elapsed - _pausedTotal;

    /// <summary>Raised (off the UI thread) if capture dies on its own.</summary>
    public event Action<string>? Failed;

    private readonly int _fps;
    private readonly TimeSpan _frameInterval;
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _frameReady = new(false);
    private readonly Stopwatch _clock = new();

    // Crop origin inside the captured window, in physical pixels. Volatile
    // because the UI thread refreshes it while capture threads read it (the
    // grid can move when tiles are added or the window is resized).
    private volatile int _cropX;
    private volatile int _cropY;
    // Fixed once StartAsync has clamped them to the captured window; the
    // encoder's frame size cannot change mid-file.
    private int _width;
    private int _height;

    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private ID3D11Texture2D? _buffer;       // latest cropped frame, dest-sized
    private IDirect3DDevice? _runtimeDevice;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private SizeInt32 _poolSize;

    private MediaStreamSource? _mss;
    private IRandomAccessStream? _stream;
    private Task? _transcodeTask;

    // Narration. Null means the file has no audio track at all, which is what
    // every recording was before: the profile's Audio was set to null outright.
    private readonly VoiceCapture? _voice;
    private AudioStreamDescriptor? _audioDescriptor;
    private TimeSpan _audioPosition = TimeSpan.Zero;

    /// <summary>
    /// How far the audio track may trail the picture before the gap is filled
    /// with silence. Silence is only ever manufactured to catch up — inserting
    /// it whenever the microphone has nothing ready yet would run the audio
    /// clock ahead of the speaker.
    /// </summary>
    private static readonly TimeSpan AudioLag = TimeSpan.FromMilliseconds(120);

    /// <summary>Length of one manufactured silence buffer.</summary>
    private static readonly TimeSpan SilenceChunk = TimeSpan.FromMilliseconds(20);

    private volatile bool _running;
    private volatile bool _stopping;
    private bool _haveFrame;

    // Pause is implemented by withholding samples instead of splitting the
    // file: the sample clock subtracts the paused span, so the recording stays
    // a single MP4 with the pause cut out rather than a set of segments.
    private volatile bool _paused;
    private TimeSpan _pausedTotal = TimeSpan.Zero;
    private TimeSpan _pauseStartedAt = TimeSpan.Zero;

    /// <param name="width">Crop width in physical pixels (forced even for H.264).</param>
    /// <param name="voice">
    /// An already-running microphone capture to mux in as the audio track, or
    /// null for a silent recording. It is handed over: this recorder stops and
    /// disposes it along with everything else.
    /// </param>
    public PageRecorder(string outputPath, int width, int height, int fps = 30,
        VoiceCapture? voice = null)
    {
        OutputPath = outputPath;
        _width = MakeEven(width);
        _height = MakeEven(height);
        _fps = Math.Clamp(fps, 5, 60);
        _frameInterval = TimeSpan.FromSeconds(1.0 / _fps);
        _voice = voice;
    }

    /// <summary>Whether this recording is capturing a voice track.</summary>
    public bool HasVoice => _voice is not null;

    /// <summary>
    /// Silences the narration without interrupting it. The audio track keeps
    /// running, so the muted stretch takes up the time it really took instead
    /// of being cut out of the file.
    /// </summary>
    public bool IsVoiceMuted
    {
        get => _voice?.IsMuted == true;
        set { if (_voice is not null) _voice.IsMuted = value; }
    }

    // H.264 requires even dimensions.
    private static int MakeEven(int value) => Math.Max(2, value - (value % 2));

    /// <summary>
    /// Starts capturing <paramref name="hwnd"/>, cropped to the rectangle whose
    /// top-left is (<paramref name="cropX"/>, <paramref name="cropY"/>) in
    /// window-relative physical pixels.
    /// </summary>
    public async Task StartAsync(IntPtr hwnd, int cropX, int cropY)
    {
        if (_running) throw new InvalidOperationException("Already recording");
        if (!IsSupported)
            throw new NotSupportedException(
                "Screen capture needs Windows 10 version 1903 or newer.");

        _cropX = cropX;
        _cropY = cropY;

        _device = D3D11.D3D11CreateDevice(
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport);
        _context = _device.ImmediateContext;
        _runtimeDevice = CaptureInterop.CreateRuntimeDevice(_device);

        _item = CaptureInterop.CreateItemForWindow(hwnd);
        _item.Closed += (_, _) => Fail("The recorded window was closed.");
        _poolSize = _item.Size;

        // Clamp the frame to what the capture surface actually provides, so the
        // encoded video is always fully covered by real pixels instead of
        // carrying a black margin wherever the crop overhangs.
        _width = MakeEven(Math.Min(_width, _poolSize.Width - cropX));
        _height = MakeEven(Math.Min(_height, _poolSize.Height - cropY));
        if (_width < 64 || _height < 64)
            throw new InvalidOperationException(
                $"Recording area is too small ({_width}x{_height}).");

        _buffer = _device.CreateTexture2D(new Texture2DDescription
        {
            Format = Vortice.DXGI.Format.B8G8R8A8_UNorm,
            Width = (uint)_width,
            Height = (uint)_height,
            ArraySize = 1,
            MipLevels = 1,
            SampleDescription = new Vortice.DXGI.SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None,
        });

        _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _runtimeDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _poolSize);
        _framePool.FrameArrived += OnFrameArrived;

        _session = _framePool.CreateCaptureSession(_item);
        try { _session.IsCursorCaptureEnabled = false; }
        catch (Exception ex) { Log.Debug(ex, "IsCursorCaptureEnabled not applied"); }

        await StartEncoderAsync();

        _session.StartCapture();
        _clock.Restart();
        _running = true;

        Log.Information(
            "Page recording started: {Path} crop={X},{Y} size={W}x{H} @{Fps}fps window={WindowW}x{WindowH}",
            OutputPath, cropX, cropY, _width, _height, _fps, _poolSize.Width, _poolSize.Height);
    }

    private async Task StartEncoderAsync()
    {
        var dir = Path.GetDirectoryName(OutputPath)!;
        Directory.CreateDirectory(dir);

        // StorageFile rather than a FileStream: MediaTranscoder needs an
        // IRandomAccessStream, and .NET no longer bridges the two.
        var folder = await StorageFolder.GetFolderFromPathAsync(dir);
        var file = await folder.CreateFileAsync(
            Path.GetFileName(OutputPath), CreationCollisionOption.ReplaceExisting);
        _stream = await file.OpenAsync(FileAccessMode.ReadWrite);

        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);

        // No microphone means no audio track, exactly as before: this is a
        // recording of a screen, and an empty track is worse than none.
        profile.Audio = _voice is null
            ? null
            : AudioEncodingProperties.CreateAac(
                VoiceCapture.SampleRate, VoiceCapture.Channels, 128_000);

        profile.Video.Width = (uint)_width;
        profile.Video.Height = (uint)_height;
        profile.Video.FrameRate.Numerator = (uint)_fps;
        profile.Video.FrameRate.Denominator = 1;
        profile.Video.Bitrate = EstimateBitrate();

        var descriptor = new VideoStreamDescriptor(
            VideoEncodingProperties.CreateUncompressed(
                MediaEncodingSubtypes.Bgra8, (uint)_width, (uint)_height));

        if (_voice is not null)
            _audioDescriptor = new AudioStreamDescriptor(VoiceCapture.PcmEncoding());

        _mss = (_audioDescriptor is null
            ? new MediaStreamSource(descriptor)
            : new MediaStreamSource(descriptor, _audioDescriptor));
        _mss.BufferTime = TimeSpan.Zero;
        _mss.Starting += (_, args) => args.Request.SetActualStartPosition(TimeSpan.Zero);
        _mss.SampleRequested += OnSampleRequested;
        // Fires if Media Foundation tears the stream down on its own — the
        // signal that withholding samples during a pause was not tolerated.
        _mss.Closed += (_, args) =>
        {
            if (_running)
                Log.Warning("Page recording: media source closed early ({Reason})",
                    args.Request.Reason);
        };

        var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
        var prepared = await transcoder.PrepareMediaStreamSourceTranscodeAsync(
            _mss, _stream, profile);
        if (!prepared.CanTranscode)
            throw new InvalidOperationException(
                $"Cannot encode {_width}x{_height} MP4: {prepared.FailureReason}");

        // Runs until the sample source reports end-of-stream from Stop().
        _transcodeTask = prepared.TranscodeAsync().AsTask();
    }

    private uint EstimateBitrate()
    {
        // ~0.1 bit per pixel per frame keeps UI recordings sharp without
        // producing gigabyte files for a multi-device grid.
        var bits = (long)(_width * _height * _fps * 0.1);
        return (uint)Math.Clamp(bits, 2_000_000, 40_000_000);
    }

    /// <summary>
    /// Suspends recording. Frames stop being encoded, and the time spent paused
    /// is skipped in the output. Returns false if not applicable right now.
    /// </summary>
    public bool Pause()
    {
        if (!_running || _paused || _stopping) return false;
        _pauseStartedAt = _clock.Elapsed;
        _paused = true;

        // Anything the microphone captured but the encoder has not taken yet
        // belongs to the moment the user pressed pause. Keeping it would play
        // back across the join, after the picture has already moved on.
        _voice?.Discard();

        Log.Information("Page recording paused at {Duration}", RecordedDuration);
        return true;
    }

    /// <summary>Continues a paused recording into the same file.</summary>
    public bool Resume()
    {
        if (!_running || !_paused || _stopping) return false;
        _pausedTotal += _clock.Elapsed - _pauseStartedAt;
        _paused = false;
        _frameReady.Set();
        Log.Information("Page recording resumed at {Duration} (paused total {Paused})",
            RecordedDuration, _pausedTotal);
        return true;
    }

    /// <summary>
    /// Updates where the recorded region sits inside the window. Called from the
    /// UI thread while recording, since only it can measure WPF elements.
    /// </summary>
    public void UpdateCropOrigin(int cropX, int cropY)
    {
        _cropX = cropX;
        _cropY = cropY;
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool pool, object sender)
    {
        if (_stopping) return;
        if (_paused)
        {
            // Drain without processing so the pool keeps recycling buffers.
            using var skipped = pool.TryGetNextFrame();
            return;
        }

        try
        {
            using var frame = pool.TryGetNextFrame();
            if (frame is null) return;

            var content = frame.ContentSize;
            using var source = CaptureInterop.GetTexture(frame.Surface);

            lock (_gate)
            {
                if (_context is null || _buffer is null) return;

                // Clamp the crop to what the window currently provides: it can
                // be smaller mid-resize, and copying outside the source is a
                // hard failure.
                var x = Math.Clamp(_cropX, 0, Math.Max(0, content.Width - 1));
                var y = Math.Clamp(_cropY, 0, Math.Max(0, content.Height - 1));
                var w = Math.Min(_width, content.Width - x);
                var h = Math.Min(_height, content.Height - y);
                if (w <= 0 || h <= 0) return;

                if (w < _width || h < _height)
                {
                    // Partial frame: black out first so no stale pixels survive
                    // in the uncovered margin.
                    using var rtv = _device!.CreateRenderTargetView(_buffer);
                    _context.ClearRenderTargetView(rtv, new Color4(0f, 0f, 0f, 1f));
                }

                _context.CopySubresourceRegion(
                    _buffer, 0, 0, 0, 0, source, 0,
                    new Box(x, y, 0, x + w, y + h, 1));
                _haveFrame = true;
            }

            _frameReady.Set();

            if (content.Width != _poolSize.Width || content.Height != _poolSize.Height)
            {
                // Window resized: re-point the pool so later frames aren't clipped.
                _poolSize = content;
                pool.Recreate(_runtimeDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    2, _poolSize);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Page recording: frame processing failed");
        }
    }

    private void OnSampleRequested(
        MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
    {
        if (_audioDescriptor is not null
            && ReferenceEquals(args.Request.StreamDescriptor, _audioDescriptor))
        {
            ProvideAudioSample(args.Request);
            return;
        }

        var deferral = args.Request.GetDeferral();
        try
        {
            var texture = NextSampleTexture();
            if (texture is null)
            {
                args.Request.Sample = null; // end of stream -> finishes the file
                return;
            }

            var surface = CaptureInterop.CreateRuntimeSurface(texture);
            var sample = MediaStreamSample.CreateFromDirect3D11Surface(surface, RecordedDuration);
            sample.Duration = _frameInterval;
            sample.Processed += (_, _) =>
            {
                surface.Dispose();
                texture.Dispose();
            };
            args.Request.Sample = sample;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Page recording: sample request failed");
            args.Request.Sample = null;
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>
    /// Produces the next frame to encode, pacing to the target frame rate. A
    /// static UI produces no capture callbacks, so the newest buffer is re-sent
    /// instead of stalling the encoder (which would truncate the video).
    /// </summary>
    private ID3D11Texture2D? NextSampleTexture()
    {
        while (!_stopping)
        {
            // While paused we simply don't satisfy the request. The encoder
            // waits, so nothing is written for the paused span.
            if (_paused || !_haveFrame)
            {
                _frameReady.Wait(200);
                continue;
            }

            // Pace: sleep off whatever is left of this frame's slot.
            var slack = _frameInterval - (RecordedDuration - _lastSampleAt);
            if (slack > TimeSpan.Zero) Thread.Sleep(slack);
            if (_stopping || _paused) continue;

            lock (_gate)
            {
                if (_device is null || _context is null || _buffer is null) return null;

                var copy = _device.CreateTexture2D(_buffer.Description);
                _context.CopyResource(copy, _buffer);
                _lastSampleAt = RecordedDuration;
                _frameReady.Reset();
                return copy;
            }
        }
        return null;
    }

    private TimeSpan _lastSampleAt = TimeSpan.Zero;

    /// <summary>
    /// Hands the encoder the next stretch of narration.
    ///
    /// Timed from the samples written rather than from the clock, so the audio
    /// track is exactly as long as the audio in it — which is what keeps it
    /// lined up with a video whose own timestamps skip every paused span.
    /// </summary>
    private void ProvideAudioSample(MediaStreamSourceSampleRequest request)
    {
        var deferral = request.GetDeferral();
        try
        {
            var pcm = NextAudioBytes();
            if (pcm is null)
            {
                request.Sample = null; // end of stream
                return;
            }

            var writer = new DataWriter();
            writer.WriteBytes(pcm);

            var duration = DurationOf(pcm.Length);
            var sample = MediaStreamSample.CreateFromBuffer(writer.DetachBuffer(), _audioPosition);
            sample.Duration = duration;
            _audioPosition += duration;

            request.Sample = sample;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Page recording: audio sample request failed");
            request.Sample = null;
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>
    /// The next buffer of narration: whatever the microphone has produced, or
    /// silence once the audio track has fallen measurably behind the picture.
    /// Never blocks indefinitely — a microphone that has gone quiet must not be
    /// able to stall the video encoder with it.
    /// </summary>
    private byte[]? NextAudioBytes()
    {
        while (true)
        {
            if (_stopping)
            {
                // The encoder keeps taking video for a moment after the stop,
                // so ending the audio the instant it is asked for leaves the
                // track short of the picture. Padded to the last frame's
                // timestamp instead, so the two finish together.
                return _audioPosition < _lastSampleAt ? Silence() : null;
            }

            if (_paused)
            {
                // Nothing is written while paused, for audio as for video, so
                // the pause is absent from the file rather than silent in it.
                _frameReady.Wait(100);
                continue;
            }

            var pcm = _voice?.TryDequeue();
            if (pcm is not null && pcm.Length > 0) return pcm;

            if (_audioPosition + AudioLag < RecordedDuration) return Silence();

            Thread.Sleep(5);
        }
    }

    private static TimeSpan DurationOf(int byteCount) => TimeSpan.FromSeconds(
        byteCount / (double)(VoiceCapture.BitsPerSample / 8 * VoiceCapture.Channels * VoiceCapture.SampleRate));

    private static byte[] Silence() =>
        new byte[(int)(SilenceChunk.TotalSeconds * VoiceCapture.SampleRate)
                 * (int)(VoiceCapture.BitsPerSample / 8 * VoiceCapture.Channels)];

    private void Fail(string message)
    {
        if (!_running) return;
        Log.Warning("Page recording failed: {Message}", message);
        Failed?.Invoke(message);
    }

    /// <summary>
    /// Ends the recording and waits for the encoder to write the MP4 trailer.
    /// Returns the output path, or null when nothing usable was produced.
    /// </summary>
    public async Task<string?> StopAsync()
    {
        if (!_running) return null;
        _running = false;
        _stopping = true;
        _frameReady.Set();

        try { _session?.Dispose(); } catch { }
        try
        {
            if (_framePool is not null) _framePool.FrameArrived -= OnFrameArrived;
            _framePool?.Dispose();
        }
        catch { }

        if (_transcodeTask is not null)
        {
            try
            {
                // The encoder drains queued samples first; it has always been
                // well under a second in practice, so this cap only guards
                // against a wedged Media Foundation pipeline.
                await Task.WhenAny(_transcodeTask, Task.Delay(TimeSpan.FromSeconds(15)));
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Page recording: transcode did not finish cleanly");
            }
        }

        await DisposeAsync();

        var ok = File.Exists(OutputPath) && new FileInfo(OutputPath).Length > 1024;
        Log.Information("Page recording stopped: {Path} ok={Ok} size={Size}",
            OutputPath, ok, ok ? new FileInfo(OutputPath).Length : 0);
        return ok ? OutputPath : null;
    }

    public async ValueTask DisposeAsync()
    {
        _stopping = true;
        _frameReady.Set();

        try { _session?.Dispose(); } catch { }
        _session = null;
        try { _framePool?.Dispose(); } catch { }
        _framePool = null;
        _item = null;

        if (_mss is not null) _mss.SampleRequested -= OnSampleRequested;
        _mss = null;
        _audioDescriptor = null;

        // Released before the stream, so the microphone is let go even if
        // flushing the file throws.
        if (_voice is not null) await _voice.DisposeAsync();

        // Releasing the stream is what flushes the MP4 index to disk.
        try { _stream?.Dispose(); } catch { }
        _stream = null;

        lock (_gate)
        {
            try { _buffer?.Dispose(); } catch { }
            _buffer = null;
            try { _runtimeDevice?.Dispose(); } catch { }
            _runtimeDevice = null;
            try { _context?.Dispose(); } catch { }
            _context = null;
            try { _device?.Dispose(); } catch { }
            _device = null;
        }

        _frameReady.Dispose();
        await Task.CompletedTask;
    }
}
