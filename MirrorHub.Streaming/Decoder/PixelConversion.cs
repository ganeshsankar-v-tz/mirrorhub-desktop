using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace MirrorHub.Streaming.Decoder;

/// <summary>
/// YUV 4:2:0 → BGRA32, in managed code.
/// </summary>
/// <remarks>
/// <para>
/// This exists so that mirroring works without swscale. scrcpy bundles avcodec,
/// avutil and swresample but not swscale — it has no use for it — so depending
/// on swscale would mean sourcing and shipping an extra native library, matched
/// by major version, for every RID we support, and getting it signed and
/// notarised on macOS. Converting in managed code removes that from the
/// packaging problem entirely and costs one well-tested file.
/// </para>
/// <para>
/// Integer fixed point throughout, not floats: the result is exactly
/// reproducible across platforms and architectures, which is what makes the
/// SIMD and scalar paths comparable in a test.
/// </para>
/// </remarks>
public static unsafe class PixelConversion
{
    /// <summary>
    /// Converts planar I420 (separate Y, U and V planes) to BGRA32.
    /// </summary>
    /// <remarks>
    /// Chroma is half resolution in both directions, so each U/V sample covers
    /// a 2×2 block of pixels. Rather than recomputing which chroma sample each
    /// pixel needs, each chroma row is expanded to full width once and reused
    /// for the two luma rows it covers.
    /// </remarks>
    public static void ConvertI420ToBgra(
        ReadOnlySpan<byte> luma, int lumaStride,
        ReadOnlySpan<byte> chromaU, int chromaUStride,
        ReadOnlySpan<byte> chromaV, int chromaVStride,
        int width, int height,
        Span<byte> destination, int destinationStride,
        YuvCoefficients coefficients)
    {
        Validate(width, height, destination.Length, destinationStride);
        if (width == 0 || height == 0) return;

        var chromaWidth = (width + 1) / 2;

        // One scratch row per plane, reused for every row pair.
        var expandedU = new byte[width];
        var expandedV = new byte[width];

        fixed (byte* pLuma = luma)
        fixed (byte* pU = chromaU)
        fixed (byte* pV = chromaV)
        fixed (byte* pDst = destination)
        fixed (byte* pExpandedU = expandedU)
        fixed (byte* pExpandedV = expandedV)
        {
            for (var y = 0; y < height; y++)
            {
                var chromaRow = y / 2;

                // Only re-expand when moving to a new chroma row: rows 0 and 1
                // share one, rows 2 and 3 the next, and so on.
                if (y % 2 == 0 || y == 0)
                {
                    ExpandChromaRow(pU + (long)chromaRow * chromaUStride, pExpandedU, chromaWidth, width);
                    ExpandChromaRow(pV + (long)chromaRow * chromaVStride, pExpandedV, chromaWidth, width);
                }

                ConvertRow(
                    pLuma + (long)y * lumaStride,
                    pExpandedU,
                    pExpandedV,
                    pDst + (long)y * destinationStride,
                    width,
                    coefficients);
            }
        }
    }

    /// <summary>
    /// Converts semi-planar NV12 (Y plane plus one interleaved UV plane) to
    /// BGRA32. This is what hardware decoders hand back.
    /// </summary>
    public static void ConvertNv12ToBgra(
        ReadOnlySpan<byte> luma, int lumaStride,
        ReadOnlySpan<byte> chroma, int chromaStride,
        int width, int height,
        Span<byte> destination, int destinationStride,
        YuvCoefficients coefficients)
    {
        Validate(width, height, destination.Length, destinationStride);
        if (width == 0 || height == 0) return;

        var chromaWidth = (width + 1) / 2;

        var expandedU = new byte[width];
        var expandedV = new byte[width];

        fixed (byte* pLuma = luma)
        fixed (byte* pChroma = chroma)
        fixed (byte* pDst = destination)
        fixed (byte* pExpandedU = expandedU)
        fixed (byte* pExpandedV = expandedV)
        {
            for (var y = 0; y < height; y++)
            {
                var chromaRow = y / 2;

                if (y % 2 == 0 || y == 0)
                {
                    var source = pChroma + (long)chromaRow * chromaStride;

                    for (var x = 0; x < chromaWidth; x++)
                    {
                        var u = source[x * 2];
                        var v = source[x * 2 + 1];

                        var left = x * 2;
                        pExpandedU[left] = u;
                        pExpandedV[left] = v;

                        // Guarded because an odd width leaves the last chroma
                        // sample covering only one pixel.
                        var right = left + 1;
                        if (right < width)
                        {
                            pExpandedU[right] = u;
                            pExpandedV[right] = v;
                        }
                    }
                }

                ConvertRow(
                    pLuma + (long)y * lumaStride,
                    pExpandedU,
                    pExpandedV,
                    pDst + (long)y * destinationStride,
                    width,
                    coefficients);
            }
        }
    }

    private static void ExpandChromaRow(byte* source, byte* destination, int chromaWidth, int width)
    {
        for (var x = 0; x < chromaWidth; x++)
        {
            var sample = source[x];
            var left = x * 2;

            destination[left] = sample;

            var right = left + 1;
            if (right < width) destination[right] = sample;
        }
    }

    /// <summary>
    /// One row. Dispatches to the vector path where the hardware has it and
    /// falls back to scalar for the tail and for machines without it — both
    /// produce bit-identical output, which is what
    /// <c>PixelConversionTests</c> asserts.
    /// </summary>
    private const int VectorPixels = 16;

