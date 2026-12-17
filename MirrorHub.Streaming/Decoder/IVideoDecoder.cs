using MirrorHub.Streaming.Frames;
using MirrorHub.Streaming.Protocol;

namespace MirrorHub.Streaming.Decoder;

public interface IVideoDecoder : IDisposable
{
    /// <summary>
    /// Prepares the decoder for a codec and video size. Called again when the
    /// device rotates, so implementations must tolerate re-initialisation.
    /// Returns false if the codec is unavailable — callers must check, because
    /// a failed decoder is otherwise indistinguishable from a device that has
    /// simply not sent a frame yet.
    /// </summary>
    bool Initialize(uint codecId, int initialWidth, int initialHeight);

    /// <summary>
    /// Decodes one packet, appending any frames it completes to
    /// <paramref name="output"/>.
    /// </summary>
    /// <remarks>
    /// Zero-or-more, not exactly-one. A config packet produces no frame; a
    /// B-frame stream or a frame-threaded decoder can produce several at once
    /// after producing none for a while. An API that returns a single frame
    /// silently discards the surplus, which looks like a stutter under load
    /// and nothing at all in a test.
    /// </remarks>
    void DecodePacket(VideoPacket packet, IList<DecodedFrame> output);

    /// <summary>Drops buffered state, e.g. after a seek or an encoder restart.</summary>
    void Flush();
}
