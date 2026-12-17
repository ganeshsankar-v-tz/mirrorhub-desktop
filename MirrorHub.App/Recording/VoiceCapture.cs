using System.Runtime.InteropServices;
using Serilog;
using Windows.Foundation;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Media.Render;

namespace MirrorHub.App.Recording;

/// <summary>
/// The default microphone, as a queue of 16-bit PCM buffers for the encoder.
///
/// This is the narration half of "record all devices to one video". The
/// combined recorder writes what the mirrors show; without this it wrote it
/// silently, which makes a walkthrough of a device into a silent film of
/// someone else's hands.
///
/// It is deliberately separable from the recording. A microphone can be absent,
/// in use, or blocked outright by the Windows privacy setting for desktop
/// applications, and none of those is a reason to refuse to record a screen —
/// so every failure here ends as "no voice on this one", never as a failed
/// recording. Once running, a microphone that stops delivering is padded with
/// silence rather than allowed to stall the encoder.
/// </summary>
public sealed class VoiceCapture : IAsyncDisposable
{
    /// <summary>
    /// Mono at 48 kHz. Narration, not music: a second channel would double the
    /// data to say the same thing twice.
    /// </summary>
    public const uint SampleRate = 48_000;
    public const uint Channels = 1;
    public const uint BitsPerSample = 16;

    private const int BytesPerSample = (int)(BitsPerSample / 8) * (int)Channels;

    /// <summary>
    /// How much recorded-but-unencoded audio to hold. The encoder drains this
    /// continuously; anything beyond a couple of seconds means it has stopped
    /// asking, and keeping the audio would only grow the backlog.
    /// </summary>
    private static readonly TimeSpan MaxBacklog = TimeSpan.FromSeconds(2);

    private readonly object _gate = new();
    private readonly Queue<byte[]> _queue = new();
    private int _queuedBytes;

    private AudioGraph? _graph;
    private AudioDeviceInputNode? _input;
    private AudioFrameOutputNode? _output;
    private bool _started;

    /// <summary>
    /// Silences the microphone without ending the capture. Muting rather than
    /// stopping is what keeps the audio track the same length as the video:
    /// the silence occupies the time it actually took.
    /// </summary>
    public bool IsMuted { get; set; }

    private VoiceCapture() { }

    /// <summary>
    /// Starts capturing, or explains why it could not. Never throws: the caller
    /// is about to record a screen either way.
    /// </summary>
    public static async Task<(VoiceCapture? Capture, string? Error)> TryStartAsync()
    {
        var capture = new VoiceCapture();
        try
        {
            var error = await capture.StartAsync();
            if (error is not null)
            {
                await capture.DisposeAsync();
                return (null, error);
            }
            return (capture, null);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Voice capture could not start");
            await capture.DisposeAsync();
            return (null, ex.Message);
        }
    }

    private async Task<string?> StartAsync()
    {
        var settings = new AudioGraphSettings(AudioRenderCategory.Media)
        {
            QuantumSizeSelectionMode = QuantumSizeSelectionMode.LowestLatency,

            // AudioGraph works in 32-bit float internally; asking for the shape
            // we want here is what makes every frame arrive mono at 48 kHz
            // instead of at whatever the device happens to prefer.
            EncodingProperties = FloatEncoding(),
        };

        var graph = await AudioGraph.CreateAsync(settings);
        if (graph.Status != AudioGraphCreationStatus.Success)
            return Explain(graph.Status);

        _graph = graph.Graph;

        var input = await _graph.CreateDeviceInputNodeAsync(MediaCategory.Speech, FloatEncoding());
        if (input.Status != AudioDeviceNodeCreationStatus.Success)
            return Explain(input.Status);

        _input = input.DeviceInputNode;
        _output = _graph.CreateFrameOutputNode(FloatEncoding());
        _input.AddOutgoingConnection(_output);

        _graph.QuantumStarted += OnQuantumStarted;
        _graph.Start();
        _started = true;

        Log.Information("Voice capture started: {Rate}Hz mono, quantum {Samples} samples",
            SampleRate, _graph.SamplesPerQuantum);
        return null;
    }

    private static AudioEncodingProperties FloatEncoding()
    {
        var properties = AudioEncodingProperties.CreatePcm(SampleRate, Channels, 32);
        properties.Subtype = MediaEncodingSubtypes.Float;
        return properties;
    }

    /// <summary>The shape of the buffers <see cref="TryDequeue"/> hands out.</summary>
    public static AudioEncodingProperties PcmEncoding()
        => AudioEncodingProperties.CreatePcm(SampleRate, Channels, BitsPerSample);

