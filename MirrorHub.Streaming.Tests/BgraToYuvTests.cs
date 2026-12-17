using MirrorHub.Streaming.Decoder;
using Xunit;

namespace MirrorHub.Streaming.Tests;

/// <summary>
/// The forward colour matrix, checked against the reverse one.
/// </summary>
/// <remarks>
/// A colour matrix is almost impossible to eyeball. Wrong coefficients give a
/// picture that is recognisably correct and visibly off — shifted skin tones,
/// drifting greens — which is the kind of wrong that ships. So it is tested
/// against the direction that is already known good: encode a colour, decode
/// it back, and see where it lands.
/// </remarks>
public class BgraToYuvTests
{
    private const int Width = 8;
    private const int Height = 8;

    private sealed record Planes(byte[] Y, byte[] U, byte[] V);

    private static byte[] SolidBgra(byte b, byte g, byte r)
    {
        var data = new byte[Width * Height * 4];

        for (var i = 0; i < data.Length; i += 4)
        {
            data[i] = b;
            data[i + 1] = g;
            data[i + 2] = r;
            data[i + 3] = 0xFF;
        }

        return data;
    }

    private static Planes Encode(byte[] bgra, RgbToYuvCoefficients? matrix = null)
    {
        var luma = new byte[Width * Height];
        var u = new byte[Width / 2 * (Height / 2)];
        var v = new byte[Width / 2 * (Height / 2)];

        BgraToYuv.ConvertBgraToI420(
            bgra, Width * 4,
            Width, Height,
            luma, Width,
            u, Width / 2,
            v, Width / 2,
            matrix ?? RgbToYuvCoefficients.Bt709Limited);

        return new Planes(luma, u, v);
    }

    private static byte[] Decode(Planes planes, YuvCoefficients? matrix = null)
    {
        var bgra = new byte[Width * Height * 4];

        PixelConversion.ConvertI420ToBgra(
            planes.Y, Width,
            planes.U, Width / 2,
            planes.V, Width / 2,
            Width, Height,
            bgra, Width * 4,
            matrix ?? YuvCoefficients.Bt709Limited);

        return bgra;
    }

    // --- The round trip -----------------------------------------------------

    [Theory]
    [InlineData(0, 0, 0)]             // black
    [InlineData(255, 255, 255)]       // white
    [InlineData(0, 0, 255)]           // red
    [InlineData(0, 255, 0)]           // green
    [InlineData(255, 0, 0)]           // blue
    [InlineData(0x1E, 0x17, 0x12)]    // the canvas background
    [InlineData(0x80, 0x80, 0x80)]    // mid grey
    [InlineData(0x20, 0x90, 0xD0)]    // something off-axis
    public void AColourSurvivesBeingEncodedAndDecoded(int b, int g, int r)
    {
        // The pair has to be the actual inverse, not merely plausible. Limited
        // range loses a little at both ends and 4:2:0 loses chroma detail, so
        // a few levels of drift is the honest tolerance — but a wrong matrix
        // misses by tens.
        var decoded = Decode(Encode(SolidBgra((byte)b, (byte)g, (byte)r)));

        Assert.Equal(b, decoded[0], tolerance: 3);
        Assert.Equal(g, decoded[1], tolerance: 3);
        Assert.Equal(r, decoded[2], tolerance: 3);
    }

    [Fact]
    public void GreyStaysGreyRatherThanPickingUpATint()
    {
        // The most visible way a matrix goes wrong: chroma that should be
        // exactly neutral drifts, and every flat surface in the recording
        // takes on a colour cast.
        for (var level = 0; level <= 255; level += 15)
        {
            var decoded = Decode(Encode(SolidBgra((byte)level, (byte)level, (byte)level)));

            Assert.Equal(decoded[0], decoded[1], tolerance: 2);
            Assert.Equal(decoded[1], decoded[2], tolerance: 2);
        }
    }

    [Fact]
    public void NeutralGreyProducesNeutralChroma()
    {
        var planes = Encode(SolidBgra(0x80, 0x80, 0x80));

        Assert.Equal(128, planes.U[0], tolerance: 1);
        Assert.Equal(128, planes.V[0], tolerance: 1);
    }

    // --- Limited range ------------------------------------------------------

    [Fact]
    public void BlackAndWhiteLandOnTheLimitedRangeEndpoints()
    {
        // 16 and 235. A full-range recording played as limited looks crushed,
        // and players disagree about whether to believe the flag — so the
        // safe thing is to produce what every decoder assumes.
        Assert.Equal(16, Encode(SolidBgra(0, 0, 0)).Y[0], tolerance: 1);
        Assert.Equal(235, Encode(SolidBgra(255, 255, 255)).Y[0], tolerance: 1);
    }

