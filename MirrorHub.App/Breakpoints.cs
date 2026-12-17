namespace MirrorHub.App;

/// <summary>How much room the window has.</summary>
public enum LayoutSize
{
    /// <summary>At or near the minimum. Everything has to earn its width.</summary>
    Compact,

    /// <summary>The default window and most of what people actually use.</summary>
    Regular,

    /// <summary>Enough room that spreading out helps rather than scatters.</summary>
    Wide,
}

/// <summary>
/// What fits, at a given window width.
///
/// The toolbar laid out in a single row and clipped. At 880px — the window's
/// own declared <c>MinWidth</c> — it was cut off mid-"Presets", and Sync
/// Controls, the navigation icons, Record and Broadcast were **unreachable**:
/// not merely cramped, but impossible to press at a size the application
/// itself says it supports.
///
/// Confirmed by screenshot in T16 and left for this task.
/// </summary>
public static class Breakpoints
{
    /// <summary>
    /// Below this, labels come off the toolbar buttons and the lower-priority
    /// controls fold away.
    ///
    /// 1400, which is the spec's own breakpoint and also the window's default
    /// width. I first guessed 1100, and measurement disagreed: the full
    /// toolbar fits at 1400 and does not at 1320, so anything below the
    /// default needs the compact treatment. A breakpoint chosen by eye was
    /// wrong by 300px.
    /// </summary>
    public const double CompactBelow = 1400;

    /// <summary>At or above this, there is room to stop conserving.</summary>
    public const double WideFrom = 1800;

    public static LayoutSize For(double width) =>
        width < CompactBelow ? LayoutSize.Compact
        : width < WideFrom ? LayoutSize.Regular
        : LayoutSize.Wide;

    /// <summary>
    /// The fleet panel's width.
    ///
    /// It narrows rather than collapsing. A device list that disappears takes
    /// the selection, the status of every device and the way to start a mirror
    /// with it — on the one screen size where the user is least able to go
    /// looking for them.
    /// </summary>
    public static double SidebarWidth(LayoutSize size) => size switch
    {
        LayoutSize.Compact => 220,
        LayoutSize.Wide => 320,
        _ => 280,
    };

    /// <summary>
    /// Whether toolbar buttons keep their text.
    ///
    /// Losing the label is the first thing to try, because the icon stays and
    /// the tooltip still carries the words. Removing the control is the last.
    /// </summary>
    public static bool ToolbarLabels(LayoutSize size) => size != LayoutSize.Compact;

    /// <summary>
    /// Whether the lower-priority toolbar controls fold into an overflow menu.
    ///
    /// Only in Compact, and only the ones with another route: the navigation
    /// keys are also on the device itself and on Ctrl+Alt, and Presets and
    /// Broadcast are both in the command palette.
    /// </summary>
    public static bool ToolbarOverflow(LayoutSize size) => size == LayoutSize.Compact;

    /// <summary>
    /// The most grid columns worth using.
    ///
    /// A cap, not a target. Six tiles across 880px is 140px each, which is a
    /// thumbnail of a phone rather than a view of one — past a point, more
    /// columns stop being more information.
    /// </summary>
    public static int MaxColumns(LayoutSize size) => size switch
    {
        LayoutSize.Compact => 2,
        LayoutSize.Wide => 6,
        _ => 4,
    };

    /// <summary>
    /// The columns to actually use, given how many tiles there are.
    ///
    /// Never more columns than tiles: three columns for two devices leaves a
    /// hole where the user expects a phone.
    /// </summary>
    public static int Columns(LayoutSize size, int tileCount) =>
        tileCount <= 0 ? 1 : Math.Min(MaxColumns(size), tileCount);
}
