namespace MirrorHub.Streaming.Frames;

/// <summary>
/// Hands decoded frames from the demux thread to a renderer, dropping the
/// oldest when the renderer falls behind.
///
/// Dropping is the whole point. The video socket is a live stream with no
/// flow control we can exercise politely: if we stop reading it, the encoder
/// on the device blocks, the mirror drifts further behind real time with every
/// second, and touch input starts landing where the screen used to be. A
/// dropped frame costs one frame of smoothness; a stalled socket costs the
/// session.
///
/// So <see cref="Enqueue"/> never blocks and never runs a consumer inline —
/// <see cref="FrameAvailable"/> is raised on a dedicated pump thread. A
/// renderer that takes 80 ms per frame slows itself down, not the demuxer.
/// </summary>
public sealed class FramePipeline : IDisposable
{
    private readonly object _lock = new();
    private readonly int _maxCapacity;
    private readonly Queue<DecodedFrame> _frames;
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _pumpCts = new();
    private readonly Task? _pumpTask;
    private bool _disposed;

    private long _totalReceived;
    private long _totalDropped;
    private long _totalRendered;

    public long TotalReceived => Interlocked.Read(ref _totalReceived);
    public long TotalDropped => Interlocked.Read(ref _totalDropped);
    public long TotalRendered => Interlocked.Read(ref _totalRendered);

    /// <summary>How many frames may be buffered before the oldest is dropped.</summary>
    public int Capacity => _maxCapacity;

    /// <summary>
    /// Raised on the pump thread, never on the caller's. Handlers must marshal
    /// to a UI thread themselves.
    /// </summary>
    public event Action<DecodedFrame>? FrameAvailable;

    /// <param name="maxCapacity">
    /// Frames to buffer. 1 is lowest latency and what live mirroring wants;
    /// a larger value smooths jitter at the cost of being that many frames
    /// behind, which is only worth it for recording.
    /// </param>
    /// <param name="pumpEvents">
    /// When false, no pump thread is started and <see cref="FrameAvailable"/>
    /// never fires — for consumers that poll <see cref="TryGetLatestFrame"/> on
    /// their own render tick, and for tests.
    /// </param>
    public FramePipeline(int maxCapacity = 1, bool pumpEvents = true)
    {
        _maxCapacity = Math.Max(1, maxCapacity);
        _frames = new Queue<DecodedFrame>(_maxCapacity);

        if (pumpEvents)
            _pumpTask = Task.Run(PumpAsync);
    }

    public void Enqueue(DecodedFrame frame)
    {
        if (_disposed) return;
        Interlocked.Increment(ref _totalReceived);

        lock (_lock)
        {
            while (_frames.Count >= _maxCapacity)
            {
                _frames.Dequeue();
                Interlocked.Increment(ref _totalDropped);
            }

            _frames.Enqueue(frame);
        }

        try { _signal.Release(); }
        catch (ObjectDisposedException) { /* raced with Dispose */ }
    }

    /// <summary>
    /// Takes the newest buffered frame and discards any older ones — a
    /// renderer waking up late wants the current picture, not a backlog it
    /// would have to fast-forward through.
    /// </summary>
    public bool TryGetLatestFrame(out DecodedFrame? frame)
    {
        lock (_lock)
        {
            if (_frames.Count == 0)
            {
                frame = null;
                return false;
            }

            while (_frames.Count > 1)
            {
                _frames.Dequeue();
                Interlocked.Increment(ref _totalDropped);
            }

            frame = _frames.Dequeue();
            Interlocked.Increment(ref _totalRendered);
            return true;
        }
    }

    private async Task PumpAsync()
    {
        var ct = _pumpCts.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await _signal.WaitAsync(ct);
                if (ct.IsCancellationRequested) return;

                if (TryGetLatestFrame(out var frame) && frame is not null)
                    FrameAvailable?.Invoke(frame);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _frames.Clear();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _pumpCts.Cancel();
        try { _pumpTask?.Wait(TimeSpan.FromSeconds(2)); } catch { }

        Clear();
        _pumpCts.Dispose();
        _signal.Dispose();
    }
}
