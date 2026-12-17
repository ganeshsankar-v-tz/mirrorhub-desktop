using MirrorHub.Streaming.Decoder;
using Xunit;

namespace MirrorHub.Streaming.Tests;

/// <summary>
/// YUV → BGRA in managed code. Correctness here is not obvious by inspection:
/// a wrong coefficient or a swapped channel still produces a plausible picture,
/// so these tests pin known colours, the vector/scalar agreement, and the edge
/// cases around odd sizes and padded strides.
/// </summary>
public class PixelConversionTests
{
    private const int Bgra = 4;

    private sealed record Planar(byte[] Y, int StrideY, byte[] U, int StrideU, byte[] V, int StrideV);

    /// <summary>A solid-colour I420 image, which is the easiest thing to reason about.</summary>
    private static Planar SolidI420(int width, int height, byte y, byte u, byte v)
    {
        var chromaWidth = (width + 1) / 2;
        var chromaHeight = (height + 1) / 2;

        var luma = new byte[width * height];
        Array.Fill(luma, y);

        var cu = new byte[chromaWidth * chromaHeight];
        Array.Fill(cu, u);

        var cv = new byte[chromaWidth * chromaHeight];
        Array.Fill(cv, v);

        return new Planar(luma, width, cu, chromaWidth, cv, chromaWidth);
    }

    private static byte[] Convert(Planar source, int width, int height, YuvCoefficients coefficients, int? stride = null)
    {
        var destinationStride = stride ?? width * Bgra;
        var destination = new byte[destinationStride * height];

        PixelConversion.ConvertI420ToBgra(
            source.Y, source.StrideY,
            source.U, source.StrideU,
            source.V, source.StrideV,
            width, height,
            destination, destinationStride,
            coefficients);

        return destination;
    }

    private static (byte B, byte G, byte R, byte A) PixelAt(byte[] image, int stride, int x, int y)
    {
        var offset = y * stride + x * Bgra;
        return (image[offset], image[offset + 1], image[offset + 2], image[offset + 3]);
    }

    // --- Known colours ------------------------------------------------------

    [Fact]
    public void LimitedRangeBlackBecomesBlackNotDarkGrey()
    {
        // Y=16 is black in limited range. Treating it as full range leaves it
        // at RGB 16 — a washed-out black that looks "nearly right", which is
        // exactly why the range has to come from the stream.
        var image = Convert(SolidI420(16, 16, 16, 128, 128), 16, 16, YuvCoefficients.Bt709Limited);
        var (b, g, r, a) = PixelAt(image, 16 * Bgra, 4, 4);

        Assert.Equal(0, r);
        Assert.Equal(0, g);
        Assert.Equal(0, b);
        Assert.Equal(255, a);
    }

    [Fact]
    public void LimitedRangeWhiteBecomesWhite()
    {
        var image = Convert(SolidI420(16, 16, 235, 128, 128), 16, 16, YuvCoefficients.Bt709Limited);
        var (b, g, r, _) = PixelAt(image, 16 * Bgra, 8, 8);

        Assert.Equal(255, r);
        Assert.Equal(255, g);
        Assert.Equal(255, b);
    }

    [Fact]
    public void FullRangeGreyRoundTrips()
    {
        var image = Convert(SolidI420(16, 16, 128, 128, 128), 16, 16, YuvCoefficients.Bt601Full);
        var (b, g, r, _) = PixelAt(image, 16 * Bgra, 1, 1);

        Assert.Equal(128, r);
        Assert.Equal(128, g);
        Assert.Equal(128, b);
    }

    [Fact]
    public void ChannelsAreNotSwapped()
    {
        // The classic failure: a red picture that renders blue. Red is high V,
        // low U; blue is the reverse.
        var reddish = Convert(SolidI420(16, 16, 128, 90, 240), 16, 16, YuvCoefficients.Bt601Full);
        var (rb, rg, rr, _) = PixelAt(reddish, 16 * Bgra, 2, 2);
        Assert.True(rr > rg && rr > rb, $"expected red-dominant, got R{rr} G{rg} B{rb}");

        var bluish = Convert(SolidI420(16, 16, 128, 240, 110), 16, 16, YuvCoefficients.Bt601Full);
        var (bb, bg, br, _) = PixelAt(bluish, 16 * Bgra, 2, 2);
        Assert.True(bb > bg && bb > br, $"expected blue-dominant, got R{br} G{bg} B{bb}");
    }

    [Fact]
    public void AlphaIsAlwaysOpaque()
    {
        var image = Convert(SolidI420(20, 20, 100, 60, 200), 20, 20, YuvCoefficients.Bt709Limited);

        for (var y = 0; y < 20; y++)
            for (var x = 0; x < 20; x++)
                Assert.Equal(255, PixelAt(image, 20 * Bgra, x, y).A);
    }

