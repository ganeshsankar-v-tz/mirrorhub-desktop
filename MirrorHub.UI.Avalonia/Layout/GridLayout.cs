namespace MirrorHub.UI.Avalonia.Layout;

/// <summary>How much room the window has, and therefore how much it can spend.</summary>
public enum LayoutSize
{
    /// <summary>At or near the minimum. Everything has to earn its width.</summary>
    Compact,

    /// <summary>The default window and most of what people actually use.</summary>
    Regular,

    /// <summary>Room to stop conserving.</summary>
    Wide,
}

/// <summary>
/// How many columns the mirror grid should use.
/// </summary>
/// <remarks>
/// <para>
/// Ported from the WPF build's <c>Breakpoints</c> and <c>ComputeColumns</c>,
/// deliberately preserving its numbers rather than re-deriving them — the
/// 1400px breakpoint in particular was measured rather than guessed, and the
/// original comment records that an eyeballed value was wrong by 300px.
/// </para>
/// <para>
/// Kept free of Avalonia types so the decision can be tested without a window,
/// which is the only practical way to cover a rule that only misbehaves at
/// specific widths.
/// </para>
/// </remarks>
public static class GridLayout
{
    /// <summary>
    /// Below this the toolbar sheds labels and folds. Measured: the full
    /// toolbar fits at 1400 and does not at 1320.
    /// </summary>
    public const double CompactBelow = 1400;

    /// <summary>At or above this there is room to stop conserving.</summary>
    public const double WideFrom = 1800;

    /// <summary>
    /// Narrowest tile still worth calling a view of a phone. Below it the tile
    /// is a thumbnail, and more columns stop adding information.
    /// </summary>
    public const double MinTileWidth = 320;

    public static LayoutSize For(double windowWidth) =>
        windowWidth < CompactBelow ? LayoutSize.Compact
        : windowWidth < WideFrom ? LayoutSize.Regular
        : LayoutSize.Wide;

    /// <summary>The most columns worth using at this size. A cap, not a target.</summary>
    public static int MaxColumns(LayoutSize size) => size switch
    {
        LayoutSize.Compact => 2,
        LayoutSize.Wide => 6,
        _ => 4,
    };

    /// <summary>
    /// The cap, further limited by how many tiles there are — three columns for
    /// two devices leaves a hole where the user expects a phone.
    /// </summary>
    public static int CapFor(LayoutSize size, int tileCount) =>
        tileCount <= 0 ? 1 : Math.Min(MaxColumns(size), tileCount);

    /// <summary>
    /// Automatic column count: enough that each tile keeps a usable width, but
    /// not so many that a handful of devices spread into a thin row.
    /// </summary>
    public static int Automatic(int tileCount, double availableWidth)
    {
        if (tileCount <= 1) return 1;

        var byWidth = Math.Max(1, (int)Math.Floor(availableWidth / MinTileWidth));
        var byCount = tileCount switch
        {
            <= 2 => 2,
            3 => 3,
            4 => 2,
            <= 9 => 3,
            _    => 4,
        };

        return Math.Max(1, Math.Min(byWidth, byCount));
    }

    /// <summary>
    /// The columns to actually use.
    /// </summary>
    /// <param name="preference">
    /// <c>UiSettings.GridColumns</c>: 0 for automatic, otherwise a fixed count.
    /// </param>
    /// <param name="windowWidth">Decides the breakpoint.</param>
    /// <param name="contentWidth">
    /// Width available to the grid itself, which is narrower than the window by
    /// the device list.
    /// </param>
    /// <remarks>
    /// An explicit preference wins over the automatic count but is still capped
    /// by the breakpoint: asking for six columns in a 900px window produces six
    /// 140px thumbnails, which is not what the user meant by "six".
    /// </remarks>
    public static int ColumnsFor(int tileCount, double windowWidth, double contentWidth, int preference)
    {
        if (tileCount <= 0) return 1;

        var wanted = preference > 0
            ? Math.Max(1, Math.Min(preference, tileCount))
            : Automatic(tileCount, contentWidth);

        // Compact navigation need not force a second row of full-size phones.
        var cap = CapFor(For(windowWidth), tileCount);
        if (contentWidth >= 3 * MinTileWidth) cap = Math.Max(cap, 3);
        return Math.Max(1, Math.Min(wanted, cap));
    }
}
