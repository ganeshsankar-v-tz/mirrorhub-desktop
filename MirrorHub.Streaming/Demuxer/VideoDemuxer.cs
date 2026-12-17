using System.Buffers.Binary;
using System.Text;
using MirrorHub.Streaming.Protocol;

namespace MirrorHub.Streaming.Demuxer;

/// <summary>
/// Turns the raw scrcpy 4.1 video socket into typed packets.
///
/// The stream is:
///
/// <code>
///   [1]   dummy byte          (send_dummy_byte)
///   [64]  device name, NUL-padded   (send_device_meta)
///   [4]   codec FourCC, big-endian  (send_stream_meta)
///   then, repeatedly:
///   [12]  header: u64 pts-and-flags + i32 length, then `length` payload bytes
/// </code>
///
/// The subtlety is that one header shape carries two different things. A
/// header whose top bit (<see cref="ScrcpyProtocol.PacketFlagSession"/>) is set
/// is not a frame at all — it is a session-meta announcement, and its "pts" low
/// word is the width while its "length" field is the height, with no payload
/// following. That is how the server reports the video size at connect and
/// again on every rotation. Treating it as a frame header (as a 2.x/3.x-era
/// reader would) desynchronises the stream immediately: the reader would go on
/// to consume `height` bytes of H.264 as if they were a packet body.
/// </summary>
public sealed class VideoDemuxer : IDisposable
{
    private const int MaxPacketSize = 100 * 1024 * 1024;

    private readonly Stream _stream;
    private bool _disposed;

    /// <summary>Fires for each encoded video packet, in stream order.</summary>
    public event Action<VideoPacket>? PacketReceived;

    /// <summary>Fires once, when the device name and codec have been read.</summary>
    public event Action<DeviceMetadata>? MetadataParsed;

    /// <summary>
    /// Fires at connect and on every subsequent encoder restart — i.e. this is
    /// the rotation signal. Consumers must re-size their surface and, because
    /// a new config packet follows, may need to re-initialise their decoder.
    /// </summary>
    public event Action<SessionMetadata>? SessionMetadataChanged;

    public DeviceMetadata? Metadata { get; private set; }

    /// <summary>Most recent announced video size, or null before the first one.</summary>
    public SessionMetadata? VideoSize { get; private set; }

