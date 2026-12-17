using MirrorHub.Streaming.Frames;
using MirrorHub.Streaming.Protocol;

namespace MirrorHub.Streaming.Decoder;

/// <summary>
/// A decoder that decodes nothing. It emits a flat grey frame of the right
/// size and shape for every packet, so the pipeline, the session lifecycle and
/// a renderer can all be exercised without native FFmpeg present.
/// </summary>
/// <remarks>
/// This must never be a default. It produces output that looks like a working
/// session — correctly sized frames arriving at the frame rate — while showing
/// no picture, so a misconfiguration silently degrades into "the mirror is
/// grey" instead of failing. <see cref="Session.ScrcpyStreamSession"/>
/// therefore requires a decoder to be passed explicitly.
/// </remarks>
public sealed class SoftwarePassthroughDecoder : IVideoDecoder
{
    private int _width = 1080;
    private int _height = 1920;
    private bool _initialized;

    public bool Initialize(uint codecId, int initialWidth, int initialHeight)
    {
        _width = Math.Max(1, initialWidth);
        _height = Math.Max(1, initialHeight);
        _initialized = true;
        return true;
    }

    public void DecodePacket(VideoPacket packet, IList<DecodedFrame> output)
    {
        if (!_initialized) return;
        if (packet.IsConfig) return;

        var stride = _width * 4;
        var data = new byte[stride * _height];

        for (var i = 0; i < data.Length; i += 4)
        {
            data[i] = 30;      // B
            data[i + 1] = 30;  // G
            data[i + 2] = 30;  // R
            data[i + 3] = 255; // A
        }

        output.Add(new DecodedFrame(_width, _height, stride, FramePixelFormat.Bgra32, data, packet.Pts));
    }

    public void Flush() { }

    public void Dispose() { }
}
