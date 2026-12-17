using MirrorHub.UI.Avalonia.Layout;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// Column selection for the mirror grid, ported from the WPF build.
/// </summary>
/// <remarks>
/// These numbers were measured rather than chosen, so the tests pin the
/// measurements. A layout rule only misbehaves at specific widths and tile
/// counts, which is exactly the shape of thing that is never noticed by hand.
/// </remarks>
public class GridLayoutTests
{
    [Theory]
    [InlineData(800, LayoutSize.Compact)]
    [InlineData(1399, LayoutSize.Compact)]
    [InlineData(1400, LayoutSize.Regular)]
    [InlineData(1799, LayoutSize.Regular)]
    [InlineData(1800, LayoutSize.Wide)]
    [InlineData(2560, LayoutSize.Wide)]
    public void BreakpointsSitWhereTheyWereMeasured(double width, LayoutSize expected)
    {
        Assert.Equal(expected, GridLayout.For(width));
    }

    [Theory]
    [InlineData(LayoutSize.Compact, 2)]
    [InlineData(LayoutSize.Regular, 4)]
    [InlineData(LayoutSize.Wide, 6)]
    public void EachSizeCapsItsColumns(LayoutSize size, int expected)
    {
        Assert.Equal(expected, GridLayout.MaxColumns(size));
    }

    [Fact]
    public void NeverMoreColumnsThanTiles()
    {
        // Three columns for two devices leaves a hole where a phone should be.
        Assert.Equal(2, GridLayout.CapFor(LayoutSize.Wide, 2));
        Assert.Equal(1, GridLayout.CapFor(LayoutSize.Wide, 1));
        Assert.Equal(6, GridLayout.CapFor(LayoutSize.Wide, 10));
    }

    [Fact]
    public void NoTilesStillYieldsAValidColumnCount()
    {
        // A UniformGrid with zero columns throws rather than drawing nothing.
        Assert.Equal(1, GridLayout.CapFor(LayoutSize.Wide, 0));
        Assert.Equal(1, GridLayout.ColumnsFor(0, 1920, 1600, preference: 0));
        Assert.Equal(1, GridLayout.ColumnsFor(0, 1920, 1600, preference: 4));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(4, 2)]
    [InlineData(5, 3)]
    [InlineData(9, 3)]
    [InlineData(10, 4)]
    public void AutomaticCountsFollowTheTileCountWhenThereIsRoom(int tiles, int expected)
    {
        Assert.Equal(expected, GridLayout.Automatic(tiles, availableWidth: 4000));
    }

    [Fact]
    public void ThreePhonesFitInOneRowWithCompactNavigation()
    {
        Assert.Equal(3, GridLayout.ColumnsFor(3, 1360, 1124, 0));
        Assert.Equal(2, GridLayout.ColumnsFor(3, 1100, 864, 0));
        Assert.Equal(1, GridLayout.ColumnsFor(3, 1360, 1124, 1));
    }

    [Fact]
    public void AutomaticNarrowsWhenTilesWouldBecomeThumbnails()
    {
        // 700px holds two 320px tiles, not the three the count alone wants.
        Assert.Equal(2, GridLayout.Automatic(tileCount: 6, availableWidth: 700));

        // And one when there is only room for one.
        Assert.Equal(1, GridLayout.Automatic(tileCount: 6, availableWidth: 400));
    }

    [Fact]
    public void AnExplicitPreferenceBeatsTheAutomaticCount()
    {
        // Automatic would pick 2 for four tiles; the user asked for 4 and the
        // window is wide enough to allow it.
        Assert.Equal(2, GridLayout.ColumnsFor(4, 1920, 1600, preference: 0));
        Assert.Equal(4, GridLayout.ColumnsFor(4, 1920, 1600, preference: 4));
    }

    [Fact]
    public void APreferenceIsStillCappedByTheWindowSize()
    {
        // Six columns in a 900px window is six 140px thumbnails, which is not
        // what the user meant by "six".
        Assert.Equal(2, GridLayout.ColumnsFor(6, windowWidth: 900, contentWidth: 700, preference: 6));

        // The same request in a wide window is honoured.
        Assert.Equal(6, GridLayout.ColumnsFor(6, windowWidth: 2200, contentWidth: 1900, preference: 6));
    }

    [Fact]
    public void APreferenceLargerThanTheTileCountIsTrimmed()
    {
        Assert.Equal(2, GridLayout.ColumnsFor(2, 2200, 1900, preference: 6));
    }

    [Fact]
    public void ColumnsAreAlwaysAtLeastOne()
    {
        // Every path, including a nonsensical preference or a zero-width window
        // during first layout.
        foreach (var tiles in new[] { 1, 2, 5, 12 })
        foreach (var window in new double[] { 0, 640, 1400, 3840 })
        foreach (var pref in new[] { -1, 0, 1, 6, 99 })
        {
            var columns = GridLayout.ColumnsFor(tiles, window, window * 0.8, pref);
            Assert.True(columns >= 1, $"tiles={tiles} window={window} pref={pref} gave {columns}");
            Assert.True(columns <= tiles, $"tiles={tiles} window={window} pref={pref} gave {columns}");
        }
    }
}