    public VideoDemuxer(Stream stream)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
    }

    /// <summary>
    /// Reads the fixed part of the header: optional dummy byte, device name and
    /// codec id. Returns before any size is known — the size arrives in-band,
    /// so callers wanting it must handle <see cref="SessionMetadataChanged"/>
    /// or await <see cref="ReadFirstSessionMetadataAsync"/>.
    /// </summary>
    public async Task<DeviceMetadata> ReadMetadataHeaderAsync(bool hasDummyByte = true, CancellationToken ct = default)
    {
        if (hasDummyByte)
        {
            var dummy = new byte[1];
            await ReadExactAsync(_stream, dummy, ct);
        }

        var nameBuffer = new byte[64];
        await ReadExactAsync(_stream, nameBuffer, ct);
        var nullIndex = Array.IndexOf(nameBuffer, (byte)0);
        var nameLen = nullIndex >= 0 ? nullIndex : nameBuffer.Length;
        var deviceName = Encoding.UTF8.GetString(nameBuffer, 0, nameLen);

        var codecBuffer = new byte[4];
        await ReadExactAsync(_stream, codecBuffer, ct);
        var codecId = BinaryPrimitives.ReadUInt32BigEndian(codecBuffer);

        var meta = new DeviceMetadata(deviceName, codecId, ScrcpyProtocol.GetCodecName(codecId));
        Metadata = meta;
        MetadataParsed?.Invoke(meta);
        return meta;
    }

    /// <summary>
    /// Consumes headers until the first session-meta packet, which is what
    /// carries the initial video size. The server writes it before the first
    /// frame, so in practice this reads exactly one header — but any frames
    /// that did arrive first are dispatched rather than dropped.
    /// </summary>
    public async Task<SessionMetadata> ReadFirstSessionMetadataAsync(CancellationToken ct = default)
    {
        while (true)
        {
            var item = await ReadNextAsync(ct);
            if (item is null)
                throw new EndOfStreamException("Video stream ended before the session metadata arrived");

            if (item.Value.Session is { } session)
                return session;

            if (item.Value.Packet is { } packet)
                PacketReceived?.Invoke(packet);
        }
    }

    /// <summary>
    /// Reads packets until the stream ends or <paramref name="ct"/> fires.
    /// </summary>
    public async Task RunAsync(CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested && !_disposed)
        {
            StreamItem? item;
            try
            {
                item = await ReadNextAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                // The socket was closed under us by StopAsync. Ordinary shutdown.
                break;
            }
            catch (EndOfStreamException)
            {
                // Must precede IOException — it derives from it.
                break;
            }
            catch (IOException)
            {
                // Device unplugged, adb tunnel torn down, server killed.
                break;
            }

            if (item is null) break;

            // Dispatched outside the try so a handler throwing is not mistaken
            // for a stream fault and silently swallowed as a clean EOF.
            if (item.Value.Session is { } session)
                SessionMetadataChanged?.Invoke(session);
            else if (item.Value.Packet is { } packet)
                PacketReceived?.Invoke(packet);
        }
    }

    private readonly struct StreamItem
    {
        public VideoPacket? Packet { get; init; }
        public SessionMetadata? Session { get; init; }
    }

    /// <summary>
    /// Reads one header and, for frames, its payload. Returns null at a clean
    /// end of stream. Also updates <see cref="VideoSize"/> for session items so
    /// the property is current before any event handler runs.
    /// </summary>
    private async Task<StreamItem?> ReadNextAsync(CancellationToken ct)
    {
        var headerBuffer = new byte[12];
        if (!await TryReadExactAsync(_stream, headerBuffer, ct))
            return null;

        var rawPts = BinaryPrimitives.ReadUInt64BigEndian(headerBuffer.AsSpan(0, 8));
        var lengthField = BinaryPrimitives.ReadInt32BigEndian(headerBuffer.AsSpan(8, 4));

        if ((rawPts & ScrcpyProtocol.PacketFlagSession) != 0)
        {
            // Layout is putInt(flags) putInt(width) putInt(height): the first
            // two ints land in the u64 we just read, the third in the length
            // field. No payload follows.
            var flags = (uint)(rawPts >> 32);
            var width = (int)(uint)rawPts;
            var height = lengthField;

            if (width <= 0 || height <= 0)
                throw new InvalidDataException($"Implausible video size in session metadata: {width}x{height}");

            var session = new SessionMetadata(
                width,
                height,
                (flags & ScrcpyProtocol.SessionFlagClientResize) != 0);

            VideoSize = session;
            return new StreamItem { Session = session };
        }

        if (lengthField < 0 || lengthField > MaxPacketSize)
            throw new InvalidDataException($"Abnormal packet size: {lengthField}");

        var isConfig = (rawPts & ScrcpyProtocol.PacketFlagConfig) != 0;
        var isKeyFrame = (rawPts & ScrcpyProtocol.PacketFlagKeyFrame) != 0;
        var pts = (long)(rawPts & ScrcpyProtocol.PtsMaskValue);

        var payload = new byte[lengthField];
        if (lengthField > 0)
            await ReadExactAsync(_stream, payload, ct);

        return new StreamItem { Packet = new VideoPacket(pts, isConfig, isKeyFrame, payload) };
    }

    public static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (read == 0) throw new EndOfStreamException("Unexpected end of video stream");
            offset += read;
        }
    }

    public static async Task<bool> TryReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (read == 0)
            {
                if (offset == 0) return false;
                throw new EndOfStreamException("Truncated packet header in video stream");
            }
            offset += read;
        }
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stream.Dispose();
    }
}
