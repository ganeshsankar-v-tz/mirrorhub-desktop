namespace MirrorHub.Streaming.Frames;

/// <summary>Where one mirror sits inside the combined picture.</summary>
/// <param name="Source">Index into the list the plan was made from.</param>
public readonly record struct TilePlacement(int Source, int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

/// <summary>The combined picture: its size, and what goes where in it.</summary>
public sealed record CombinedLayout(int Width, int Height, IReadOnlyList<TilePlacement> Tiles)
{
    public static readonly CombinedLayout Empty = new(0, 0, Array.Empty<TilePlacement>());

    public bool IsEmpty => Tiles.Count == 0 || Width <= 0 || Height <= 0;
}

/// <summary>
/// Arranges several mirrors into one picture for a combined recording.
/// </summary>
/// <remarks>
/// <para>
/// Separate from the on-screen grid on purpose. The window's grid answers to
/// the window — it reflows as the user drags an edge, and its column count is
/// a preference. A recording is a fixed frame size chosen once and written for
/// the whole file, because a video whose dimensions change halfway through is
/// not a video.
/// </para>
/// <para>
/// Every tile is scaled by the same factor rather than each filling its own
/// cell. A bench is usually the same handset several times over, and tiles at
/// visibly different sizes read as a fault; where the devices genuinely differ,
/// one scale keeps their relative sizes honest.
/// </para>
/// </remarks>
public static class CombinedCanvas
{
    /// <summary>
    /// Plans the picture for <paramref name="sources"/>, in the order given.
    /// </summary>
    /// <param name="maxWidth">The largest frame worth encoding.</param>
    /// <remarks>
    /// <para>
    /// The order is the caller's, which is the order the tiles appear on
    /// screen. Someone who arranged their bench and then recorded it should
    /// get back what they were looking at.
    /// </para>
    /// <para>
    /// A source with no size yet — a device that has connected but not decoded
    /// a frame — is left out of the picture rather than given an empty cell,
    /// and the plan is remade when it arrives. <see cref="TilePlacement.Source"/>
    /// still refers to the caller's list, so leaving one out never shifts the
    /// others onto the wrong device.
    /// </para>
    /// </remarks>
    public static CombinedLayout Plan(
        IReadOnlyList<(int Width, int Height)> sources,
        int maxWidth = 1920,
        int maxHeight = 1080)
    {
        var usable = new List<(int Index, int Width, int Height)>(sources.Count);

        for (var i = 0; i < sources.Count; i++)
        {
            if (sources[i].Width > 0 && sources[i].Height > 0)
                usable.Add((i, sources[i].Width, sources[i].Height));
        }

        return PlanUsable(usable, maxWidth, maxHeight);
    }

    private static CombinedLayout PlanUsable(
        IReadOnlyList<(int Index, int Width, int Height)> sources,
        int maxWidth,
        int maxHeight)
    {
        if (sources.Count == 0 || maxWidth < 2 || maxHeight < 2) return CombinedLayout.Empty;

        var (columns, scale) = BestArrangement(sources, maxWidth, maxHeight);
        var rows = (sources.Count + columns - 1) / columns;

        // The cell is sized by the largest source once scaled, so every tile
        // fits its cell and the grid stays regular.
        var cellWidth = (int)Math.Ceiling(sources.Max(s => s.Width) * scale);
        var cellHeight = (int)Math.Ceiling(sources.Max(s => s.Height) * scale);

        cellWidth = Math.Max(2, cellWidth);
        cellHeight = Math.Max(2, cellHeight);

        // Only the canvas has to be even, and it does: H.264 4:2:0 carries one
        // chroma sample per two pixels in each direction, so an odd width or
        // height has half a sample at the edge and encoders reject it. The
        // tiles inside do not, because the whole canvas is converted in one
        // pass at the end rather than tile by tile.
        var width = MakeEven(cellWidth * columns, maxWidth);
        var height = MakeEven(cellHeight * rows, maxHeight);

        var tiles = new List<TilePlacement>(sources.Count);

        for (var i = 0; i < sources.Count; i++)
        {
            var (sourceIndex, sourceWidth, sourceHeight) = sources[i];

            var tileWidth = Math.Max(1, (int)Math.Round(sourceWidth * scale));
            var tileHeight = Math.Max(1, (int)Math.Round(sourceHeight * scale));

            var column = i % columns;
            var row = i / columns;

            // Centred in its cell. A portrait phone beside a landscape tablet
            // otherwise sits against the top-left corner of its cell, which
            // reads as a layout bug rather than as a difference in shape.
            var x = column * cellWidth + (cellWidth - tileWidth) / 2;
            var y = row * cellHeight + (cellHeight - tileHeight) / 2;

            // Rounding up to even could have taken the canvas past a tile that
            // rounding put at the very edge; clamp rather than let a blit run
            // off the end.
            tileWidth = Math.Min(tileWidth, Math.Max(1, width - x));
            tileHeight = Math.Min(tileHeight, Math.Max(1, height - y));

            tiles.Add(new TilePlacement(sourceIndex, x, y, tileWidth, tileHeight));
        }

        return new CombinedLayout(width, height, tiles);
    }

    /// <summary>
    /// How many columns, and the scale that follows from it.
    /// </summary>
    /// <remarks>
    /// Every column count is tried and the one that lets the tiles be biggest
    /// wins. A formula — <c>ceil(sqrt(n))</c> is the usual one — is right for
    /// square tiles and wrong for the case that actually turns up here: six
    /// portrait phones fit a single row far better than a 3×2 grid, because
    /// the canvas is landscape and they are not.
    /// </remarks>
    private static (int Columns, double Scale) BestArrangement(
        IReadOnlyList<(int Index, int Width, int Height)> sources,
        int maxWidth,
        int maxHeight)
    {
        var bestColumns = 1;
        var bestScale = 0.0;

        for (var columns = 1; columns <= sources.Count; columns++)
        {
            var rows = (sources.Count + columns - 1) / columns;

            var cellWidth = (double)maxWidth / columns;
            var cellHeight = (double)maxHeight / rows;

            // One scale for all of them, so it is bounded by whichever source
            // is hardest to fit.
            var scale = sources.Min(s => Math.Min(cellWidth / s.Width, cellHeight / s.Height));

            if (scale > bestScale)
            {
                bestScale = scale;
                bestColumns = columns;
            }
        }

        // Never magnify. Encoding a 1080p phone as 4K spends bitrate inventing
        // detail that was not in the stream.
        return (bestColumns, Math.Min(bestScale, 1.0));
    }

    /// <summary>
    /// Rounds up to an even number, without going past <paramref name="limit"/>.
    /// </summary>
    private static int MakeEven(int value, int limit)
    {
        var even = value + (value & 1);
        var cap = limit - (limit & 1);

        return Math.Max(2, Math.Min(even, cap));
    }
}
