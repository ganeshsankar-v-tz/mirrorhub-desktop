namespace MirrorHub.Streaming.Frames;

/// <summary>
/// Draws several decoded mirrors into one BGRA picture.
/// </summary>
/// <remarks>
/// <para>
/// The canvas is allocated once and reused. At 1920×1080 it is 8 MB, and a new
/// one per frame at 30 fps is a quarter of a gigabyte a second through the
/// allocator — which is not a leak but is enough garbage to make the collector
/// visible in the recording.
/// </para>
/// <para>
/// Resampling is nearest-neighbour, with the source coordinates worked out once
/// per destination row and column rather than per pixel. That is the whole cost
/// of the thing: the inner loop is a gather, not arithmetic. It is not the
/// prettiest downscale — text at half size shimmers where a box filter would
/// not — and that is the known place to improve this if the output is judged
/// too soft or too crawly.
/// </para>
/// </remarks>
public sealed class FrameCompositor
{
    private byte[] _canvas = Array.Empty<byte>();
    private int[] _columnMap = Array.Empty<int>();
    private int[] _rowMap = Array.Empty<int>();

    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>Bytes per row of the canvas.</summary>
    public int Stride => Width * 4;

    /// <summary>The canvas. Valid until the next <see cref="Resize"/>.</summary>
    public ReadOnlySpan<byte> Canvas => _canvas.AsSpan(0, Stride * Height);

    /// <summary>
    /// Sizes the canvas, keeping the existing buffer when it is already big
    /// enough.
    /// </summary>
    public void Resize(int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));

        Width = width;
        Height = height;

        var required = width * height * 4;
        if (_canvas.Length < required) _canvas = new byte[required];

        if (_columnMap.Length < width) _columnMap = new int[width];
        if (_rowMap.Length < height) _rowMap = new int[height];
    }

    /// <summary>
    /// Fills the whole canvas with one colour.
    /// </summary>
    /// <remarks>
    /// Called every frame before the tiles go down. Without it, a tile that
    /// shrinks — which is what a device rotating does — leaves the edge of its
    /// previous size behind, and that stale border stays in the recording for
    /// as long as the smaller tile lasts.
    /// </remarks>
    public void Clear(byte blue = 0x12, byte green = 0x17, byte red = 0x1E)
    {
        var span = _canvas.AsSpan(0, Stride * Height);

        // Build one pixel, then widen it to a row, then copy the row down. The
        // per-pixel loop is measurably slower at 1080p and this runs every
        // frame.
        if (span.Length < 4) return;

        span[0] = blue;
        span[1] = green;
        span[2] = red;
        span[3] = 0xFF;

        var row = span[..Stride];
        for (var filled = 4; filled < Stride; filled *= 2)
        {
            var chunk = Math.Min(filled, Stride - filled);
            row.Slice(0, chunk).CopyTo(row.Slice(filled, chunk));
        }

        for (var y = 1; y < Height; y++) row.CopyTo(span.Slice(y * Stride, Stride));
    }

    /// <summary>
    /// Draws <paramref name="frame"/> into <paramref name="tile"/>, scaling to
    /// fit.
    /// </summary>
    /// <returns>
    /// False when there was nothing to draw — an empty frame, a tile with no
    /// area, or a frame in a format this does not composite.
    /// </returns>
    /// <remarks>
    /// BGRA only, which is what the decoder hands back. Compositing planar YUV
    /// would mean a second conversion path for no gain: the canvas has to be
    /// packed anyway for the tiles to overlap correctly.
    /// </remarks>
    public bool Draw(DecodedFrame frame, TilePlacement tile)
    {
        if (frame.Format != FramePixelFormat.Bgra32) return false;
        if (frame.Width <= 0 || frame.Height <= 0) return false;
        if (tile.Width <= 0 || tile.Height <= 0) return false;

        // Clipped rather than trusted. The layout guarantees tiles are inside
        // the canvas, but the layout and the canvas are set separately and a
        // stale plan would otherwise write past the end of the buffer.
        var x0 = Math.Max(0, tile.X);
        var y0 = Math.Max(0, tile.Y);
        var x1 = Math.Min(Width, tile.Right);
        var y1 = Math.Min(Height, tile.Bottom);

        if (x1 <= x0 || y1 <= y0) return false;

        var required = frame.Stride * frame.Height;
        if (frame.Data.Length < required) return false;

        // Once per column and once per row, not once per pixel.
        for (var x = x0; x < x1; x++)
        {
            var source = (int)((long)(x - tile.X) * frame.Width / tile.Width);
            _columnMap[x] = Math.Clamp(source, 0, frame.Width - 1) * 4;
        }

        for (var y = y0; y < y1; y++)
        {
            var source = (int)((long)(y - tile.Y) * frame.Height / tile.Height);
            _rowMap[y] = Math.Clamp(source, 0, frame.Height - 1);
        }

        var canvas = _canvas.AsSpan();
        var pixels = frame.Data.AsSpan();

        for (var y = y0; y < y1; y++)
        {
            var sourceRow = pixels.Slice(_rowMap[y] * frame.Stride, frame.Stride);
            var destinationRow = canvas.Slice(y * Stride + x0 * 4, (x1 - x0) * 4);

            for (int x = x0, d = 0; x < x1; x++, d += 4)
            {
                var s = _columnMap[x];

                destinationRow[d] = sourceRow[s];
                destinationRow[d + 1] = sourceRow[s + 1];
                destinationRow[d + 2] = sourceRow[s + 2];
                destinationRow[d + 3] = 0xFF;
            }
        }

        return true;
    }

    /// <summary>
    /// Clears and draws a whole plan in one call.
    /// </summary>
    /// <param name="frames">
    /// By source index, as <see cref="TilePlacement.Source"/> names them. A
    /// null entry is a device with nothing decoded yet and is simply skipped.
    /// </param>
    /// <returns>How many tiles were actually drawn.</returns>
    public int Compose(CombinedLayout layout, IReadOnlyList<DecodedFrame?> frames)
    {
        if (layout.IsEmpty) return 0;

        if (Width != layout.Width || Height != layout.Height)
            Resize(layout.Width, layout.Height);

        Clear();

        var drawn = 0;

        foreach (var tile in layout.Tiles)
        {
            if (tile.Source < 0 || tile.Source >= frames.Count) continue;

            var frame = frames[tile.Source];
            if (frame is null) continue;

            if (Draw(frame, tile)) drawn++;
        }

        return drawn;
    }
}
