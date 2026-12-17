using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using MirrorHub.Streaming.Control;
using MirrorHub.Streaming.Frames;
using MirrorHub.Streaming.Protocol;

namespace MirrorHub.UI.Avalonia.Controls;

/// <summary>
/// Presents decoded frames and turns pointer input back into device events.
///
/// This is what replaces <c>MirrorHost</c>. The old control owned a native
/// window and asked Windows to reparent scrcpy's SDL window into it; this one
/// owns nothing but a bitmap. Everything that made the old one fragile — the
/// resize watchdog, the DPI workaround, the off-screen launch position, the
/// first-frame grace timer — was a consequence of driving a foreign window we
/// did not control, and none of it has an equivalent here.
/// </summary>
public class MirrorSurface : Control
{
    public static readonly StyledProperty<FramePipeline?> PipelineProperty =
        AvaloniaProperty.Register<MirrorSurface, FramePipeline?>(nameof(Pipeline));

    public static readonly StyledProperty<ControlSocket?> ControlSocketProperty =
        AvaloniaProperty.Register<MirrorSurface, ControlSocket?>(nameof(ControlSocket));

    public static readonly StyledProperty<bool> IsInputEnabledProperty =
        AvaloniaProperty.Register<MirrorSurface, bool>(nameof(IsInputEnabled), defaultValue: true);

    public static readonly StyledProperty<IBrush?> LetterboxBrushProperty =
        AvaloniaProperty.Register<MirrorSurface, IBrush?>(nameof(LetterboxBrush), Brushes.Black);

    /// <summary>The frame source. Setting it re-subscribes.</summary>
    public FramePipeline? Pipeline
    {
        get => GetValue(PipelineProperty);
        set => SetValue(PipelineProperty, value);
    }

    /// <summary>Where pointer and keyboard input goes. Null means view-only.</summary>
    public ControlSocket? ControlSocket
    {
        get => GetValue(ControlSocketProperty);
        set => SetValue(ControlSocketProperty, value);
    }

    public bool IsInputEnabled
    {
        get => GetValue(IsInputEnabledProperty);
        set => SetValue(IsInputEnabledProperty, value);
    }

    public IBrush? LetterboxBrush
    {
        get => GetValue(LetterboxBrushProperty);
        set => SetValue(LetterboxBrushProperty, value);
    }

    private WriteableBitmap? _bitmap;
    private int _bitmapWidth;
    private int _bitmapHeight;
    private int _frameWidth;
    private int _frameHeight;
    private FrameLayout _layout = FrameLayout.Empty;
    private bool _pointerDown;

    /// <summary>
    /// The newest frame, waiting to be copied into the bitmap on the UI thread.
    /// Overwritten rather than queued: if the UI thread has not caught up, the
    /// frame it missed is already stale and the pipeline has newer.
    /// </summary>
    private DecodedFrame? _pendingFrame;

    /// <summary>0 or 1 — an int because Interlocked cannot swap a bool.</summary>
    private int _renderQueued;

    static MirrorSurface()
    {
        AffectsRender<MirrorSurface>(LetterboxBrushProperty);
        FocusableProperty.OverrideDefaultValue<MirrorSurface>(true);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == PipelineProperty)
        {
            if (change.OldValue is FramePipeline old) old.FrameAvailable -= OnFrameAvailable;
            if (change.NewValue is FramePipeline added) added.FrameAvailable += OnFrameAvailable;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        // The pipeline outlives the control — a tile can be moved in the visual
        // tree, or the window closed while the session keeps running — so the
        // handler has to come off explicitly or the control is kept alive by it.
        if (Pipeline is { } pipeline) pipeline.FrameAvailable -= OnFrameAvailable;

        _bitmap?.Dispose();
        _bitmap = null;
    }

    /// <summary>
    /// Called on the pipeline's pump thread, not the UI thread.
    /// </summary>
    private void OnFrameAvailable(DecodedFrame frame)
    {
        Volatile.Write(ref _pendingFrame, frame);

        // One posted callback at a time. Posting per frame would queue 60
        // callbacks a second per device onto a UI thread that is already the
        // bottleneck, and the queue would only ever grow.
        if (Interlocked.Exchange(ref _renderQueued, 1) == 1) return;

        Dispatcher.UIThread.Post(ApplyPendingFrame, DispatcherPriority.Render);
    }