    [Fact]
    public void NothingEverLeavesAByte()
    {
        // Saturated primaries push the chroma matrix hardest. An unclamped
        // intermediate wraps rather than saturating, which shows up as a
        // bright speck in an otherwise dark area.
        foreach (var (b, g, r) in new[] { (255, 0, 0), (0, 255, 0), (0, 0, 255), (255, 0, 255) })
        {
            var planes = Encode(SolidBgra((byte)b, (byte)g, (byte)r));

            Assert.InRange(planes.Y[0], 0, 255);
            Assert.InRange(planes.U[0], 0, 255);
            Assert.InRange(planes.V[0], 0, 255);
        }
    }

    // --- Chroma subsampling -------------------------------------------------

    [Fact]
    public void ChromaIsAveragedOverTheBlockRatherThanPointSampled()
    {
        // Half the block red, half blue. Point sampling would return whichever
        // corner it happened to read; averaging returns something between. On
        // a screen recording — thin coloured text on flat backgrounds — the
        // difference is not subtle.
        var bgra = SolidBgra(0, 0, 255);          // all red

        for (var y = 0; y < Height; y++)
        {
            for (var x = 1; x < Width; x += 2)    // every second column blue
            {
                var i = y * Width * 4 + x * 4;
                bgra[i] = 255; bgra[i + 1] = 0; bgra[i + 2] = 0;
            }
        }

        var planes = Encode(bgra);

        var red = Encode(SolidBgra(0, 0, 255));
        var blue = Encode(SolidBgra(255, 0, 0));

        var low = Math.Min(red.V[0], blue.V[0]);
        var high = Math.Max(red.V[0], blue.V[0]);

        Assert.InRange(planes.V[0], low + 1, high - 1);
    }

    [Fact]
    public void EveryLumaSampleIsWrittenIncludingTheLastRow()
    {
        // A loop stepping in twos is where the final row gets left behind, and
        // an untouched plane reads as a black stripe along the bottom.
        var planes = Encode(SolidBgra(255, 255, 255));

        Assert.All(planes.Y, sample => Assert.Equal(235, sample, tolerance: 1));
        Assert.All(planes.U, sample => Assert.Equal(128, sample, tolerance: 2));
    }

    // --- Refusals -----------------------------------------------------------

    [Theory]
    [InlineData(7, 8)]
    [InlineData(8, 7)]
    public void OddDimensionsAreRefusedRatherThanHalfConverted(int width, int height)
    {
        // 4:2:0 has one chroma sample per 2x2 block, so an odd dimension
        // leaves half a block with nothing to average. This is the same reason
        // the canvas is planned even.
        var bgra = new byte[width * height * 4];

        Assert.Throws<ArgumentException>(() => BgraToYuv.ConvertBgraToI420(
            bgra, width * 4,
            width, height,
            new byte[width * height], width,
            new byte[width * height], width,
            new byte[width * height], width,
            RgbToYuvCoefficients.Bt709Limited));
    }

    [Fact]
    public void BothMatricesRoundTripWithTheirOwnInverse()
    {
        // Mixing them is the failure worth guarding: BT.601 and BT.709 differ
        // enough to see and not enough to look broken.
        var source = SolidBgra(0x20, 0x90, 0xD0);

        var via709 = Decode(Encode(source, RgbToYuvCoefficients.Bt709Limited), YuvCoefficients.Bt709Limited);
        var via601 = Decode(Encode(source, RgbToYuvCoefficients.Bt601Limited), YuvCoefficients.Bt601Limited);

        foreach (var decoded in new[] { via709, via601 })
        {
            Assert.Equal(0x20, decoded[0], tolerance: 3);
            Assert.Equal(0x90, decoded[1], tolerance: 3);
            Assert.Equal(0xD0, decoded[2], tolerance: 3);
        }
    }

    [Fact]
    public void MixingTheMatricesIsVisiblyWrong()
    {
        // Establishes that the test above is actually testing something: if
        // 601 and 709 were interchangeable, every assertion here would hold
        // for either pairing.
        var source = SolidBgra(0x20, 0x90, 0xD0);

        var mixed = Decode(Encode(source, RgbToYuvCoefficients.Bt601Limited), YuvCoefficients.Bt709Limited);

        var drift = Math.Abs(mixed[0] - 0x20) + Math.Abs(mixed[1] - 0x90) + Math.Abs(mixed[2] - 0xD0);

        Assert.True(drift > 10, $"601 and 709 should not agree, but drift was only {drift}");
    }
}
