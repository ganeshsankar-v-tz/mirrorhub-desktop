using FFmpeg.AutoGen;
using MirrorHub.Streaming.Decoder;
using Xunit;

namespace MirrorHub.Streaming.Tests;

/// <summary>
/// Choosing the colour matrix from what the stream declared.
/// </summary>
/// <remarks>
/// Builds <see cref="AVFrame"/> values directly rather than decoding anything.
/// AVFrame is a plain struct in the bindings, so its fields can be set without
/// loading native FFmpeg — which means this logic is covered on CI, where the
/// FFmpeg binaries are not present.
/// </remarks>
public unsafe class ColorCoefficientTests
{
    private static YuvCoefficients For(AVColorSpace space, AVColorRange range, int height, AVPixelFormat format = AVPixelFormat.AV_PIX_FMT_YUV420P)
    {
        var frame = new AVFrame
        {
            colorspace = space,
            color_range = range,
            height = height,
            format = (int)format,
        };

        return ManagedPixelConverter.CoefficientsFor(&frame);
    }

    [Fact]
    public void DeclaredRec709LimitedIsHonoured()
    {
        Assert.Equal(
            YuvCoefficients.Bt709Limited,
            For(AVColorSpace.AVCOL_SPC_BT709, AVColorRange.AVCOL_RANGE_MPEG, 1080));
    }

    [Fact]
    public void DeclaredRec601LimitedIsHonoured()
    {
        // SMPTE170M and BT470BG are both spellings of the 601 matrix, and a
        // device is free to use either.
        Assert.Equal(
            YuvCoefficients.Bt601Limited,
            For(AVColorSpace.AVCOL_SPC_SMPTE170M, AVColorRange.AVCOL_RANGE_MPEG, 1080));

        Assert.Equal(
            YuvCoefficients.Bt601Limited,
            For(AVColorSpace.AVCOL_SPC_BT470BG, AVColorRange.AVCOL_RANGE_MPEG, 480));
    }

    [Fact]
    public void FullRangeIsHonoured()
    {
        Assert.Equal(
            YuvCoefficients.Bt709Full,
            For(AVColorSpace.AVCOL_SPC_BT709, AVColorRange.AVCOL_RANGE_JPEG, 1080));
    }

    [Fact]
    public void TheDeprecatedJpegPixelFormatImpliesFullRange()
    {
        // YUVJ420P carries the range in the format rather than in color_range,
        // and encoders still emit it. Missing this makes the picture look
        // crushed rather than obviously broken.
        var coefficients = For(
            AVColorSpace.AVCOL_SPC_BT709,
            AVColorRange.AVCOL_RANGE_UNSPECIFIED,
            1080,
            AVPixelFormat.AV_PIX_FMT_YUVJ420P);

        Assert.Equal(YuvCoefficients.Bt709Full, coefficients);
    }

    [Fact]
    public void UnspecifiedFallsBackToResolution()
    {
        // Android encoders frequently declare nothing at all. Resolution is the
        // tiebreak every player uses, and every device we mirror is HD.
        Assert.Equal(
            YuvCoefficients.Bt709Limited,
            For(AVColorSpace.AVCOL_SPC_UNSPECIFIED, AVColorRange.AVCOL_RANGE_UNSPECIFIED, 1080));

        Assert.Equal(
            YuvCoefficients.Bt601Limited,
            For(AVColorSpace.AVCOL_SPC_UNSPECIFIED, AVColorRange.AVCOL_RANGE_UNSPECIFIED, 480));
    }

    [Fact]
    public void Bt2020UsesTheRec709MatrixRatherThanSd()
    {
        // Not strictly correct — BT.2020 has its own matrix — but far closer
        // than falling through to 601, which is what an unhandled case would do.
        Assert.Equal(
            YuvCoefficients.Bt709Limited,
            For(AVColorSpace.AVCOL_SPC_BT2020_NCL, AVColorRange.AVCOL_RANGE_MPEG, 2400));
    }

    [Fact]
    public void TheManagedConverterAcceptsWhatPhonesActuallyProduce()
    {
        Assert.True(ManagedPixelConverter.Supports(AVPixelFormat.AV_PIX_FMT_YUV420P));
        Assert.True(ManagedPixelConverter.Supports(AVPixelFormat.AV_PIX_FMT_NV12));
        Assert.True(ManagedPixelConverter.Supports(AVPixelFormat.AV_PIX_FMT_YUVJ420P));

        // And refuses what it cannot do exactly, rather than approximating.
        Assert.False(ManagedPixelConverter.Supports(AVPixelFormat.AV_PIX_FMT_YUV420P10LE));
        Assert.False(ManagedPixelConverter.Supports(AVPixelFormat.AV_PIX_FMT_YUV422P));
    }
}