    private static string Explain(AudioGraphCreationStatus status) => status switch
    {
        AudioGraphCreationStatus.DeviceNotAvailable => "no microphone is available",
        AudioGraphCreationStatus.FormatNotSupported => "the microphone does not support 48 kHz mono",
        _ => "the audio engine could not be started",
    };

    private static string Explain(AudioDeviceNodeCreationStatus status) => status switch
    {
        AudioDeviceNodeCreationStatus.DeviceNotAvailable => "no microphone is available",

        // The usual cause, and the one worth naming precisely: Windows blocks
        // desktop applications from the microphone by a single switch, and a
        // bare "access denied" sends people hunting through MirrorHub's own
        // settings for a permission it does not own.
        AudioDeviceNodeCreationStatus.AccessDenied =>
            "Windows is blocking microphone access — turn on Settings ▸ Privacy ▸ Microphone ▸ "
            + "\"Let desktop apps access your microphone\"",

        AudioDeviceNodeCreationStatus.FormatNotSupported => "the microphone does not support 48 kHz mono",
        _ => "the microphone could not be opened",
    };

    // ----- Capture ----------------------------------------------------------

    private void OnQuantumStarted(AudioGraph sender, object args)
    {
        var output = _output;
        if (output is null) return;

        try
        {
            using var frame = output.GetFrame();
            var pcm = ToPcm16(frame);
            if (pcm is null || pcm.Length == 0) return;

            lock (_gate)
            {
                // Drop the oldest rather than the newest: if the encoder has
                // stopped draining, the useful audio is the audio nearest to
                // now, and an unbounded queue is a leak with a nicer name.
                while (_queuedBytes > MaxBacklog.TotalSeconds * SampleRate * BytesPerSample
                       && _queue.Count > 0)
                {
                    _queuedBytes -= _queue.Dequeue().Length;
                }

                _queue.Enqueue(pcm);
                _queuedBytes += pcm.Length;
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Voice capture: dropped a quantum");
        }
    }

    /// <summary>
    /// Converts one graph quantum from the float samples AudioGraph produces to
    /// the signed 16-bit PCM the MP4 audio track is described in, honouring the
    /// mute by writing silence of the same length.
    /// </summary>
    private byte[]? ToPcm16(AudioFrame frame)
    {
        using var buffer = frame.LockBuffer(AudioBufferAccessMode.Read);
        using var reference = buffer.CreateReference();

        ((IMemoryBufferByteAccess)reference).GetBuffer(out var data, out var capacity);
        if (data == IntPtr.Zero || capacity == 0) return null;

        var floats = new float[capacity / sizeof(float)];
        Marshal.Copy(data, floats, 0, floats.Length);

        var pcm = new byte[floats.Length * 2];
        if (IsMuted) return pcm;   // zeroed: silence, not a gap

        for (var i = 0; i < floats.Length; i++)
        {
            // Clamped, because the graph's float samples are not guaranteed to
            // stay inside [-1, 1] and wrapping a loud syllable turns it into a
            // click.
            var sample = (short)(Math.Clamp(floats[i], -1f, 1f) * short.MaxValue);
            pcm[i * 2] = (byte)(sample & 0xFF);
            pcm[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }
        return pcm;
    }

    /// <summary>
    /// The next captured buffer, or null when nothing has arrived yet. The
    /// caller pads with silence rather than waiting — an encoder blocked on a
    /// microphone that has gone quiet would stall the video too.
    /// </summary>
    public byte[]? TryDequeue()
    {
        lock (_gate)
        {
            if (_queue.Count == 0) return null;
            var next = _queue.Dequeue();
            _queuedBytes -= next.Length;
            return next;
        }
    }

    /// <summary>Discards anything captured but not yet encoded — used on pause.</summary>
    public void Discard()
    {
        lock (_gate)
        {
            _queue.Clear();
            _queuedBytes = 0;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_graph is not null)
            {
                _graph.QuantumStarted -= OnQuantumStarted;
                if (_started) _graph.Stop();
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Voice capture: stop failed");
        }

        try { _input?.Dispose(); } catch { }
        try { _output?.Dispose(); } catch { }
        try { _graph?.Dispose(); } catch { }

        _input = null;
        _output = null;
        _graph = null;
        _started = false;

        Discard();
        await Task.CompletedTask;
    }

    /// <summary>
    /// The raw bytes behind an <see cref="Windows.Media.AudioBuffer"/>.
    ///
    /// WinRT exposes audio frames only as an IMemoryBuffer, whose contents are
    /// reachable through this COM interface and nothing else — there is no
    /// managed accessor to use instead.
    /// </summary>
    [ComImport]
    [Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMemoryBufferByteAccess
    {
        void GetBuffer(out IntPtr buffer, out uint capacity);
    }
}
