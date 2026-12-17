using MirrorHub.Streaming.Protocol;

namespace MirrorHub.Streaming.Recording;

/// <summary>Writes encoded packets somewhere. Abstracted so the segment rules can be tested.</summary>
public interface IPacketSink : IDisposable
{
    string Path { get; }
    long PacketsWritten { get; }
    TimeSpan Duration { get; }

    bool Start(uint codecId, int width, int height, ReadOnlySpan<byte> extradata);
    void Write(VideoPacket packet);
    void Stop();
}

/// <summary>
/// One recording, across however many times it is paused.
/// </summary>
/// <remarks>
/// <para>
/// Pausing closes the file and resuming opens the next one, so a paused
/// recording lands on disk as <c>name.mp4</c>, <c>name_part2.mp4</c> and so
/// on. That is the shape <see cref="Core.Models.RecordingSegments"/> already
/// understands, and matching it is what lets the gallery present the parts as
/// one recording rather than several unrelated ones.
/// </para>
/// <para>
/// A new segment cannot simply continue mid-stream: H.264 is only decodable
/// from a key frame, so each file waits for one before it writes anything.
/// Starting at an arbitrary packet produces a file whose opening seconds are
/// grey blocks.
/// </para>
/// </remarks>
public sealed class RecordingSession : IDisposable
{
    private readonly Func<string, IPacketSink> _open;
    private readonly Action? _requestKeyFrame;
    private readonly string _firstPath;
    private readonly List<string> _segments = new();

    private IPacketSink? _sink;
    private byte[]? _extradata;
    private uint _codecId;
    private int _width;
    private int _height;
    private bool _waitingForKeyFrame;
    private bool _disposed;

    /// <param name="firstPath">Where the first segment goes, e.g. <c>Pixel_2026-09-25.mp4</c>.</param>
    /// <param name="open">Creates a sink for a path. Injected so the rules are testable.</param>
    /// <param name="requestKeyFrame">
    /// Asks the device to restart its encoder, which makes it emit fresh
    /// parameter sets and a key frame.
    /// </param>
    /// <remarks>
    /// <paramref name="requestKeyFrame"/> is what makes pause and resume usable.
    /// A segment can only begin on a key frame, and an Android encoder emits
    /// them on its own schedule — seconds apart, and not at all while the
    /// screen is still. Without asking, "resume" records nothing until the
    /// device happens to produce one, which looks exactly like a broken button.
    /// scrcpy's RESET_VIDEO exists for this.
    /// </remarks>
    public RecordingSession(
        string firstPath,
        Func<string, IPacketSink>? open = null,
        Action? requestKeyFrame = null)
    {
        _firstPath = firstPath;
        _open = open ?? (static path => new PacketRecorder(path));
        _requestKeyFrame = requestKeyFrame;
    }

    public bool IsRecording => _sink is not null;
    public bool IsPaused { get; private set; }

    /// <summary>Files written so far, including the one in progress.</summary>
    public IReadOnlyList<string> Segments => _segments;

    /// <summary>Total across every segment — what "how long was that recording" means.</summary>
    public TimeSpan TotalDuration { get; private set; }

    /// <summary>
    /// Records the stream parameters. Must be called before any packet.
    /// </summary>
    public void Configure(uint codecId, int width, int height)
    {
        _codecId = codecId;
        _width = width;
        _height = height;
    }

    /// <summary>
    /// Begins recording. Nothing is written until the next key frame arrives.
    /// </summary>
    public void Start()
    {
        if (_disposed || IsRecording) return;

        IsPaused = false;
        _waitingForKeyFrame = true;
        _requestKeyFrame?.Invoke();
    }

    /// <summary>
    /// Ends the current file. Resuming starts the next segment.
    /// </summary>
    public void Pause()
    {
        if (!IsRecording) return;

        CloseCurrent();
        IsPaused = true;
    }

    public void Resume()
    {
        if (_disposed || IsRecording || !IsPaused) return;

        IsPaused = false;
        _waitingForKeyFrame = true;
        _requestKeyFrame?.Invoke();
    }

    /// <summary>Ends the recording for good.</summary>
    public void Stop()
    {
        CloseCurrent();
        IsPaused = false;
        _waitingForKeyFrame = false;
    }

    /// <summary>
    /// Offers a packet to the recording.
    /// </summary>
    /// <remarks>
    /// Config packets are kept rather than written: every segment needs its own
    /// copy as the stream's parameter sets, and a device that rotates mid-
    /// recording sends a new one.
    /// </remarks>
    public void Offer(VideoPacket packet)
    {
        if (_disposed) return;

        if (packet.IsConfig)
        {
            _extradata = packet.Data;
            return;
        }

        if (_waitingForKeyFrame)
        {
            // Nothing to declare a stream with yet, or nowhere decodable to
            // begin from.
            if (_extradata is null || !packet.IsKeyFrame) return;

            if (!OpenNextSegment()) return;
            _waitingForKeyFrame = false;
        }

        _sink?.Write(packet);
    }

    private bool OpenNextSegment()
    {
        var path = _segments.Count == 0
            ? _firstPath
            : Core.Models.RecordingSegments.PartPath(_firstPath, _segments.Count + 1);

        var sink = _open(path);

        if (!sink.Start(_codecId, _width, _height, _extradata))
        {
            sink.Dispose();
            return false;
        }

        _sink = sink;
        _segments.Add(path);
        return true;
    }

    private void CloseCurrent()
    {
        if (_sink is null) return;

        _sink.Stop();
        TotalDuration += _sink.Duration;

        // A segment that never received a packet is an empty file nobody wants
        // in their recordings folder.
        if (_sink.PacketsWritten == 0)
        {
            _segments.Remove(_sink.Path);
            TryDelete(_sink.Path);
        }

        _sink.Dispose();
        _sink = null;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;

        Stop();
        _disposed = true;
    }
}
