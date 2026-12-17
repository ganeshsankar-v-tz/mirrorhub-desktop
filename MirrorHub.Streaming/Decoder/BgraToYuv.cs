namespace MirrorHub.Streaming.Decoder;

/// <summary>
/// The forward matrix: BGRA32 → YUV 4:2:0, as 16-bit fixed point.
/// </summary>
/// <remarks>
/// The inverse of <see cref="YuvCoefficients"/>, and it has to be the matching
/// inverse. Composing a BT.709 mirror and encoding it with the BT.601 matrix
/// gives a recording that is recognisably right and visibly off — shifted skin
/// tones, and greens that drift — which is the kind of wrong that ships,
/// because nobody can point at one pixel and call it a bug.
/// </remarks>
public readonly record struct RgbToYuvCoefficients(
    int YR, int YG, int YB,
    int UR, int UG, int UB,
    int VR, int VG, int VB,
    int LumaOffset)
{
    public const int FractionBits = YuvCoefficients.FractionBits;
    public const int Rounding = YuvCoefficients.Rounding;

    /// <summary>BT.709, limited range (16–235). What we encode to.</summary>
    /// <remarks>
    /// Limited range because that is what every H.264 decoder assumes when a
    /// stream says nothing, and what phones produce. A full-range recording
    /// played as limited looks crushed — blacks blocked up, highlights clipped
    /// — and players disagree about whether to believe the flag.
    /// </remarks>
    public static readonly RgbToYuvCoefficients Bt709Limited = new(
        // Y = 0.2126 R + 0.7152 G + 0.0722 B, scaled to 16..235
        YR: 11966, YG: 40254, YB: 4064,
        // U = (B - Y) / 1.8556, scaled to 16..240, offset 128
        UR: -6596, UG: -22189, UB: 28784,
        // V = (R - Y) / 1.5748, same scaling
        VR: 28784, VG: -26145, VB: -2639,
        LumaOffset: 16);

    /// <summary>BT.601, limited range. Kept so the pair stays symmetrical.</summary>
    public static readonly RgbToYuvCoefficients Bt601Limited = new(
        YR: 16829, YG: 33039, YB: 6416,
        UR: -9714, UG: -19071, UB: 28784,
        VR: 28784, VG: -24103, VB: -4681,
        LumaOffset: 16);
}

/// <summary>
/// Converts the composed picture into what an encoder wants.
/// </summary>
/// <remarks>
/// <para>
/// Managed, for the same reason the reverse direction is: it keeps swscale out
/// of the packaging problem. That was already decided for decode — see
/// <see cref="PixelConversion"/> — and having one direction managed and the
/// other not would put the library back.
/// </para>
/// <para>
/// Chroma is averaged over each 2×2 block rather than point-sampled. Point
/// sampling is a line of code cheaper and throws away three quarters of the
/// colour information; on a screen recording, which is full of thin coloured
/// text on flat backgrounds, the difference is not subtle.
/// </para>
/// </remarks>
public static class BgraToYuv
{
    /// <summary>
    /// Converts <paramref name="source"/> into the three planes of an I420
    /// frame.
    /// </summary>
    /// <remarks>
    /// <paramref name="width"/> and <paramref name="height"/> must be even.
    /// 4:2:0 has one chroma sample per 2×2 block, so an odd dimension leaves
    /// half a block at the edge with nothing to average — which is the same
    /// reason the canvas is planned even in the first place.
    /// </remarks>
    public static void ConvertBgraToI420(
        ReadOnlySpan<byte> source, int sourceStride,
        int width, int height,
        Span<byte> luma, int lumaStride,
        Span<byte> chromaU, int chromaUStride,
        Span<byte> chromaV, int chromaVStride,
        RgbToYuvCoefficients coefficients)
    {
        if ((width & 1) != 0 || (height & 1) != 0)
            throw new ArgumentException("4:2:0 needs even dimensions.", nameof(width));

        if (width <= 0 || height <= 0) return;

        const int shift = RgbToYuvCoefficients.FractionBits;
        const int round = RgbToYuvCoefficients.Rounding;

        for (var y = 0; y < height; y += 2)
        {
            var topRow = source.Slice(y * sourceStride, sourceStride);
            var bottomRow = source.Slice((y + 1) * sourceStride, sourceStride);

            var topLuma = luma.Slice(y * lumaStride, lumaStride);
            var bottomLuma = luma.Slice((y + 1) * lumaStride, lumaStride);

            var uRow = chromaU.Slice(y / 2 * chromaUStride, chromaUStride);
            var vRow = chromaV.Slice(y / 2 * chromaVStride, chromaVStride);

            for (var x = 0; x < width; x += 2)
            {
                var offset = x * 4;

                // Four pixels of the block, kept so chroma can average them.
                var b0 = topRow[offset];     var g0 = topRow[offset + 1];     var r0 = topRow[offset + 2];
                var b1 = topRow[offset + 4]; var g1 = topRow[offset + 5];     var r1 = topRow[offset + 6];
                var b2 = bottomRow[offset];     var g2 = bottomRow[offset + 1];     var r2 = bottomRow[offset + 2];
                var b3 = bottomRow[offset + 4]; var g3 = bottomRow[offset + 5];     var r3 = bottomRow[offset + 6];

                topLuma[x] = Luma(r0, g0, b0, coefficients);
                topLuma[x + 1] = Luma(r1, g1, b1, coefficients);
                bottomLuma[x] = Luma(r2, g2, b2, coefficients);
                bottomLuma[x + 1] = Luma(r3, g3, b3, coefficients);

                // Averaged before the matrix rather than after. Averaging four
                // already-converted chroma samples costs four matrix
                // multiplies instead of one and gives the same answer, because
                // the matrix is linear.
                var r = (r0 + r1 + r2 + r3 + 2) >> 2;
                var g = (g0 + g1 + g2 + g3 + 2) >> 2;
                var b = (b0 + b1 + b2 + b3 + 2) >> 2;

                var u = (coefficients.UR * r + coefficients.UG * g + coefficients.UB * b + round) >> shift;
                var v = (coefficients.VR * r + coefficients.VG * g + coefficients.VB * b + round) >> shift;

                uRow[x / 2] = Clamp(u + 128);
                vRow[x / 2] = Clamp(v + 128);
            }
        }
    }

    private static byte Luma(byte r, byte g, byte b, RgbToYuvCoefficients c)
    {
        const int shift = RgbToYuvCoefficients.FractionBits;
        const int round = RgbToYuvCoefficients.Rounding;

        var y = (c.YR * r + c.YG * g + c.YB * b + round) >> shift;

        return Clamp(y + c.LumaOffset);
    }

    private static byte Clamp(int value)
        => value < 0 ? (byte)0 : value > 255 ? (byte)255 : (byte)value;
}