    private void ApplyPendingFrame()
    {
        Volatile.Write(ref _renderQueued, 0);

        var frame = Interlocked.Exchange(ref _pendingFrame, null);
        if (frame is null) return;

        if (frame.Format != FramePixelFormat.Bgra32) return;

        EnsureBitmap(frame.Width, frame.Height);
        if (_bitmap is null) return;

        using (var locked = _bitmap.Lock())
        {
            var rowBytes = Math.Min(frame.Stride, locked.RowBytes);

            if (frame.Stride == locked.RowBytes)
            {
                // Fast path: strides agree, so the whole image is one copy.
                global::System.Runtime.InteropServices.Marshal.Copy(
                    frame.Data, 0, locked.Address, rowBytes * frame.Height);
            }
            else
            {
                // Avalonia pads rows to its own alignment, which need not match
                // what the scaler produced. Copy row by row rather than
                // assuming — a mismatched stride shears the picture diagonally.
                for (var y = 0; y < frame.Height; y++)
                {
                    global::System.Runtime.InteropServices.Marshal.Copy(
                        frame.Data,
                        y * frame.Stride,
                        locked.Address + y * locked.RowBytes,
                        rowBytes);
                }
            }
        }

        var sizeChanged = frame.Width != _frameWidth || frame.Height != _frameHeight;
        _frameWidth = frame.Width;
        _frameHeight = frame.Height;

        if (sizeChanged) InvalidateMeasure();
        InvalidateVisual();
    }

    private void EnsureBitmap(int width, int height)
    {
        if (_bitmap is not null && _bitmapWidth == width && _bitmapHeight == height) return;

        _bitmap?.Dispose();

        // Unpremultiplied: the decoder writes opaque BGRA with alpha 255, and
        // asking for premultiplied would have Avalonia reinterpret rather than
        // convert it.
        _bitmap = new WriteableBitmap(
            new PixelSize(width, height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Unpremul);

        _bitmapWidth = width;
        _bitmapHeight = height;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_frameWidth <= 0 || _frameHeight <= 0) return default;

        // Report the aspect ratio so a grid cell can give us a sensible shape,
        // but never demand the frame's native pixel size — six 1080x2400 tiles
        // would ask for a window taller than any monitor.
        var aspect = _frameWidth / (double)_frameHeight;

        var width = availableSize.Width;
        var height = availableSize.Height;

        if (double.IsInfinity(width) && double.IsInfinity(height)) return default;
        if (double.IsInfinity(width)) return new Size(height * aspect, height);
        if (double.IsInfinity(height)) return new Size(width, width / aspect);

        var fit = FrameLayout.Fit(width, height, _frameWidth, _frameHeight);
        return new Size(fit.Width, fit.Height);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);

        if (LetterboxBrush is { } brush)
            context.FillRectangle(brush, bounds);

        if (_bitmap is null || _frameWidth <= 0 || _frameHeight <= 0) return;

        _layout = FrameLayout.Fit(bounds.Width, bounds.Height, _frameWidth, _frameHeight);
        if (_layout.IsEmpty) return;

