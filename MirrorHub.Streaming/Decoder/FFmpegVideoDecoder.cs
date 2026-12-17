using FFmpeg.AutoGen;
using MirrorHub.Streaming.Frames;
using MirrorHub.Streaming.Protocol;

namespace MirrorHub.Streaming.Decoder;

/// <summary>
/// Decodes the scrcpy video stream with libavcodec and converts to BGRA32.
/// </summary>
public unsafe sealed class FFmpegVideoDecoder : IVideoDecoder
{
    private AVCodecContext* _codecContext;
    private AVFrame* _rawFrame;
    private AVPacket* _packet;
    private IPixelConverter? _converter;

    private bool _initialized;
    private bool _disposed;

    public bool IsInitialized => _initialized;

    /// <summary>Which conversion path is in use — "swscale" or "managed".</summary>
    public string? ConverterName => _converter?.Name;

    /// <summary>
    /// The native libraries this decoder cannot run without.
    /// </summary>
    /// <remarks>
    /// swscale is deliberately absent: colour conversion falls back to
    /// <see cref="ManagedPixelConverter"/>, so a bundle without it still
    /// mirrors. avformat is absent too — we are handed elementary streams off a
    /// socket, not a container.
    /// </remarks>
    private static readonly string[] RequiredLibraries = { "avcodec", "avutil", "swresample" };

    /// <summary>
    /// Points FFmpeg.AutoGen at the folder holding the native libraries.
    /// </summary>
    public static void ConfigureSearchPath(string path)
    {
        if (Directory.Exists(path))
        {
            ffmpeg.RootPath = path;
        }
    }

    /// <summary>
    /// Same, but reports what is wrong instead of failing later.
    /// </summary>
    /// <remarks>
    /// Worth the ceremony because the natural failure is so misleading. The
    /// bindings are generated against specific major versions and look for
    /// exactly those sonames, so a folder holding a perfectly good but
    /// differently-versioned FFmpeg produces "DllNotFoundException: avcodec-61"
    /// while <c>avcodec-62.dll</c> sits right there in the listing. Checking
    /// the filenames up front turns that into a sentence someone can act on.
    /// </remarks>
    public static bool TryConfigureSearchPath(string path, out string? problem)
    {
        if (!Directory.Exists(path))
        {
            problem = $"FFmpeg library folder not found: {path}";
            return false;
        }

        var missing = RequiredLibraries
            .Where(lib => !File.Exists(Path.Combine(path, NativeLibraryFileName(lib))))
            .Select(NativeLibraryFileName)
            .ToList();

        if (missing.Count > 0)
        {
            problem = $"Missing FFmpeg libraries in {path}: {string.Join(", ", missing)}. " +
                      "These bindings target the major versions in the filenames; a different " +
                      "FFmpeg build will not load even though it is present.";
            return false;
        }

        ffmpeg.RootPath = path;
        problem = null;
        return true;
    }

    /// <summary>Platform-specific filename for an FFmpeg library at its bound major version.</summary>
    internal static string NativeLibraryFileName(string library)
    {
        var version = ffmpeg.LibraryVersionMap.TryGetValue(library, out var v) ? v : 0;

        if (OperatingSystem.IsWindows()) return $"{library}-{version}.dll";
        if (OperatingSystem.IsMacOS())   return $"lib{library}.{version}.dylib";
        return $"lib{library}.so.{version}";
    }

