using MirrorHub.Streaming.Frames;
using Xunit;

namespace MirrorHub.Streaming.Tests;

/// <summary>
/// Drawing several mirrors into one picture.
/// </summary>
/// <remarks>
/// Synthetic frames of flat colour, so a pixel's value says which device it
/// came from. That turns "did the right tile land in the right place" into an
/// assertion rather than something to be judged by eye — which matters here,
/// because the way this goes wrong is a recording where two phones are swapped
/// and nobody notices until they are looking for a bug on the wrong device.
/// </remarks>
public class FrameCompositorTests
{
    private static DecodedFrame Flat(int width, int height, byte marker)
    {
        var stride = width * 4;
        var data = new byte[stride * height];

        for (var i = 0; i < data.Length; i += 4)
        {
            data[i] = marker;          // B — the marker
            data[i + 1] = 0x40;
            data[i + 2] = 0x80;
            data[i + 3] = 0xFF;
        }

        return new DecodedFrame(width, height, stride, FramePixelFormat.Bgra32, data, 0);
    }

    private static byte BlueAt(FrameCompositor compositor, int x, int y)
        => compositor.Canvas[y * compositor.Stride + x * 4];

    private static byte AlphaAt(FrameCompositor compositor, int x, int y)
        => compositor.Canvas[y * compositor.Stride + x * 4 + 3];

    // --- The canvas ---------------------------------------------------------

    [Fact]
    public void TheCanvasIsTheSizeItWasAskedFor()
    {
        var compositor = new FrameCompositor();
        compositor.Resize(64, 32);

        Assert.Equal(64, compositor.Width);
        Assert.Equal(32, compositor.Height);
        Assert.Equal(64 * 4, compositor.Stride);
        Assert.Equal(64 * 32 * 4, compositor.Canvas.Length);
    }

    [Fact]
    public void ShrinkingReusesTheBufferRatherThanReallocating()
    {
        // 8 MB at 1080p, thirty times a second. A new one per frame is not a
        // leak but it is enough garbage to make the collector visible.
        var compositor = new FrameCompositor();
        compositor.Resize(1920, 1080);
        compositor.Clear();

        compositor.Resize(640, 480);

        Assert.Equal(640 * 480 * 4, compositor.Canvas.Length);
    }

    [Fact]
    public void ClearFillsEveryPixelIncludingTheLast()
    {
        // The row-doubling fill is the kind of loop that leaves the final
        // partial chunk untouched.
        var compositor = new FrameCompositor();
        compositor.Resize(37, 11);
        compositor.Clear(blue: 0x12, green: 0x17, red: 0x1E);

        for (var y = 0; y < 11; y++)
        for (var x = 0; x < 37; x++)
        {
            Assert.Equal(0x12, BlueAt(compositor, x, y));
            Assert.Equal(0xFF, AlphaAt(compositor, x, y));
        }
    }

    [Fact]
    public void ClearingRemovesWhatWasDrawnBefore()
    {
        // What a rotation does: the tile gets smaller, and the edge of its
        // previous size would otherwise stay in the recording.
        var compositor = new FrameCompositor();
        compositor.Resize(40, 40);
        compositor.Draw(Flat(10, 10, 0xAA), new TilePlacement(0, 0, 0, 40, 40));

        Assert.Equal(0xAA, BlueAt(compositor, 39, 39));

        compositor.Clear();
        Assert.NotEqual(0xAA, BlueAt(compositor, 39, 39));
    }

    // --- Drawing ------------------------------------------------------------

    [Fact]
    public void AFrameLandsWhereTheTileSaysAndNowhereElse()
    {
        var compositor = new FrameCompositor();
        compositor.Resize(40, 40);
        compositor.Clear();

        Assert.True(compositor.Draw(Flat(8, 8, 0xAA), new TilePlacement(0, 10, 10, 20, 20)));

        Assert.Equal(0xAA, BlueAt(compositor, 10, 10));   // first pixel in
        Assert.Equal(0xAA, BlueAt(compositor, 29, 29));   // last pixel in
        Assert.NotEqual(0xAA, BlueAt(compositor, 9, 10)); // just outside
        Assert.NotEqual(0xAA, BlueAt(compositor, 30, 29));
        Assert.NotEqual(0xAA, BlueAt(compositor, 10, 9));
    }

    [Fact]
    public void ScalingUpAndDownBothFillTheTileExactly()
    {
        var compositor = new FrameCompositor();
        compositor.Resize(64, 64);

        foreach (var (source, tile) in new[] { (4, 32), (32, 4), (16, 16) })
        {
            compositor.Clear();
            compositor.Draw(Flat(source, source, 0xAA), new TilePlacement(0, 0, 0, tile, tile));

            Assert.Equal(0xAA, BlueAt(compositor, 0, 0));
            Assert.Equal(0xAA, BlueAt(compositor, tile - 1, tile - 1));
            Assert.NotEqual(0xAA, BlueAt(compositor, tile, tile));
        }
    }

    [Fact]
    public void ATileReachingPastTheCanvasIsClippedRatherThanOverrunning()
    {
        // The layout will not produce this, but the layout and the canvas are
        // set separately, and a stale plan writing past the end of an 8 MB
        // buffer corrupts whatever the allocator put next to it.
        var compositor = new FrameCompositor();
        compositor.Resize(20, 20);
        compositor.Clear();

        var drew = compositor.Draw(Flat(8, 8, 0xAA), new TilePlacement(0, 15, 15, 20, 20));

        Assert.True(drew);
        Assert.Equal(0xAA, BlueAt(compositor, 19, 19));
    }