        context.DrawImage(
            _bitmap,
            new Rect(0, 0, _frameWidth, _frameHeight),
            new Rect(_layout.X, _layout.Y, _layout.Width, _layout.Height));
    }

    // --- Input --------------------------------------------------------------

    /// <summary>
    /// Raised on a double-click, for the shell to expand this tile.
    /// </summary>
    /// <remarks>
    /// The gesture reaches the device as well, which is deliberate — it is what
    /// the WPF build does and what its tooltip promises. Swallowing the taps
    /// would make a double-click on a phone behave differently inside MirrorHub
    /// than on the phone itself.
    /// </remarks>
    public event EventHandler? ExpandRequested;

    protected override void OnDoubleTapped(TappedEventArgs e)
    {
        base.OnDoubleTapped(e);
        ExpandRequested?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!CanSendInput) return;

        var point = e.GetPosition(this);

        // A press on the letterbox bar is not a press on the phone, so it is
        // dropped rather than clamped to the nearest edge.
        if (!_layout.TryMapToFrame(point.X, point.Y, _frameWidth, _frameHeight, out var x, out var y))
            return;

        _pointerDown = true;
        e.Pointer.Capture(this);
        Focus();

        Send(ScrcpyProtocol.MotionActionDown, x, y);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_pointerDown || !CanSendInput) return;

        var point = e.GetPosition(this);

        // Clamped, not dropped: a drag that leaves the video must keep
        // reporting, or the release never arrives and the device is left
        // believing a finger is still down.
        if (!_layout.TryMapToFrame(point.X, point.Y, _frameWidth, _frameHeight, out var x, out var y, clampToEdge: true))
            return;

        Send(ScrcpyProtocol.MotionActionMove, x, y);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_pointerDown) return;

        _pointerDown = false;
        e.Pointer.Capture(null);

        if (!CanSendInput) return;

        var point = e.GetPosition(this);
        if (!_layout.TryMapToFrame(point.X, point.Y, _frameWidth, _frameHeight, out var x, out var y, clampToEdge: true))
            return;

        Send(ScrcpyProtocol.MotionActionUp, x, y);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (!_pointerDown) return;

        _pointerDown = false;

        // Capture can be stolen — an alt-tab, a popup opening. Without a
        // synthetic release here the device keeps the touch down forever.
        if (CanSendInput)
            Send(ScrcpyProtocol.MotionActionUp, _lastX, _lastY);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!CanSendInput) return;

        var point = e.GetPosition(this);
        if (!_layout.TryMapToFrame(point.X, point.Y, _frameWidth, _frameHeight, out var x, out var y))
            return;

        var socket = ControlSocket;
        if (socket is null) return;

        _ = SendSafelyAsync(socket.SendScrollAsync(
            x, y, _frameWidth, _frameHeight,
            (float)e.Delta.X, (float)e.Delta.Y));

        e.Handled = true;
    }

    // --- Keyboard -----------------------------------------------------------

    /// <summary>
    /// Ordinary typing. Goes as text rather than as key codes so the device
    /// receives what the user actually typed — layout, dead keys, IME and AltGr
    /// have all resolved by the time a character exists, and none of that
    /// survives in a raw key code.
    /// </summary>
    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);

        if (!IsInputEnabled || ControlSocket is not { } socket) return;
        if (string.IsNullOrEmpty(e.Text)) return;

        // Control characters arrive here on some backends (Enter as "\r", Tab
        // as "\t"). They are handled as key codes in OnKeyDown, so injecting
        // them again as text would double them up.
        if (e.Text.All(char.IsControl)) return;

        _ = SendSafelyAsync(socket.SendTextAsync(e.Text));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!IsInputEnabled || ControlSocket is not { } socket) return;

        if (!AndroidKeyMap.TryMap(e.Key, e.KeyModifiers, out var keyCode)) return;

        _ = SendSafelyAsync(socket.SendKeyCodeAsync(
            keyCode,
            ScrcpyProtocol.KeyActionDown,
            metaState: AndroidKeyMap.MetaState(e.KeyModifiers)));

        e.Handled = true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (!IsInputEnabled || ControlSocket is not { } socket) return;

        // Paired with the down event: Android treats a key with no release as
        // still held, which starts auto-repeat on the device.
        if (!AndroidKeyMap.TryMap(e.Key, e.KeyModifiers, out var keyCode)) return;

        _ = SendSafelyAsync(socket.SendKeyCodeAsync(
            keyCode,
            ScrcpyProtocol.KeyActionUp,
            metaState: AndroidKeyMap.MetaState(e.KeyModifiers)));

        e.Handled = true;
    }

    private bool CanSendInput => IsInputEnabled && ControlSocket is not null && !_layout.IsEmpty;

    private int _lastX;
    private int _lastY;

    private void Send(byte action, int x, int y)
    {
        _lastX = x;
        _lastY = y;

        var socket = ControlSocket;
        if (socket is null) return;

        _ = SendSafelyAsync(socket.SendTouchEventAsync(action, x, y, _frameWidth, _frameHeight));
    }

    /// <summary>
    /// Input is fire-and-forget by nature — nothing sensible happens if a tap
    /// fails — but the task still has to be observed, or a socket torn down
    /// mid-gesture surfaces later as an unrelated unobserved-exception crash.
    /// </summary>
    private static async Task SendSafelyAsync(Task send)
    {
        try { await send; }
        catch (ObjectDisposedException) { }
        catch (IOException) { }
        catch (OperationCanceledException) { }
    }
}
