using FFmpeg.AutoGen;

namespace MirrorHub.Streaming.Decoder;

/// <summary>
/// Converts YUV 4:2:0 frames to BGRA without swscale, using
/// <see cref="PixelConversion"/>.
/// </summary>
/// <remarks>
/// Covers exactly the two formats that occur in practice: <c>YUV420P</c> from
/// software H.264/H.265 decode, and <c>NV12</c> from hardware decoders. Anything
/// else — 10-bit HDR, 4:2:2 — returns false rather than guessing, and the
/// decoder says so.
/// </remarks>
internal sealed unsafe class ManagedPixelConverter : IPixelConverter
{
    public string Name => "managed";

    public static bool Supports(AVPixelFormat format) => format switch
    {
        AVPixelFormat.AV_PIX_FMT_YUV420P  => true,
        AVPixelFormat.AV_PIX_FMT_YUVJ420P => true, // deprecated alias, still emitted
        AVPixelFormat.AV_PIX_FMT_NV12     => true,
        _ => false,
    };

    public bool TryConvert(AVFrame* frame, byte[] destination, int destinationStride)
    {
        var format = (AVPixelFormat)frame->format;
        if (!Supports(format)) return false;

        var width = frame->width;
        var height = frame->height;
        if (width <= 0 || height <= 0) return false;

        var lumaStride = frame->linesize[0];
        if (lumaStride <= 0) return false;

        var coefficients = CoefficientsFor(frame);
        var chromaHeight = (height + 1) / 2;

        var luma = new ReadOnlySpan<byte>(frame->data[0], lumaStride * height);

        if (format == AVPixelFormat.AV_PIX_FMT_NV12)
        {
            var chromaStride = frame->linesize[1];
            if (chromaStride <= 0) return false;

            PixelConversion.ConvertNv12ToBgra(
                luma, lumaStride,
                new ReadOnlySpan<byte>(frame->data[1], chromaStride * chromaHeight), chromaStride,
                width, height,
                destination, destinationStride,
                coefficients);

            return true;
        }

        var strideU = frame->linesize[1];
        var strideV = frame->linesize[2];
        if (strideU <= 0 || strideV <= 0) return false;

        PixelConversion.ConvertI420ToBgra(
            luma, lumaStride,
            new ReadOnlySpan<byte>(frame->data[1], strideU * chromaHeight), strideU,
            new ReadOnlySpan<byte>(frame->data[2], strideV * chromaHeight), strideV,
            width, height,
            destination, destinationStride,
            coefficients);

        return true;
    }

    /// <summary>
    /// Reads the colour matrix and range off the frame, falling back to the
    /// resolution heuristic every player uses when the stream does not say.
    /// </summary>
    internal static YuvCoefficients CoefficientsFor(AVFrame* frame)
    {
        var isFullRange =
            (AVColorRange)frame->color_range == AVColorRange.AVCOL_RANGE_JPEG
            || (AVPixelFormat)frame->format == AVPixelFormat.AV_PIX_FMT_YUVJ420P;

        var isRec709 = (AVColorSpace)frame->colorspace switch
        {
            AVColorSpace.AVCOL_SPC_BT709        => true,
            AVColorSpace.AVCOL_SPC_BT2020_NCL   => true,
            AVColorSpace.AVCOL_SPC_BT2020_CL    => true,
            AVColorSpace.AVCOL_SPC_BT470BG      => false,
            AVColorSpace.AVCOL_SPC_SMPTE170M    => false,

            // Unspecified is common — Android encoders frequently omit it. HD
            // and above means BT.709 in every practical case, and every device
            // we mirror is at least 720p.
            _ => frame->height >= 720,
        };

        return YuvCoefficients.For(isRec709, isFullRange);
    }

    public void Dispose() { }
}
