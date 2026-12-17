using FFmpeg.AutoGen;

namespace MirrorHub.Streaming.Decoder;

/// <summary>
/// Turns a decoded <see cref="AVFrame"/> into BGRA32 bytes.
/// </summary>
/// <remarks>
/// Two implementations, because the natural one is not always available:
/// swscale is the fast, general path but is not part of the FFmpeg set scrcpy
/// bundles, while <see cref="ManagedPixelConverter"/> needs nothing beyond the
/// runtime and covers the formats a phone actually produces. The decoder picks
/// at initialisation and neither the pipeline nor the UI can tell which ran.
/// </remarks>
internal unsafe interface IPixelConverter : IDisposable
{
    /// <summary>Human-readable name, for logs and diagnostics.</summary>
    string Name { get; }

    /// <summary>
    /// Writes <paramref name="frame"/> into <paramref name="destination"/> as
    /// BGRA32. Returns false if this converter cannot handle the frame's pixel
    /// format, so the caller can report that rather than present garbage.
    /// </summary>
    bool TryConvert(AVFrame* frame, byte[] destination, int destinationStride);
}
