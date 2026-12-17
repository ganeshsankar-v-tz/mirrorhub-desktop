using MirrorHub.Streaming.Frames;
using Xunit;

namespace MirrorHub.Streaming.Tests;

/// <summary>
/// Arranging several mirrors into one picture.
/// </summary>
/// <remarks>
/// Two kinds of thing are checked here. The invariants an encoder actually
/// depends on — even dimensions, no overlap, nothing outside the frame — which
/// fail as a refused encode or a corrupted file rather than as something
/// visible. And the judgement calls, which fail as a recording that looks
/// wrong.
/// </remarks>
public class CombinedLayoutTests
{
    private static readonly (int Width, int Height) Phone = (1080, 2400);
    private static readonly (int Width, int Height) Tablet = (2560, 1600);

    private static List<(int Width, int Height)> Many((int Width, int Height) source, int count)
        => Enumerable.Repeat(source, count).ToList();

    // --- What an encoder requires -------------------------------------------

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(9)]
    [InlineData(12)]
    public void TheCanvasIsAlwaysEven(int devices)
    {
        // H.264 4:2:0 carries one chroma sample per two pixels each way, so an
        // odd dimension has half a sample at the edge. Encoders refuse it, and
        // the message says nothing about which number was odd.
        var layout = CombinedCanvas.Plan(Many(Phone, devices));

        Assert.Equal(0, layout.Width % 2);
        Assert.Equal(0, layout.Height % 2);
    }

    [Fact]
    public void TheCanvasIsEvenForAwkwardSourceSizes()
    {
        var layout = CombinedCanvas.Plan([(1079, 2399), (721, 1281), (333, 777)]);

        Assert.Equal(0, layout.Width % 2);
        Assert.Equal(0, layout.Height % 2);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(8)]
    public void NoTileLeavesTheCanvas(int devices)
    {
        // A blit that runs off the end corrupts whatever follows it in the
        // buffer, which shows up somewhere else entirely.
        var layout = CombinedCanvas.Plan(Many(Phone, devices));

        Assert.All(layout.Tiles, tile =>
        {
            Assert.True(tile.X >= 0 && tile.Y >= 0, $"tile at {tile.X},{tile.Y} starts outside");
            Assert.True(tile.Right <= layout.Width, $"tile ends at {tile.Right}, canvas is {layout.Width}");
            Assert.True(tile.Bottom <= layout.Height, $"tile ends at {tile.Bottom}, canvas is {layout.Height}");
            Assert.True(tile.Width > 0 && tile.Height > 0);
        });
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(7)]
    public void NoTwoTilesOverlap(int devices)
    {
        var tiles = CombinedCanvas.Plan(Many(Phone, devices)).Tiles;

        for (var a = 0; a < tiles.Count; a++)
        for (var b = a + 1; b < tiles.Count; b++)
        {
            var overlaps =
                tiles[a].X < tiles[b].Right && tiles[b].X < tiles[a].Right &&
                tiles[a].Y < tiles[b].Bottom && tiles[b].Y < tiles[a].Bottom;

            Assert.False(overlaps, $"tiles {a} and {b} overlap");
        }
    }

    [Fact]
    public void MixedShapesStillObeyEveryInvariant()
    {
        // A phone, a tablet and a phone on its side, which is what a bench
        // mid-rotation actually looks like.
        var layout = CombinedCanvas.Plan([Phone, Tablet, (2400, 1080), (720, 1600)]);

        Assert.Equal(0, layout.Width % 2);
        Assert.Equal(0, layout.Height % 2);
        Assert.All(layout.Tiles, t =>
        {
            Assert.True(t.Right <= layout.Width);
            Assert.True(t.Bottom <= layout.Height);
        });
    }

    // --- How it should look -------------------------------------------------

    [Fact]
    public void OneDeviceIsNotPutInAGrid()
    {
        var layout = CombinedCanvas.Plan([Phone]);

        var tile = Assert.Single(layout.Tiles);
        Assert.Equal(0, tile.Source);

        // And the canvas is the shape of the phone rather than a landscape
        // frame with a tall sliver in the middle.
        Assert.True(layout.Height > layout.Width);
    }

    [Fact]
    public void SixPortraitPhonesGoInOneRowRatherThanAGrid()
    {
        // The case a ceil(sqrt(n)) rule gets wrong. Six tall tiles across a
        // landscape canvas beats 3x2, and by a lot.
        var layout = CombinedCanvas.Plan(Many(Phone, 6));

        var rows = layout.Tiles.Select(t => t.Y).Distinct().Count();

        Assert.Equal(1, rows);
    }

    [Fact]
    public void FourLandscapeTabletsDoNotGoInOneRow()
    {
        // The mirror image of the case above: wide tiles stack.
        var layout = CombinedCanvas.Plan(Many(Tablet, 4));

        Assert.True(layout.Tiles.Select(t => t.Y).Distinct().Count() > 1);
    }

    [Fact]
    public void EveryTileIsScaledByTheSameFactor()
    {
        // Identical handsets must come out identical. Letting each fill its own
        // cell would make them differ by a pixel or two, which reads as a fault.
        var tiles = CombinedCanvas.Plan(Many(Phone, 5)).Tiles;

        Assert.Single(tiles.Select(t => t.Width).Distinct());
        Assert.Single(tiles.Select(t => t.Height).Distinct());
    }

    [Fact]
    public void AspectRatioIsPreserved()
    {
        var tile = Assert.Single(CombinedCanvas.Plan([Phone]).Tiles);

        var source = (double)Phone.Width / Phone.Height;
        var placed = (double)tile.Width / tile.Height;

        Assert.Equal(source, placed, precision: 2);
    }

    [Fact]
    public void RelativeSizesAreKeptWhenDevicesGenuinelyDiffer()
    {
        // A tablet next to a phone should look like a tablet next to a phone.
        var tiles = CombinedCanvas.Plan([Phone, Tablet]).Tiles;

        Assert.True(tiles[1].Width > tiles[0].Width);
    }

    [Fact]
    public void ATileIsCentredInItsCell()
    {
        // A portrait phone beside a landscape tablet otherwise sits against a
        // corner, which reads as a layout bug rather than a difference in shape.
        var layout = CombinedCanvas.Plan([Tablet, Phone]);

        var phone = layout.Tiles.Single(t => t.Source == 1);
        var leftGap = phone.X - layout.Width / 2;
        var rightGap = layout.Width - phone.Right;

        Assert.Equal(leftGap, rightGap, tolerance: 1);
    }

    [Fact]
    public void NothingIsEverMagnified()
    {
        // A 360x640 device encoded at 1920x1080 would spend bitrate inventing
        // detail that was never in the stream.
        var tile = Assert.Single(CombinedCanvas.Plan([(360, 640)]).Tiles);

        Assert.True(tile.Width <= 360);
        Assert.True(tile.Height <= 640);
    }

    [Fact]
    public void TheCanvasNeverExceedsTheLimit()
    {
        var layout = CombinedCanvas.Plan(Many(Tablet, 9), maxWidth: 1280, maxHeight: 720);

        Assert.True(layout.Width <= 1280);
        Assert.True(layout.Height <= 720);
    }

    [Fact]
    public void TilesKeepTheOrderTheyWereGivenIn()
    {
        // Which is the order on screen. Someone who arranged their bench and
        // then recorded it should get back what they were looking at.
        var layout = CombinedCanvas.Plan(Many(Phone, 4));

        Assert.Equal([0, 1, 2, 3], layout.Tiles.Select(t => t.Source));

        // Reading order: left to right, then down.
        var ordered = layout.Tiles.OrderBy(t => t.Y).ThenBy(t => t.X).Select(t => t.Source);
        Assert.Equal([0, 1, 2, 3], ordered);
    }

    // --- Nothing to draw ----------------------------------------------------

    [Fact]
    public void NoDevicesIsAnEmptyPlanRatherThanAZeroSizedCanvas()
    {
        var layout = CombinedCanvas.Plan([]);

        Assert.True(layout.IsEmpty);
        Assert.Empty(layout.Tiles);
    }

    [Fact]
    public void ADeviceWithNoFrameYetIsLeftOutWithoutShiftingTheRest()
    {
        // A tile that has connected but not decoded anything has no size. It
        // must not take a cell, and it must not renumber the tiles that have
        // one — which is how a recording ends up labelled with the wrong phone.
        var layout = CombinedCanvas.Plan([Phone, (0, 0), Phone]);

        Assert.Equal(2, layout.Tiles.Count);
        Assert.Equal([0, 2], layout.Tiles.Select(t => t.Source));
    }

    [Fact]
    public void ADegenerateLimitDoesNotProduceAnImpossibleCanvas()
    {
        Assert.True(CombinedCanvas.Plan([Phone], maxWidth: 0, maxHeight: 0).IsEmpty);
        Assert.True(CombinedCanvas.Plan([Phone], maxWidth: 1, maxHeight: 1).IsEmpty);
    }
}
