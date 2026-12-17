using MirrorHub.Core.Models;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// Arranging tiles to match the bench, and remembering that arrangement.
/// </summary>
/// <remarks>
/// The off-by-one in a drag-to-reorder is the classic bug here: dropping a tile
/// to its right lands it one place short unless the index is recomputed after
/// the removal. It is also invisible with two tiles, which is how it survives.
/// </remarks>
public class TileOrderTests
{
    private static readonly string[] Four = ["a", "b", "c", "d"];

    // --- Arrange ------------------------------------------------------------

    [Fact]
    public void WithNothingRememberedTheOrderIsLeftAlone()
    {
        Assert.Equal(Four, TileOrder.Arrange(Four, null));
        Assert.Equal(Four, TileOrder.Arrange(Four, []));
    }

    [Fact]
    public void RememberedDevicesTakeTheirPlaces()
    {
        var arranged = TileOrder.Arrange(["a", "b", "c"], ["c", "a", "b"]);

        Assert.Equal(["c", "a", "b"], arranged);
    }

    [Fact]
    public void ANewDeviceGoesToTheEnd()
    {
        // Somewhere predictable, rather than wherever the sort happens to put
        // an unranked entry.
        var arranged = TileOrder.Arrange(["a", "new", "b"], ["b", "a"]);

        Assert.Equal(["b", "a", "new"], arranged);
    }

    [Fact]
    public void SeveralNewDevicesKeepTheOrderTheyArrivedIn()
    {
        var arranged = TileOrder.Arrange(["x", "a", "y"], ["a"]);

        Assert.Equal(["a", "x", "y"], arranged);
    }

    [Fact]
    public void ARememberedDeviceThatIsNotHereIsSimplySkipped()
    {
        // The saved order names a phone that is unplugged. Ordinary, not an
        // error.
        var arranged = TileOrder.Arrange(["a", "c"], ["a", "b", "c"]);

        Assert.Equal(["a", "c"], arranged);
    }

    // --- Move ---------------------------------------------------------------

    [Fact]
    public void DroppingOnATileToTheLeftTakesItsPlace()
    {
        Assert.Equal(["a", "d", "b", "c"], TileOrder.Move(Four, "d", "b"));
    }

    [Fact]
    public void DroppingOnATileToTheRightTakesItsPlace()
    {
        // The off-by-one case. Without recomputing after the removal, "a" lands
        // before "c" instead of after it.
        Assert.Equal(["b", "c", "a", "d"], TileOrder.Move(Four, "a", "c"));
    }

    [Fact]
    public void MovingToTheFarEndWorks()
    {
        Assert.Equal(["b", "c", "d", "a"], TileOrder.Move(Four, "a", "d"));
        Assert.Equal(["d", "a", "b", "c"], TileOrder.Move(Four, "d", "a"));
    }

    [Fact]
    public void MovingAdjacentTilesSwapsThem()
    {
        Assert.Equal(["b", "a", "c", "d"], TileOrder.Move(Four, "a", "b"));
    }

    [Fact]
    public void DroppingATileOnItselfChangesNothing()
    {
        Assert.Equal(Four, TileOrder.Move(Four, "b", "b"));
    }

    [Fact]
    public void AnUnknownTileChangesNothing()
    {
        // A tile can go away mid-drag when its device is unplugged.
        Assert.Equal(Four, TileOrder.Move(Four, "gone", "b"));
        Assert.Equal(Four, TileOrder.Move(Four, "a", "gone"));
    }

    [Fact]
    public void EveryMoveKeepsEveryTile()
    {
        foreach (var dragged in Four)
        foreach (var target in Four)
        {
            var moved = TileOrder.Move(Four, dragged, target);

            Assert.Equal(Four.Length, moved.Count);
            Assert.Equal(Four.OrderBy(s => s), moved.OrderBy(s => s));
        }
    }

    // --- Remember -----------------------------------------------------------

    [Fact]
    public void WhatIsOnScreenIsWhatIsRemembered()
    {
        Assert.Equal(["c", "a"], TileOrder.Remember(["c", "a"], null));
    }

    [Fact]
    public void AnUnpluggedDeviceKeepsItsPlaceInTheMemory()
    {
        // Unplugging a phone for an afternoon should not lose where it sat.
        var remembered = TileOrder.Remember(["a", "c"], ["a", "b", "c"]);

        Assert.Contains("b", remembered);
        Assert.Equal(["a", "c", "b"], remembered);
    }

    [Fact]
    public void RememberingThenArrangingRoundTrips()
    {
        var arrangement = TileOrder.Move(Four, "d", "a");
        var remembered = TileOrder.Remember(arrangement, Four);

        Assert.Equal(arrangement, TileOrder.Arrange(Four, remembered));
    }
}
