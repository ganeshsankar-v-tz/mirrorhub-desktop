using MirrorHub.Streaming.Frames;
using Xunit;

namespace MirrorHub.Streaming.Tests;

/// <summary>
/// The letterbox and its inverse. These two have to agree exactly: the forward
/// direction decides where the picture is drawn and the inverse decides where a
/// tap lands, so any disagreement shows up as input landing near, but not on,
/// what the user pressed.
/// </summary>
public class FrameLayoutTests
{
    [Fact]
    public void APortraitFrameInALandscapeSurfaceGetsPillarBoxed()
    {
        // 1080x2400 phone in a 1000x1000 cell: height is the binding constraint.
        var layout = FrameLayout.Fit(1000, 1000, 1080, 2400);

        Assert.Equal(1000, layout.Height, 6);
        Assert.Equal(1000 * (1080.0 / 2400.0), layout.Width, 6);
        Assert.Equal(0, layout.Y, 6);
        Assert.Equal((1000 - layout.Width) / 2, layout.X, 6);
    }

    [Fact]
    public void ALandscapeFrameInAPortraitSurfaceGetsLetterBoxed()
    {
        var layout = FrameLayout.Fit(1000, 1000, 2400, 1080);

        Assert.Equal(1000, layout.Width, 6);
        Assert.Equal(1000 * (1080.0 / 2400.0), layout.Height, 6);
        Assert.Equal(0, layout.X, 6);
    }

    [Fact]
    public void AspectRatioIsPreservedRatherThanStretched()
    {
        var layout = FrameLayout.Fit(800, 300, 1080, 2400);

        Assert.Equal(1080.0 / 2400.0, layout.Width / layout.Height, 6);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, 0)]
    [InlineData(-5, 100)]
    public void ADegenerateSurfaceYieldsAnEmptyLayout(double width, double height)
    {
        // Happens for real: a grid cell is measured at zero before first layout,
        // and a tile collapsed by the responsive breakpoints has no size at all.
        var layout = FrameLayout.Fit(width, height, 1080, 2400);

        Assert.True(layout.IsEmpty);
        Assert.False(layout.TryMapToFrame(10, 10, 1080, 2400, out _, out _));
    }

    [Fact]
    public void AFrameWithNoSizeYieldsAnEmptyLayout()
    {
        Assert.True(FrameLayout.Fit(1000, 1000, 0, 0).IsEmpty);
    }

    // --- Inverse mapping ----------------------------------------------------

    [Fact]
    public void TheCentreOfTheVideoMapsToTheCentreOfTheDevice()
    {
        var layout = FrameLayout.Fit(1000, 1000, 1080, 2400);

        var centreX = layout.X + layout.Width / 2;
        var centreY = layout.Y + layout.Height / 2;

        Assert.True(layout.TryMapToFrame(centreX, centreY, 1080, 2400, out var x, out var y));
        Assert.Equal(540, x);
        Assert.Equal(1200, y);
    }

    [Fact]
    public void TheCornersMapInsideTheDeviceRatherThanOnePixelPast()
    {
        var layout = FrameLayout.Fit(1000, 1000, 1080, 2400);

        Assert.True(layout.TryMapToFrame(layout.X, layout.Y, 1080, 2400, out var x0, out var y0));
        Assert.Equal(0, x0);
        Assert.Equal(0, y0);

        Assert.True(layout.TryMapToFrame(layout.Right, layout.Bottom, 1080, 2400, out var x1, out var y1));
        // 1079/2399, not 1080/2400: these are pixel indices, and a coordinate
        // one past the edge is discarded by some Android builds, which makes
        // the far edge of a swipe stop working for no visible reason.
        Assert.Equal(1079, x1);
        Assert.Equal(2399, y1);
    }

    [Theory]
    [InlineData(733, 947)]
    [InlineData(1000, 1000)]
    [InlineData(381, 1279)]
    [InlineData(1913, 407)]
    public void APressOnTheFarEdgeIsAccepted(double surfaceWidth, double surfaceHeight)
    {
        // Regression: the bounds check used a bare `> 1`, and for surface sizes
        // that do not divide evenly the far edge computes as 1.0000000000000002
        // and was rejected. With round numbers it happens to work, which is why
        // this is a theory over deliberately awkward ones.
        var layout = FrameLayout.Fit(surfaceWidth, surfaceHeight, 1080, 2400);

        Assert.True(layout.TryMapToFrame(layout.Right, layout.Bottom, 1080, 2400, out var x, out var y));
        Assert.Equal(1079, x);
        Assert.Equal(2399, y);
    }

    [Fact]
    public void APressOnTheLetterboxBarIsNotATapOnThePhone()
    {
        var layout = FrameLayout.Fit(1000, 1000, 1080, 2400);

        // Left of the pillar box.
        Assert.False(layout.TryMapToFrame(layout.X - 10, 500, 1080, 2400, out _, out _));
        Assert.False(layout.Contains(layout.X - 10, 500));
    }

    [Fact]
    public void ADragThatLeavesTheVideoPinsToTheEdge()
    {
        var layout = FrameLayout.Fit(1000, 1000, 1080, 2400);

        // A finger sliding off the side during a drag must still produce a
        // coordinate: dropping the move (and then the release) leaves the
        // device believing a finger is still down.
        Assert.True(layout.TryMapToFrame(layout.X - 200, 500, 1080, 2400, out var x, out _, clampToEdge: true));
        Assert.Equal(0, x);

        Assert.True(layout.TryMapToFrame(layout.Right + 200, 500, 1080, 2400, out var x2, out _, clampToEdge: true));
        Assert.Equal(1079, x2);
    }

    [Fact]
    public void MappingIsTheInverseOfTheLayoutAcrossTheWholeSurface()
    {
        const int frameWidth = 1080;
        const int frameHeight = 2400;
        var layout = FrameLayout.Fit(733, 947, frameWidth, frameHeight); // awkward on purpose

        for (var i = 0; i <= 20; i++)
        {
            var t = i / 20.0;
            var surfaceX = layout.X + layout.Width * t;
            var surfaceY = layout.Y + layout.Height * t;

            Assert.True(layout.TryMapToFrame(surfaceX, surfaceY, frameWidth, frameHeight, out var fx, out var fy));

            // Round-trip back to the surface and confirm we are within a pixel.
            var backX = layout.X + (fx / (double)frameWidth) * layout.Width;
            var backY = layout.Y + (fy / (double)frameHeight) * layout.Height;

            var pixelWidth = layout.Width / frameWidth;
            var pixelHeight = layout.Height / frameHeight;

            Assert.True(Math.Abs(backX - surfaceX) <= pixelWidth + 1e-9, $"x drift at t={t}");
            Assert.True(Math.Abs(backY - surfaceY) <= pixelHeight + 1e-9, $"y drift at t={t}");
        }
    }

    [Fact]
    public void RotationChangesTheLayoutWithoutChangingTheSurface()
    {
        // What a device rotation does to a fixed grid cell.
        var portrait = FrameLayout.Fit(600, 800, 1080, 2400);
        var landscape = FrameLayout.Fit(600, 800, 2400, 1080);

        Assert.True(portrait.Height > landscape.Height);
        Assert.True(landscape.Width >= portrait.Width);

        // Both still fit.
        Assert.True(portrait.Width <= 600 + 1e-9 && portrait.Height <= 800 + 1e-9);
        Assert.True(landscape.Width <= 600 + 1e-9 && landscape.Height <= 800 + 1e-9);
    }
}
