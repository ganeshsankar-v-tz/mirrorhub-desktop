using FFmpeg.AutoGen;

namespace MirrorHub.Streaming.Decoder;

/// <summary>
/// Converts via libswscale, when it is present.
/// </summary>
/// <remarks>
/// The faster and more general path — it handles every pixel format, not just
/// 4:2:0 — but it needs a native library that scrcpy's FFmpeg bundle does not
/// include, so it is used only when <see cref="IsAvailable"/> says so.
/// </remarks>
internal sealed unsafe class SwsPixelConverter : IPixelConverter
{
    private SwsContext* _context;
    private int _width;
    private int _height;
    private AVPixelFormat _format = AVPixelFormat.AV_PIX_FMT_NONE;

    public string Name => "swscale";

    private static bool? _available;

    /// <summary>
    /// Whether libswscale can be loaded, probed once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Probed by calling the cheapest function in the library rather than by
    /// looking for a file: resolving the search path is FFmpeg.AutoGen's job,
    /// and the only question that matters is whether the call works.
    /// </para>
    /// <para>
    /// The catch is deliberately unfiltered. This is a capability probe, so any
    /// failure means the same thing — use the managed converter — and the
    /// bindings are not consistent about how they report a missing library:
    /// the dynamic loader raises <see cref="NotSupportedException"/> for an
    /// unresolved entry point, but a missing file, an architecture mismatch or
    /// a failed static initialiser each surface differently. Enumerating them
    /// would be a list we discover we got wrong in the field, as a crash on
    /// startup.
    /// </para>
    /// </remarks>
    public static bool IsAvailable
    {
        get
        {
            if (_available.HasValue) return _available.Value;

            try
            {
                _ = ffmpeg.swscale_version();
                _available = true;
            }
            catch
            {
                _available = false;
            }

            return _available.Value;
        }
    }

    public bool TryConvert(AVFrame* frame, byte[] destination, int destinationStride)
    {
        var width = frame->width;
        var height = frame->height;
        var format = (AVPixelFormat)frame->format;

        if (width <= 0 || height <= 0 || format == AVPixelFormat.AV_PIX_FMT_NONE) return false;

        // Rebuild only when something actually changed. sws_getCachedContext
        // inspects the old context to decide, so the tracked values have to move
        // with it or a rotation keeps scaling to the previous size.
        if (_context is null || width != _width || height != _height || format != _format)
        {
            _context = ffmpeg.sws_getCachedContext(
                _context,
                width, height, format,
                width, height, AVPixelFormat.AV_PIX_FMT_BGRA,
                (int)SwsFlags.SWS_BILINEAR,
                null, null, null);

            _width = width;
            _height = height;
            _format = format;
        }

        if (_context is null) return false;

        fixed (byte* pDestination = destination)
        {
            var destinationData = new byte_ptrArray4 { [0] = pDestination };
            var destinationLineSize = new int_array4 { [0] = destinationStride };

            ffmpeg.sws_scale(
                _context,
                frame->data,
                frame->linesize,
                0,
                height,
                destinationData,
                destinationLineSize);
        }

        return true;
    }

    public void Dispose()
    {
        if (_context is null) return;

        ffmpeg.sws_freeContext(_context);
        _context = null;
    }
}
