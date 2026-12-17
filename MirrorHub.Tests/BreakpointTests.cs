using MirrorHub.App;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// The toolbar laid out in one row and clipped.
///
/// At 880px — the window's own declared MinWidth — it was cut off mid-"Presets",
/// and Sync Controls, the navigation icons, Record and Broadcast were
/// unreachable. Not cramped: impossible to press, at a size the application
/// itself says it supports. Confirmed by screenshot in T16 and left for this
/// task.
/// </summary>
public class BreakpointTests
{
    /// <summary>The window's own minimum must land in the smallest layout.</summary>
    [Fact]
    public void TheDeclaredMinimumIsCompact()
    {
        Assert.Equal(LayoutSize.Compact, Breakpoints.For(880));
    }

    /// <summary>
    /// The default window is exactly the width at which the full toolbar
    /// fits — measured, not guessed. A pixel under it and the toolbar has to
    /// give something up.
    /// </summary>
    [Fact]
    public void TheDefaultWindowIsTheRegularBoundary()
    {
        Assert.Equal(LayoutSize.Regular, Breakpoints.For(1400));
        Assert.Equal(LayoutSize.Compact, Breakpoints.For(1399));
    }

    [Theory]
    [InlineData(600, LayoutSize.Compact)]
    [InlineData(1320, LayoutSize.Compact)]   // measured: the full toolbar does not fit
    [InlineData(1399, LayoutSize.Compact)]
    [InlineData(1400, LayoutSize.Regular)]   // measured: it does
    [InlineData(1799, LayoutSize.Regular)]
    [InlineData(1800, LayoutSize.Wide)]
    [InlineData(3840, LayoutSize.Wide)]
    public void TheBoundariesAreWhereTheySay(double width, LayoutSize expected) =>
        Assert.Equal(expected, Breakpoints.For(width));

    /// <summary>
    /// The fleet panel narrows; it does not disappear. A device list that
    /// collapses takes the selection, the status of every device and the way
    /// to start a mirror with it — on the one screen size where the user is
    /// least able to go looking for them.
    /// </summary>
    [Fact]
    public void TheSidebarNarrowsRatherThanCollapsing()
    {
        foreach (LayoutSize size in Enum.GetValues<LayoutSize>())
            Assert.True(Breakpoints.SidebarWidth(size) >= 200,
                $"{size} would leave the device list too narrow to read.");

        Assert.True(Breakpoints.SidebarWidth(LayoutSize.Compact)
                    < Breakpoints.SidebarWidth(LayoutSize.Regular));
    }

    /// <summary>
    /// Labels come off before controls do. The icon stays and the tooltip
    /// still carries the words, so nothing is lost that cannot be recovered by
    /// hovering — whereas a removed control is simply gone.
    /// </summary>
    [Fact]
    public void LabelsGoBeforeControlsDo()
    {
        Assert.False(Breakpoints.ToolbarLabels(LayoutSize.Compact));
        Assert.True(Breakpoints.ToolbarLabels(LayoutSize.Regular));
        Assert.True(Breakpoints.ToolbarLabels(LayoutSize.Wide));
    }

    [Fact]
    public void OverflowOnlyHappensWhenItHasTo()
    {
        Assert.True(Breakpoints.ToolbarOverflow(LayoutSize.Compact));
        Assert.False(Breakpoints.ToolbarOverflow(LayoutSize.Regular));
        Assert.False(Breakpoints.ToolbarOverflow(LayoutSize.Wide));
    }

    /// <summary>
    /// Six tiles across 880px is 140px each, which is a thumbnail of a phone
    /// rather than a view of one. Past a point more columns stop being more
    /// information.
    /// </summary>
    [Fact]
    public void ColumnsAreCappedHardestWhereThereIsLeastRoom()
    {
        Assert.Equal(2, Breakpoints.MaxColumns(LayoutSize.Compact));
        Assert.True(Breakpoints.MaxColumns(LayoutSize.Regular)
                    > Breakpoints.MaxColumns(LayoutSize.Compact));
        Assert.True(Breakpoints.MaxColumns(LayoutSize.Wide)
                    > Breakpoints.MaxColumns(LayoutSize.Regular));
    }

    /// <summary>
    /// Never more columns than tiles: three columns for two devices leaves a
    /// hole where the user expects a phone.
    /// </summary>
    [Theory]
    [InlineData(LayoutSize.Wide, 2, 2)]
    [InlineData(LayoutSize.Wide, 9, 6)]
    [InlineData(LayoutSize.Compact, 5, 2)]
    [InlineData(LayoutSize.Regular, 1, 1)]
    public void ColumnsNeverExceedTheTilesThereAre(LayoutSize size, int tiles, int expected) =>
        Assert.Equal(expected, Breakpoints.Columns(size, tiles));

    [Fact]
    public void NoTilesStillMeansOneColumn() =>
        Assert.Equal(1, Breakpoints.Columns(LayoutSize.Regular, 0));
}