    private static void ConvertRow(
        byte* luma, byte* chromaU, byte* chromaV, byte* destination,
        int width, YuvCoefficients coefficients)
    {
        var x = 0;

        if (Vector128.IsHardwareAccelerated && width >= VectorPixels)
            x = ConvertRowVectorized(luma, chromaU, chromaV, destination, width, coefficients);

        for (; x < width; x++)
        {
            ConvertPixel(
                luma[x], chromaU[x], chromaV[x],
                destination + x * 4,
                coefficients);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ConvertPixel(byte y, byte u, byte v, byte* destination, YuvCoefficients c)
    {
        var luma = (y - c.LumaOffset) * c.LumaCoefficient + YuvCoefficients.Rounding;
        var cb = u - 128;
        var cr = v - 128;

        var r = (luma + c.RedV * cr) >> YuvCoefficients.FractionBits;
        var g = (luma - c.GreenU * cb - c.GreenV * cr) >> YuvCoefficients.FractionBits;
        var b = (luma + c.BlueU * cb) >> YuvCoefficients.FractionBits;

        destination[0] = ClampToByte(b);
        destination[1] = ClampToByte(g);
        destination[2] = ClampToByte(r);
        destination[3] = 255;
    }

    /// <summary>
    /// Processes 16 pixels per iteration, returning the index where the
    /// remainder starts.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The trick that makes this portable is assembling BGRA arithmetically
    /// rather than by shuffling bytes. A BGRA pixel in memory is B, G, R, A —
    /// which little-endian is the int <c>A&lt;&lt;24 | R&lt;&lt;16 | G&lt;&lt;8 | B</c>. Clamp
    /// each channel with Min/Max, shift, OR them together, and four pixels fall
    /// out as one <see cref="Vector128{T}"/> of int ready to store. No shuffle
    /// intrinsic, so the same code runs on x64 and ARM.
    /// </para>
    /// <para>
    /// Every operation used here has a software fallback, so this stays correct
    /// on hardware without SIMD — it is only gated on
    /// <c>IsHardwareAccelerated</c> so that such hardware takes the simpler
    /// scalar loop instead.
    /// </para>
    /// </remarks>
    private static int ConvertRowVectorized(
        byte* luma, byte* chromaU, byte* chromaV, byte* destination,
        int width, YuvCoefficients c)
    {
        var lumaCoefficient = Vector128.Create(c.LumaCoefficient);
        var lumaOffset = Vector128.Create(c.LumaOffset);
        var redV = Vector128.Create(c.RedV);
        var greenU = Vector128.Create(c.GreenU);
        var greenV = Vector128.Create(c.GreenV);
        var blueU = Vector128.Create(c.BlueU);
        var half = Vector128.Create(128);
        var rounding = Vector128.Create(YuvCoefficients.Rounding);
        var zero = Vector128<int>.Zero;
        var max = Vector128.Create(255);
        var alpha = Vector128.Create(unchecked((int)0xFF000000));

        var x = 0;

        for (; x <= width - VectorPixels; x += VectorPixels)
        {
            var (yLow, yHigh) = Vector128.Widen(Vector128.Load(luma + x));
            var (uLow, uHigh) = Vector128.Widen(Vector128.Load(chromaU + x));
            var (vLow, vHigh) = Vector128.Widen(Vector128.Load(chromaV + x));

            var (y0, y1) = Vector128.Widen(yLow);
            var (y2, y3) = Vector128.Widen(yHigh);
            var (u0, u1) = Vector128.Widen(uLow);
            var (u2, u3) = Vector128.Widen(uHigh);
            var (v0, v1) = Vector128.Widen(vLow);
            var (v2, v3) = Vector128.Widen(vHigh);

            var target = destination + x * 4;

            Store(target, Pack(y0.AsInt32(), u0.AsInt32(), v0.AsInt32()));
            Store(target + 16, Pack(y1.AsInt32(), u1.AsInt32(), v1.AsInt32()));
            Store(target + 32, Pack(y2.AsInt32(), u2.AsInt32(), v2.AsInt32()));
            Store(target + 48, Pack(y3.AsInt32(), u3.AsInt32(), v3.AsInt32()));
        }

        return x;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        Vector128<int> Pack(Vector128<int> y, Vector128<int> u, Vector128<int> v)
        {
            var scaledLuma = (y - lumaOffset) * lumaCoefficient + rounding;
            var cb = u - half;
            var cr = v - half;

            var r = Clamp(Vector128.ShiftRightArithmetic(scaledLuma + redV * cr, YuvCoefficients.FractionBits));
            var g = Clamp(Vector128.ShiftRightArithmetic(scaledLuma - greenU * cb - greenV * cr, YuvCoefficients.FractionBits));
            var b = Clamp(Vector128.ShiftRightArithmetic(scaledLuma + blueU * cb, YuvCoefficients.FractionBits));

            return alpha
                 | Vector128.ShiftLeft(r, 16)
                 | Vector128.ShiftLeft(g, 8)
                 | b;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        Vector128<int> Clamp(Vector128<int> value) => Vector128.Min(Vector128.Max(value, zero), max);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void Store(byte* target, Vector128<int> pixels) => Vector128.Store(pixels.AsByte(), target);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ClampToByte(int value)
        => value < 0 ? (byte)0 : value > 255 ? (byte)255 : (byte)value;

    private static void Validate(int width, int height, int destinationLength, int destinationStride)
    {
        if (width < 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (width == 0 || height == 0) return;

        if (destinationStride < width * 4)
            throw new ArgumentOutOfRangeException(
                nameof(destinationStride),
                $"Stride {destinationStride} cannot hold {width} BGRA pixels.");

        var required = (long)destinationStride * (height - 1) + (long)width * 4;
        if (destinationLength < required)
            throw new ArgumentException(
                $"Destination holds {destinationLength} bytes but {required} are needed for {width}x{height}.",
                nameof(destinationLength));
    }
}
