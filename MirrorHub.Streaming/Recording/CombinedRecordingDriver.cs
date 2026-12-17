using MirrorHub.Streaming.Frames;

namespace MirrorHub.Streaming.Recording;

/// <summary>What a combined recording needs to know about one mirror.</summary>
/// <param name="Frame">Its newest decoded frame, or null if it has none yet.</param>
public readonly record struct RecordingSource(int Width, int Height, DecodedFrame? Frame);

/// <summary>
/// Drives a combined recording: plan, compose, encode, one tick at a time.
/// </summary>
/// <remarks>
/// <para>
/// Separated from the timer that calls it and from the view models it reads,
/// so the awkward parts have somewhere to be tested. Those parts are all about
/// change: devices arrive and leave mid-recording, and a phone rotates and
/// comes back a different shape. The file cannot follow any of it — its
/// dimensions are fixed when the header is written — so the question is what
/// to do instead, and that is a decision worth pinning down rather than
/// discovering.
/// </para>
/// <para>
/// The answer is that the picture is planned once, from the devices present
/// when recording starts, and kept. A device that leaves goes black in its
/// place; one that arrives is not added; one that rotates is letterboxed into
/// the place it already had. Replanning would mean a new file, and a "record
/// everything" that silently split into four files whenever someone picked a
/// handset up would be worse than one that held still.
/// </para>
/// </remarks>
public sealed class CombinedRecordingDriver : IDisposable
{
    private readonly ICombinedSink _sink;
    private readonly FrameCompositor _compositor = new();

    private CombinedLayout _layout = CombinedLayout.Empty;
    private DecodedFrame?[] _frames = Array.Empty<DecodedFrame?>();
    private bool _disposed;

    /// <summary>Compositions written so far.</summary>
    public long Ticks { get; private set; }

    /// <summary>Ticks where no device had a frame, so nothing new was drawn.</summary>
    public long EmptyTicks { get; private set; }

    public bool IsRecording { get; private set; }

    /// <summary>Why it could not start, or null.</summary>
    public string? Problem { get; private set; }

    public CombinedLayout Layout => _layout;

    public CombinedRecordingDriver(ICombinedSink sink) => _sink = sink;

    /// <summary>
    /// Fixes the picture and opens the file.
    /// </summary>
    /// <returns>False when there is nothing to record or the sink refused.</returns>
    public bool Start(IReadOnlyList<RecordingSource> sources, int frameRate = 30)
    {
        if (IsRecording) return true;

        Problem = null;

        _layout = CombinedCanvas.Plan(sources.Select(s => (s.Width, s.Height)).ToList());

        if (_layout.IsEmpty)
        {
            Problem = "No device has produced a picture yet.";
            return false;
        }

        if (!_sink.Start(_layout.Width, _layout.Height, frameRate))
        {
            Problem = _sink.Problem ?? "The recording could not be started.";
            _layout = CombinedLayout.Empty;
            return false;
        }

        // Sized to the list the plan was made from, because TilePlacement.Source
        // indexes into that list. Sizing it to whatever arrives later would put
        // one device's picture under another device's name.
        _frames = new DecodedFrame?[sources.Count];

        _compositor.Resize(_layout.Width, _layout.Height);

        Ticks = 0;
        EmptyTicks = 0;
        IsRecording = true;
        return true;
    }

    /// <summary>
    /// Composes and writes one frame.
    /// </summary>
    /// <param name="sources">
    /// The mirrors, in the same order they were in at <see cref="Start"/>. A
    /// shorter list means devices have gone; a longer one means devices have
    /// arrived and the extras are ignored.
    /// </param>
    /// <param name="timestamp">Milliseconds since recording began.</param>
    /// <remarks>
    /// A device with no new frame keeps the last one it had rather than going
    /// black. A still screen produces no frames at all — Android's encoder
    /// stops when nothing changes — so blanking on a missing frame would make
    /// every idle device flicker.
    /// </remarks>
    public bool Tick(IReadOnlyList<RecordingSource> sources, long timestamp)
    {
        if (!IsRecording || _disposed) return false;

        var fresh = 0;

        for (var i = 0; i < _frames.Length; i++)
        {
            if (i >= sources.Count)
            {
                // The device is gone. Its place goes black rather than holding
                // a picture that is no longer true.
                _frames[i] = null;
                continue;
            }

            if (sources[i].Frame is { } frame)
            {
                _frames[i] = frame;
                fresh++;
            }
        }

        _compositor.Compose(_layout, _frames);

        if (fresh == 0) EmptyTicks++;

        Ticks++;
        return _sink.Write(_compositor.Canvas, _compositor.Stride, timestamp);
    }

    /// <summary>Finishes the file.</summary>
    public void Stop()
    {
        if (!IsRecording) return;

        IsRecording = false;
        _sink.Stop();
    }

    public void Dispose()
    {
        if (_disposed) return;

        Stop();
        _sink.Dispose();
        _disposed = true;
    }
}

/// <summary>
/// Where a combined recording's frames go.
/// </summary>
/// <remarks>
/// An interface so the driver's decisions — what happens when a device leaves,
/// what happens when nothing has changed — can be tested without an encoder,
/// which most builds do not have and no build agent has.
/// </remarks>
public interface ICombinedSink : IDisposable
{
    bool Start(int width, int height, int frameRate);
    bool Write(ReadOnlySpan<byte> canvas, int stride, long timestamp);
    void Stop();

    string? Problem { get; }
}

/// <summary>The real one.</summary>
public sealed class CombinedRecorderSink : ICombinedSink
{
    private readonly CombinedRecorder _recorder;

    public CombinedRecorderSink(string path) => _recorder = new CombinedRecorder(path);

    public string Path => _recorder.Path;
    public string? Problem => _recorder.Problem;
    public long FramesWritten => _recorder.FramesWritten;
    public string? EncoderName => _recorder.EncoderName;

    public bool Start(int width, int height, int frameRate) => _recorder.Start(width, height, frameRate);

    public bool Write(ReadOnlySpan<byte> canvas, int stride, long timestamp)
        => _recorder.Write(canvas, stride, timestamp);

    public void Stop() => _recorder.Stop();
    public void Dispose() => _recorder.Dispose();
}