    [Fact]
    public void OutOfGamutValuesClampRatherThanWrap()
    {
        // Y=255 with extreme chroma overflows the matrix. Without clamping the
        // byte cast wraps and a bright highlight comes out black.
        var image = Convert(SolidI420(16, 16, 255, 255, 255), 16, 16, YuvCoefficients.Bt709Limited);
        var (b, g, r, _) = PixelAt(image, 16 * Bgra, 0, 0);

        Assert.Equal(255, r);
        Assert.InRange(g, 0, 255);
        Assert.InRange(b, 0, 255);
    }

    [Fact]
    public void Bt601AndBt709DisagreeAsTheyShould()
    {
        // If these matched, the matrix selection would be doing nothing.
        var source = SolidI420(16, 16, 150, 90, 200);

        var sd = Convert(source, 16, 16, YuvCoefficients.Bt601Limited);
        var hd = Convert(source, 16, 16, YuvCoefficients.Bt709Limited);

        Assert.NotEqual(sd, hd);
    }

    // --- Vector / scalar agreement ------------------------------------------

    [Fact]
    public void TheVectorPathAgreesWithTheScalarTailExactly()
    {
        // 16 pixels per vector iteration, so a width of 16+n runs the vector
        // path for the first 16 and the scalar tail for the rest. Filling both
        // halves with identical data makes any divergence between the two
        // implementations show up as a mismatch within one row.
        const int width = 24;
        const int height = 4;

        var random = new Random(20260924);
        var luma = new byte[width * height];
        var chromaWidth = (width + 1) / 2;
        var chromaHeight = (height + 1) / 2;
        var u = new byte[chromaWidth * chromaHeight];
        var v = new byte[chromaWidth * chromaHeight];

        // Same 8-pixel pattern repeated, so pixel x and pixel x+16 are equal.
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                luma[y * width + x] = (byte)(x % 8 * 31 + y);

        for (var y = 0; y < chromaHeight; y++)
            for (var x = 0; x < chromaWidth; x++)
            {
                u[y * chromaWidth + x] = (byte)(x % 4 * 61 + 7);
                v[y * chromaWidth + x] = (byte)(x % 4 * 37 + 19);
            }

        _ = random;

        var image = Convert(
            new Planar(luma, width, u, chromaWidth, v, chromaWidth),
            width, height, YuvCoefficients.Bt709Limited);

        for (var y = 0; y < height; y++)
            for (var x = 0; x < 8; x++)
            {
                // x is inside the vector block, x+16 is in the scalar tail.
                Assert.Equal(PixelAt(image, width * Bgra, x, y), PixelAt(image, width * Bgra, x + 16, y));
            }
    }

    [Fact]
    public void RandomImagesConvertWithoutCrashingAtAnyWidth()
    {
        // Sweeps the vector/tail boundary in both directions.
        var random = new Random(7);

        for (var width = 1; width <= 40; width++)
        {
            const int height = 3;
            var chromaWidth = (width + 1) / 2;
            var chromaHeight = (height + 1) / 2;

            var luma = new byte[width * height];
            var u = new byte[chromaWidth * chromaHeight];
            var v = new byte[chromaWidth * chromaHeight];
            random.NextBytes(luma);
            random.NextBytes(u);
            random.NextBytes(v);

            var image = Convert(
                new Planar(luma, width, u, chromaWidth, v, chromaWidth),
                width, height, YuvCoefficients.Bt709Limited);

            Assert.Equal(width * Bgra * height, image.Length);
            Assert.All(Enumerable.Range(0, width), x => Assert.Equal(255, PixelAt(image, width * Bgra, x, 0).A));
        }
    }

    // --- Geometry -----------------------------------------------------------

    [Fact]
    public void OddDimensionsDoNotReadPastTheChromaPlane()
    {
        // 4:2:0 chroma is ceil(w/2) x ceil(h/2). An odd width leaves the last
        // chroma sample covering a single pixel, and assuming pairs reads one
        // byte past the row.
        var image = Convert(SolidI420(15, 9, 120, 100, 150), 15, 9, YuvCoefficients.Bt709Limited);

        Assert.Equal(15 * Bgra * 9, image.Length);
        Assert.Equal(PixelAt(image, 15 * Bgra, 13, 8), PixelAt(image, 15 * Bgra, 14, 8));
    }