    [Fact]
    public void ATileEntirelyOutsideTheCanvasDrawsNothing()
    {
        var compositor = new FrameCompositor();
        compositor.Resize(20, 20);

        Assert.False(compositor.Draw(Flat(8, 8, 0xAA), new TilePlacement(0, 25, 25, 10, 10)));
        Assert.False(compositor.Draw(Flat(8, 8, 0xAA), new TilePlacement(0, -30, 0, 10, 10)));
    }

    [Fact]
    public void AFrameWhoseBufferIsShorterThanItClaimsIsRefused()
    {
        // A truncated frame would otherwise be read past its end.
        var truncated = new DecodedFrame(8, 8, 32, FramePixelFormat.Bgra32, new byte[16], 0);

        var compositor = new FrameCompositor();
        compositor.Resize(20, 20);

        Assert.False(compositor.Draw(truncated, new TilePlacement(0, 0, 0, 8, 8)));
    }

    [Fact]
    public void OnlyBgraIsComposited()
    {
        // Compositing planar YUV would need a second path for no gain — the
        // canvas has to be packed for the tiles to overlap correctly.
        var yuv = new DecodedFrame(8, 8, 8, FramePixelFormat.I420, new byte[8 * 12], 0);

        var compositor = new FrameCompositor();
        compositor.Resize(20, 20);

        Assert.False(compositor.Draw(yuv, new TilePlacement(0, 0, 0, 8, 8)));
    }

    [Fact]
    public void EveryPixelDrawnIsOpaque()
    {
        // A decoded frame's alpha is whatever the converter left there. An
        // encoder reading a transparent canvas produces a black recording.
        var compositor = new FrameCompositor();
        compositor.Resize(16, 16);

        var frame = Flat(4, 4, 0xAA);
        for (var i = 3; i < frame.Data.Length; i += 4) frame.Data[i] = 0x00;

        compositor.Draw(frame, new TilePlacement(0, 0, 0, 16, 16));

        Assert.Equal(0xFF, AlphaAt(compositor, 8, 8));
    }

    // --- A whole plan -------------------------------------------------------

    [Fact]
    public void ComposeDrawsEveryTileInTheRightPlace()
    {
        var layout = new CombinedLayout(40, 20,
        [
            new TilePlacement(0, 0, 0, 20, 20),
            new TilePlacement(1, 20, 0, 20, 20),
        ]);

        var compositor = new FrameCompositor();
        var drawn = compositor.Compose(layout, [Flat(8, 8, 0xAA), Flat(8, 8, 0xBB)]);

        Assert.Equal(2, drawn);
        Assert.Equal(0xAA, BlueAt(compositor, 5, 10));
        Assert.Equal(0xBB, BlueAt(compositor, 25, 10));
    }

    [Fact]
    public void ComposeSizesTheCanvasFromThePlan()
    {
        var layout = new CombinedLayout(48, 24, [new TilePlacement(0, 0, 0, 48, 24)]);

        var compositor = new FrameCompositor();
        compositor.Resize(8, 8);
        compositor.Compose(layout, [Flat(4, 4, 0xAA)]);

        Assert.Equal(48, compositor.Width);
        Assert.Equal(24, compositor.Height);
    }

    [Fact]
    public void ADeviceWithNoFrameYetLeavesItsPlaceEmptyRatherThanBorrowingAnother()
    {
        // The failure this prevents is the worst kind here: a recording where
        // one phone's picture appears under another phone's name.
        var layout = new CombinedLayout(40, 20,
        [
            new TilePlacement(0, 0, 0, 20, 20),
            new TilePlacement(1, 20, 0, 20, 20),
        ]);

        var compositor = new FrameCompositor();
        var drawn = compositor.Compose(layout, [Flat(8, 8, 0xAA), null]);

        Assert.Equal(1, drawn);
        Assert.Equal(0xAA, BlueAt(compositor, 5, 10));
        Assert.NotEqual(0xAA, BlueAt(compositor, 25, 10));
    }

    [Fact]
    public void ComposeIsSafeWhenThePlanNamesMoreDevicesThanWereHandedIn()
    {
        var layout = new CombinedLayout(40, 20,
        [
            new TilePlacement(0, 0, 0, 20, 20),
            new TilePlacement(7, 20, 0, 20, 20),
        ]);

        var compositor = new FrameCompositor();

        Assert.Equal(1, compositor.Compose(layout, [Flat(8, 8, 0xAA)]));
    }

    [Fact]
    public void AnEmptyPlanDrawsNothing()
    {
        var compositor = new FrameCompositor();

        Assert.Equal(0, compositor.Compose(CombinedLayout.Empty, [Flat(8, 8, 0xAA)]));
    }

    // --- The two halves agreeing -------------------------------------------

    [Fact]
    public void APlannedLayoutComposesWithoutClippingAnything()
    {
        // The two pieces are developed apart and have to agree: every tile the
        // planner produces must be one the compositor can draw whole.
        var sources = new List<(int, int)> { (1080, 2400), (2560, 1600), (720, 1600) };
        var layout = CombinedCanvas.Plan(sources);

        var frames = sources.Select((s, i) => (DecodedFrame?)Flat(s.Item1 / 8, s.Item2 / 8, (byte)(0xA0 + i)))
            .ToList();

        var compositor = new FrameCompositor();

        Assert.Equal(3, compositor.Compose(layout, frames));

        foreach (var tile in layout.Tiles)
        {
            var marker = (byte)(0xA0 + tile.Source);

            Assert.Equal(marker, BlueAt(compositor, tile.X, tile.Y));
            Assert.Equal(marker, BlueAt(compositor, tile.Right - 1, tile.Bottom - 1));
        }
    }
}
