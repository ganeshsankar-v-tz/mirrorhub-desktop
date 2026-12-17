using System.Buffers.Binary;
using System.Text;
using MirrorHub.Streaming.Demuxer;
using MirrorHub.Streaming.Protocol;
using Xunit;

namespace MirrorHub.Streaming.Tests;

/// <summary>
/// The scrcpy 4.1 video stream, asserted against synthetic sockets.
/// </summary>
public class ProtocolAndDemuxerTests
{
    // --- Stream builder -----------------------------------------------------

    private static void WriteHeader(MemoryStream stream, ulong ptsAndFlags, int length)
    {
        var header = new byte[12];
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(0, 8), ptsAndFlags);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(8, 4), length);
        stream.Write(header);
    }

    private static void WriteSessionMeta(MemoryStream stream, int width, int height, bool clientResize = false)
    {
        // putInt(flags) putInt(width) putInt(height) — the first two ints land
        // in the 8-byte pts field, the third in the length field.
        var flags = (uint)(ScrcpyProtocol.PacketFlagSession >> 32);
        if (clientResize) flags |= ScrcpyProtocol.SessionFlagClientResize;

        WriteHeader(stream, ((ulong)flags << 32) | (uint)width, height);
    }

    private static void WriteFixedHeader(MemoryStream stream, string deviceName, uint codecId)
    {
        stream.WriteByte(0); // dummy byte

        var nameBuffer = new byte[64];
        Encoding.UTF8.GetBytes(deviceName).CopyTo(nameBuffer, 0);
        stream.Write(nameBuffer);

        var codecBuffer = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(codecBuffer, codecId);
        stream.Write(codecBuffer);
    }

    // --- Constants ----------------------------------------------------------

    [Fact]
    public void CodecIdsAreTheFourCcsTheServerSends()
    {
        Assert.Equal("H.264", ScrcpyProtocol.GetCodecName(ScrcpyProtocol.CodecH264));
        Assert.Equal("H.265 / HEVC", ScrcpyProtocol.GetCodecName(ScrcpyProtocol.CodecH265));
        Assert.Equal("AV1", ScrcpyProtocol.GetCodecName(ScrcpyProtocol.CodecAv1));

        // Transcribed from VideoCodec.java rather than derived, so spell them out.
        Assert.Equal(0x68323634u, ScrcpyProtocol.CodecH264);
        Assert.Equal(0x68323635u, ScrcpyProtocol.CodecH265);
        Assert.Equal(0x00617631u, ScrcpyProtocol.CodecAv1);
    }

    [Fact]
    public void PacketFlagsSitWhereScrcpyFourPutsThem()
    {
        // These moved down a bit in scrcpy 4.0 to make room for the session
        // flag. Reading a 4.x stream with the 3.x positions labels every config
        // packet as a session packet, so pin all three.
        Assert.Equal(1UL << 63, ScrcpyProtocol.PacketFlagSession);
        Assert.Equal(1UL << 62, ScrcpyProtocol.PacketFlagConfig);
        Assert.Equal(1UL << 61, ScrcpyProtocol.PacketFlagKeyFrame);

        const ulong pts = 1_234_567UL;
        var config = pts | ScrcpyProtocol.PacketFlagConfig;
        var key = pts | ScrcpyProtocol.PacketFlagKeyFrame;

        Assert.NotEqual(0UL, config & ScrcpyProtocol.PacketFlagConfig);
        Assert.Equal(0UL, config & ScrcpyProtocol.PacketFlagKeyFrame);
        Assert.Equal(pts, key & ScrcpyProtocol.PtsMaskValue);
    }

    [Fact]
    public void TheServerPathNamesAJarFile()
    {
        // The bundled asset has no extension, but CLASSPATH points here.
        Assert.EndsWith("scrcpy-server.jar", ScrcpyProtocol.RemoteServerPath);
    }

    // --- Demuxer ------------------------------------------------------------

    [Fact]
    public async Task FixedHeaderYieldsDeviceNameAndCodecOnly()
    {
        var stream = new MemoryStream();
        WriteFixedHeader(stream, "Pixel 7", ScrcpyProtocol.CodecH264);
        stream.Position = 0;

        using var demuxer = new VideoDemuxer(stream);
        var meta = await demuxer.ReadMetadataHeaderAsync();

        Assert.Equal("Pixel 7", meta.DeviceName);
        Assert.Equal(ScrcpyProtocol.CodecH264, meta.CodecId);
        Assert.Equal("H.264", meta.CodecName);

        // The size is deliberately absent: in 4.x it arrives in-band, and
        // reading 12 bytes of it as part of this header is exactly the bug that
        // desynchronises the stream.
        Assert.Null(demuxer.VideoSize);
    }

    [Fact]
    public async Task TheDummyByteCanBeConsumedBeforeTheDemuxerSeesTheStream()
    {
        // The session reads the greeting byte while establishing the socket —
        // it is the only way to tell a real connection from adb's optimistic
        // accept, which succeeds even when the server is not listening yet. The
        // demuxer must therefore be able to start from just after it, or the
        // 64-byte device name is read one byte out and every field after it is
        // shifted.
        var stream = new MemoryStream();

        var nameBuffer = new byte[64];
        Encoding.UTF8.GetBytes("Pixel 7").CopyTo(nameBuffer, 0);
        stream.Write(nameBuffer);

        var codecBuffer = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(codecBuffer, ScrcpyProtocol.CodecH264);
        stream.Write(codecBuffer);

        WriteSessionMeta(stream, 1080, 2400);
        stream.Position = 0;

        using var demuxer = new VideoDemuxer(stream);
        var meta = await demuxer.ReadMetadataHeaderAsync(hasDummyByte: false);
        var size = await demuxer.ReadFirstSessionMetadataAsync();

        Assert.Equal("Pixel 7", meta.DeviceName);
        Assert.Equal(ScrcpyProtocol.CodecH264, meta.CodecId);
        Assert.Equal(1080, size.Width);
        Assert.Equal(2400, size.Height);
    }

    [Fact]
    public async Task InitialVideoSizeComesFromTheSessionMetaPacket()
    {
        var stream = new MemoryStream();
        WriteFixedHeader(stream, "Pixel 7", ScrcpyProtocol.CodecH264);
        WriteSessionMeta(stream, 1080, 2400);
        stream.Position = 0;

        using var demuxer = new VideoDemuxer(stream);
        await demuxer.ReadMetadataHeaderAsync();
        var size = await demuxer.ReadFirstSessionMetadataAsync();

        Assert.Equal(1080, size.Width);
        Assert.Equal(2400, size.Height);
        Assert.False(size.IsClientResize);
    }

    [Fact]
    public async Task ConfigAndKeyFramePacketsRoundTrip()
    {
        var config = new byte[] { 0x00, 0x00, 0x00, 0x01, 0x67, 0x42 }; // SPS-ish
        var frame = new byte[] { 0x00, 0x00, 0x00, 0x01, 0x65, 0xAA, 0xBB };

        var stream = new MemoryStream();
        WriteFixedHeader(stream, "Test", ScrcpyProtocol.CodecH264);
        WriteSessionMeta(stream, 720, 1280);
        WriteHeader(stream, ScrcpyProtocol.PacketFlagConfig, config.Length);
        stream.Write(config);
        WriteHeader(stream, 5000UL | ScrcpyProtocol.PacketFlagKeyFrame, frame.Length);
        stream.Write(frame);
        stream.Position = 0;

        using var demuxer = new VideoDemuxer(stream);
        var packets = new List<VideoPacket>();
        demuxer.PacketReceived += packets.Add;

        await demuxer.ReadMetadataHeaderAsync();
        await demuxer.ReadFirstSessionMetadataAsync();
        await demuxer.RunAsync();

        Assert.Equal(2, packets.Count);

        Assert.True(packets[0].IsConfig);
        Assert.False(packets[0].IsKeyFrame);
        Assert.Equal(config, packets[0].Data);

        Assert.False(packets[1].IsConfig);
        Assert.True(packets[1].IsKeyFrame);
        Assert.Equal(5000, packets[1].Pts);
        Assert.Equal(frame, packets[1].Data);
    }

    [Fact]
    public async Task RotationArrivesAsAMidStreamSessionPacket()
    {
        var frame = new byte[] { 0x01, 0x02, 0x03 };

        var stream = new MemoryStream();
        WriteFixedHeader(stream, "Test", ScrcpyProtocol.CodecH264);
        WriteSessionMeta(stream, 1080, 2400);          // portrait
        WriteHeader(stream, 1000UL, frame.Length);
        stream.Write(frame);
        WriteSessionMeta(stream, 2400, 1080);          // device rotated
        WriteHeader(stream, 2000UL, frame.Length);
        stream.Write(frame);
        stream.Position = 0;

        using var demuxer = new VideoDemuxer(stream);
        var sizes = new List<SessionMetadata>();
        var packets = new List<VideoPacket>();
        demuxer.SessionMetadataChanged += sizes.Add;
        demuxer.PacketReceived += packets.Add;

        await demuxer.ReadMetadataHeaderAsync();
        var initial = await demuxer.ReadFirstSessionMetadataAsync();
        await demuxer.RunAsync();

        Assert.Equal(1080, initial.Width);

        // A session packet carries no payload. A reader that mistook it for a
        // frame header would try to consume 1080 bytes of video here and lose
        // framing for the rest of the session.
        Assert.Single(sizes);
        Assert.Equal(2400, sizes[0].Width);
        Assert.Equal(1080, sizes[0].Height);

        Assert.Equal(2, packets.Count);
        Assert.Equal(frame, packets[1].Data);
    }

    [Fact]
    public async Task ClientRequestedResizeIsDistinguishableFromRotation()
    {
        var stream = new MemoryStream();
        WriteFixedHeader(stream, "Test", ScrcpyProtocol.CodecH264);
        WriteSessionMeta(stream, 800, 600, clientResize: true);
        stream.Position = 0;

        using var demuxer = new VideoDemuxer(stream);
        await demuxer.ReadMetadataHeaderAsync();
        var size = await demuxer.ReadFirstSessionMetadataAsync();

        Assert.True(size.IsClientResize);
    }

    [Fact]
    public async Task ATruncatedStreamEndsTheLoopRatherThanThrowing()
    {
        var stream = new MemoryStream();
        WriteFixedHeader(stream, "Test", ScrcpyProtocol.CodecH264);
        WriteSessionMeta(stream, 720, 1280);
        WriteHeader(stream, 1000UL, 64); // claims 64 bytes...
        stream.Write(new byte[10]);      // ...and the device is unplugged
        stream.Position = 0;

        using var demuxer = new VideoDemuxer(stream);
        await demuxer.ReadMetadataHeaderAsync();
        await demuxer.ReadFirstSessionMetadataAsync();

        // A mid-packet disconnect is ordinary, not exceptional.
        await demuxer.RunAsync();
    }
}