    [Fact]
    public void APaddedDestinationStrideIsRespected()
    {
        // Avalonia pads bitmap rows to its own alignment, so the destination
        // stride is routinely wider than width*4. Writing rows contiguously
        // anyway shears the picture diagonally.
        const int width = 10;
        const int height = 4;
        const int stride = 10 * Bgra + 12;

        var image = Convert(SolidI420(width, height, 235, 128, 128), width, height, YuvCoefficients.Bt709Limited, stride);

        for (var y = 0; y < height; y++)
        {
            Assert.Equal(255, PixelAt(image, stride, 0, y).R);
            Assert.Equal(255, PixelAt(image, stride, width - 1, y).R);

            // The padding between rows must be left alone.
            for (var p = width * Bgra; p < stride; p++)
                Assert.Equal(0, image[y * stride + p]);
        }
    }

    [Fact]
    public void ASourceStrideWiderThanTheImageIsRespected()
    {
        // FFmpeg aligns its planes, so linesize is almost never equal to width.
        const int width = 9;
        const int height = 4;
        const int lumaStride = 32;
        const int chromaStride = 16;

        var luma = new byte[lumaStride * height];
        var u = new byte[chromaStride * ((height + 1) / 2)];
        var v = new byte[chromaStride * ((height + 1) / 2)];

        Array.Fill(luma, (byte)16);          // padding included
        Array.Fill(u, (byte)128);
        Array.Fill(v, (byte)128);

        // Make the real pixels white; the padding stays black.
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                luma[y * lumaStride + x] = 235;

        var destination = new byte[width * Bgra * height];
        PixelConversion.ConvertI420ToBgra(
            luma, lumaStride, u, chromaStride, v, chromaStride,
            width, height, destination, width * Bgra, YuvCoefficients.Bt709Limited);

        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                Assert.Equal(255, PixelAt(destination, width * Bgra, x, y).R);
    }

    [Fact]
    public void ADestinationTooSmallIsRejectedRatherThanOverrunning()
    {
        var source = SolidI420(16, 16, 128, 128, 128);
        var tooSmall = new byte[16 * Bgra * 16 - 1];

        Assert.Throws<ArgumentException>(() => PixelConversion.ConvertI420ToBgra(
            source.Y, source.StrideY, source.U, source.StrideU, source.V, source.StrideV,
            16, 16, tooSmall, 16 * Bgra, YuvCoefficients.Bt709Limited));
    }

    [Fact]
    public void ATooNarrowStrideIsRejected()
    {
        var source = SolidI420(16, 16, 128, 128, 128);
        var destination = new byte[16 * Bgra * 16];

        Assert.Throws<ArgumentOutOfRangeException>(() => PixelConversion.ConvertI420ToBgra(
            source.Y, source.StrideY, source.U, source.StrideU, source.V, source.StrideV,
            16, 16, destination, 16 * Bgra - 4, YuvCoefficients.Bt709Limited));
    }

    // --- NV12 ---------------------------------------------------------------

    [Fact]
    public void Nv12MatchesI420ForTheSameImage()
    {
        // NV12 is I420 with the chroma planes interleaved, so the same picture
        // must convert identically. A U/V swap in the de-interleave is the
        // usual bug and shows as skin tones going green.
        const int width = 18;
        const int height = 6;
        const int chromaWidth = width / 2;
        const int chromaHeight = height / 2;

        var random = new Random(99);
        var luma = new byte[width * height];
        var u = new byte[chromaWidth * chromaHeight];
        var v = new byte[chromaWidth * chromaHeight];
        random.NextBytes(luma);
        random.NextBytes(u);
        random.NextBytes(v);

        var interleaved = new byte[chromaWidth * 2 * chromaHeight];
        for (var y = 0; y < chromaHeight; y++)
            for (var x = 0; x < chromaWidth; x++)
            {
                interleaved[y * chromaWidth * 2 + x * 2] = u[y * chromaWidth + x];
                interleaved[y * chromaWidth * 2 + x * 2 + 1] = v[y * chromaWidth + x];
            }

        var fromPlanar = new byte[width * Bgra * height];
        PixelConversion.ConvertI420ToBgra(
            luma, width, u, chromaWidth, v, chromaWidth,
            width, height, fromPlanar, width * Bgra, YuvCoefficients.Bt709Limited);

        var fromSemiPlanar = new byte[width * Bgra * height];
        PixelConversion.ConvertNv12ToBgra(
            luma, width, interleaved, chromaWidth * 2,
            width, height, fromSemiPlanar, width * Bgra, YuvCoefficients.Bt709Limited);

        Assert.Equal(fromPlanar, fromSemiPlanar);
    }

    [Fact]
    public void AZeroSizedImageIsANoOp()
    {
        // A tile measured before its first frame.
        PixelConversion.ConvertI420ToBgra(
            Array.Empty<byte>(), 0, Array.Empty<byte>(), 0, Array.Empty<byte>(), 0,
            0, 0, Array.Empty<byte>(), 0, YuvCoefficients.Bt709Limited);
    }
}