    public bool Initialize(uint codecId, int initialWidth, int initialHeight)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(FFmpegVideoDecoder));
        DisposeResources();

        try
        {
            var avCodecId = codecId switch
            {
                ScrcpyProtocol.CodecH264 => AVCodecID.AV_CODEC_ID_H264,
                ScrcpyProtocol.CodecH265 => AVCodecID.AV_CODEC_ID_HEVC,
                ScrcpyProtocol.CodecAv1  => AVCodecID.AV_CODEC_ID_AV1,
                _                        => AVCodecID.AV_CODEC_ID_NONE,
            };

            if (avCodecId == AVCodecID.AV_CODEC_ID_NONE) return false;

            var codec = ffmpeg.avcodec_find_decoder(avCodecId);
            if (codec is null) return false;

            _codecContext = ffmpeg.avcodec_alloc_context3(codec);
            if (_codecContext is null) return false;

            // A hint only. The real dimensions come from the SPS in the config
            // packet, and the device is free to disagree with what the session
            // metadata announced.
            _codecContext->width = initialWidth;
            _codecContext->height = initialHeight;

            _codecContext->thread_count = Math.Min(Environment.ProcessorCount, 8);
            _codecContext->thread_type = ffmpeg.FF_THREAD_FRAME | ffmpeg.FF_THREAD_SLICE;

            // scrcpy sends each NAL with its own length-prefixed packet and a
            // config packet up front, so the stream is well-formed at packet
            // granularity — but the first packets after a reconnect can still
            // land mid-GOP. Tell the decoder to keep going rather than fail.
            _codecContext->flags |= ffmpeg.AV_CODEC_FLAG_LOW_DELAY;
            _codecContext->flags2 |= ffmpeg.AV_CODEC_FLAG2_CHUNKS;

            if (ffmpeg.avcodec_open2(_codecContext, codec, null) < 0)
            {
                DisposeResources();
                return false;
            }

            _rawFrame = ffmpeg.av_frame_alloc();
            _packet = ffmpeg.av_packet_alloc();
            if (_rawFrame is null || _packet is null)
            {
                DisposeResources();
                return false;
            }

            // swscale when it is there, managed conversion when it is not.
            // Both produce BGRA and nothing downstream can tell them apart.
            _converter = SwsPixelConverter.IsAvailable
                ? new SwsPixelConverter()
                : new ManagedPixelConverter();

            _initialized = true;
            return true;
        }
        catch (DllNotFoundException)
        {
            DisposeResources();
            return false;
        }
        catch (TypeInitializationException)
        {
            DisposeResources();
            return false;
        }
    }

    public void DecodePacket(VideoPacket videoPacket, IList<DecodedFrame> output)
    {
        if (!_initialized || _disposed) return;
        if (videoPacket.Data.Length == 0) return;

        fixed (byte* pData = videoPacket.Data)
        {
            _packet->data = pData;
            _packet->size = videoPacket.Data.Length;
            _packet->pts = videoPacket.Pts;

            // Config packets carry SPS/PPS (or VPS/SPS/PPS for HEVC). They must
            // be *sent*, not swallowed: without them the decoder has no
            // parameter set and rejects every subsequent frame, so the stream
            // stays blank forever. They produce no picture themselves, which is
            // why the old code's "return true and skip" looked harmless.
            _packet->flags = videoPacket.IsConfig ? ffmpeg.AV_PKT_FLAG_KEY : 0;

            if (ffmpeg.avcodec_send_packet(_codecContext, _packet) < 0)
                return;

            // Drain: one send can complete more than one frame.
            while (true)
            {
                var receiveResult = ffmpeg.avcodec_receive_frame(_codecContext, _rawFrame);
                if (receiveResult < 0) break; // EAGAIN (need more data) or EOF.

                var frame = ConvertFrame(_rawFrame, videoPacket.Pts);
                if (frame is not null) output.Add(frame);

                ffmpeg.av_frame_unref(_rawFrame);
            }
        }
    }

    private DecodedFrame? ConvertFrame(AVFrame* srcFrame, long pts)
    {
        var w = srcFrame->width;
        var h = srcFrame->height;
        if (w <= 0 || h <= 0 || _converter is null) return null;

        var stride = w * 4;

        // A fresh buffer per frame rather than a reused one: the frame is handed
        // to the pipeline and then to the UI thread, and overwriting it on the
        // next decode would tear the picture being presented.
        var destination = new byte[stride * h];

        if (!_converter.TryConvert(srcFrame, destination, stride))
        {
            // The managed converter refuses formats it cannot do exactly —
            // 10-bit, 4:2:2 — rather than approximating them.
            UnsupportedPixelFormat = (AVPixelFormat)srcFrame->format;
            return null;
        }

        return new DecodedFrame(w, h, stride, FramePixelFormat.Bgra32, destination, pts);
    }

    /// <summary>
    /// Set when a frame arrived in a pixel format the active converter cannot
    /// handle. Surfaces as a blank tile otherwise, so it is worth reporting.
    /// </summary>
    public AVPixelFormat? UnsupportedPixelFormat { get; private set; }

    public void Flush()
    {
        if (_initialized && _codecContext is not null)
            ffmpeg.avcodec_flush_buffers(_codecContext);
    }

    private void DisposeResources()
    {
        _initialized = false;

        _converter?.Dispose();
        _converter = null;

        // av_frame_free / av_packet_free null the pointer they are given, so
        // these are safe against a second call — which matters because
        // Initialize() calls this on every entry as well as on each failure
        // path, and Dispose() calls it again afterwards.
        if (_rawFrame is not null)
        {
            fixed (AVFrame** f = &_rawFrame) ffmpeg.av_frame_free(f);
        }

        if (_packet is not null)
        {
            fixed (AVPacket** p = &_packet) ffmpeg.av_packet_free(p);
        }

        if (_codecContext is not null)
        {
            fixed (AVCodecContext** c = &_codecContext) ffmpeg.avcodec_free_context(c);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeResources();
    }
}
