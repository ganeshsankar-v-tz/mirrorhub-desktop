namespace MirrorHub.Streaming.Protocol;

/// <summary>
/// What the video socket tells us before any frame arrives: the device name
/// (64-byte field, sent once) and the codec the encoder settled on.
///
/// Note what is <em>not</em> here — the video size. In scrcpy 4.x dimensions
/// are no longer part of the fixed header; they arrive in-band as a
/// <see cref="SessionMetadata"/> packet and arrive again every time the
/// encoder restarts. See <see cref="Demuxer.VideoDemuxer"/>.
/// </summary>
public sealed record DeviceMetadata(
    string DeviceName,
    uint CodecId,
    string CodecName);

/// <summary>
/// An in-band announcement of the encoded video size, emitted by the server
/// whenever the capture session (re)starts — at connect, on device rotation,
/// and after a client-requested resize.
/// </summary>
/// <param name="IsClientResize">
/// True when the new size is the result of a resize we asked for, false when
/// the device changed underneath us (rotation, display reconfiguration). The
/// distinction is what lets a caller suppress its own echo.
/// </param>
public sealed record SessionMetadata(int Width, int Height, bool IsClientResize);

public sealed class VideoPacket
{
    public long Pts { get; }
    public bool IsConfig { get; }
    public bool IsKeyFrame { get; }
    public byte[] Data { get; }
    public int Length => Data.Length;

    public VideoPacket(long pts, bool isConfig, bool isKeyFrame, byte[] data)
    {
        Pts = pts;
        IsConfig = isConfig;
        IsKeyFrame = isKeyFrame;
        Data = data;
    }
}
