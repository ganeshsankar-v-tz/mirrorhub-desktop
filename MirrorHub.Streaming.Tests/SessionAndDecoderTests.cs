using MirrorHub.Streaming.Decoder;
using MirrorHub.Streaming.Frames;
using MirrorHub.Streaming.Protocol;
using MirrorHub.Streaming.Session;
using Xunit;

namespace MirrorHub.Streaming.Tests;

public class ReconnectPolicyTests
{
    [Fact]
    public void DelayGrowsGeometricallyFromTheFirstAttempt()
    {
        var policy = new ReconnectPolicy
        {
            InitialDelay = TimeSpan.FromSeconds(1),
            BackoffFactor = 2.0,
            MaxDelay = TimeSpan.FromSeconds(30),
        };

        Assert.Equal(TimeSpan.FromSeconds(1), policy.DelayFor(1));
        Assert.Equal(TimeSpan.FromSeconds(2), policy.DelayFor(2));
        Assert.Equal(TimeSpan.FromSeconds(4), policy.DelayFor(3));
        Assert.Equal(TimeSpan.FromSeconds(8), policy.DelayFor(4));
    }

    [Fact]
    public void DelayIsClampedRatherThanOverflowing()
    {
        var policy = new ReconnectPolicy
        {
            InitialDelay = TimeSpan.FromSeconds(1),
            BackoffFactor = 2.0,
            MaxDelay = TimeSpan.FromSeconds(30),
        };

        Assert.Equal(TimeSpan.FromSeconds(30), policy.DelayFor(10));

        // A phone left unplugged over a weekend reaches attempt numbers where
        // repeated TimeSpan multiplication overflows into a negative delay,
        // which Task.Delay rejects with an ArgumentOutOfRangeException.
        Assert.Equal(TimeSpan.FromSeconds(30), policy.DelayFor(5000));
        Assert.True(policy.DelayFor(5000) > TimeSpan.Zero);
    }

    [Fact]
    public void NoneDisablesReconnectEntirely()
    {
        Assert.Equal(0, ReconnectPolicy.None.MaxAttempts);
        Assert.True(ReconnectPolicy.Default.MaxAttempts > 0);
    }
}

public class DecoderContractTests
{
    private static VideoPacket Packet(bool isConfig = false, long pts = 0)
        => new(pts, isConfig, !isConfig, new byte[] { 1, 2, 3, 4 });

    [Fact]
    public void ConfigPacketsProduceNoFrame()
    {
        var decoder = new SoftwarePassthroughDecoder();
        decoder.Initialize(ScrcpyProtocol.CodecH264, 8, 8);

        var output = new List<DecodedFrame>();
        decoder.DecodePacket(Packet(isConfig: true), output);

        Assert.Empty(output);
    }

    [Fact]
    public void DecodeAppendsRatherThanReplacing()
    {
        // The interface hands the decoder a list to append to, so a packet that
        // completes two frames delivers both. The previous single-out-parameter
        // shape could only return the last one, and dropped the rest silently.
        var decoder = new SoftwarePassthroughDecoder();
        decoder.Initialize(ScrcpyProtocol.CodecH264, 4, 4);

        var output = new List<DecodedFrame>();
        decoder.DecodePacket(Packet(pts: 1), output);
        decoder.DecodePacket(Packet(pts: 2), output);

        Assert.Equal(2, output.Count);
        Assert.Equal(1, output[0].Pts);
        Assert.Equal(2, output[1].Pts);
    }

    [Fact]
    public void ReinitializeAtANewSizeChangesFrameDimensions()
    {
        // What a rotation does: the session re-initialises the decoder at the
        // transposed size and expects subsequent frames to follow.
        var decoder = new SoftwarePassthroughDecoder();
        decoder.Initialize(ScrcpyProtocol.CodecH264, 1080, 2400);

        var portrait = new List<DecodedFrame>();
        decoder.DecodePacket(Packet(), portrait);
        Assert.Equal(1080, portrait[0].Width);
        Assert.Equal(2400, portrait[0].Height);

        decoder.Initialize(ScrcpyProtocol.CodecH264, 2400, 1080);

        var landscape = new List<DecodedFrame>();
        decoder.DecodePacket(Packet(), landscape);
        Assert.Equal(2400, landscape[0].Width);
        Assert.Equal(1080, landscape[0].Height);
    }

    [Fact]
    public void StrideMatchesTheDeclaredPixelFormat()
    {
        var decoder = new SoftwarePassthroughDecoder();
        decoder.Initialize(ScrcpyProtocol.CodecH264, 16, 9);

        var output = new List<DecodedFrame>();
        decoder.DecodePacket(Packet(), output);

        var frame = output[0];
        Assert.Equal(FramePixelFormat.Bgra32, frame.Format);
        Assert.Equal(16 * 4, frame.Stride);
        Assert.Equal(frame.Stride * frame.Height, frame.Data.Length);
    }
}

public class FFmpegNativeLibraryTests
{
    [Fact]
    public void MissingLibrariesAreReportedByNameRatherThanThrownLater()
    {
        var empty = Path.Combine(Path.GetTempPath(), "mirrorhub-ffmpeg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(empty);

        try
        {
            var ok = FFmpegVideoDecoder.TryConfigureSearchPath(empty, out var problem);

            Assert.False(ok);
            Assert.NotNull(problem);
            // The bindings look for a specific major version, so the message has
            // to name the versioned filename — "install FFmpeg" is not
            // actionable when a different FFmpeg is already sitting there.
            Assert.Contains(FFmpegVideoDecoder.NativeLibraryFileName("avcodec"), problem);
            Assert.Contains(FFmpegVideoDecoder.NativeLibraryFileName("avutil"), problem);

            // swscale is not required. Colour conversion falls back to
            // ManagedPixelConverter, so demanding it here would block mirroring
            // on a library we deliberately made optional.
            Assert.DoesNotContain("swscale", problem);
        }
        finally
        {
            Directory.Delete(empty, recursive: true);
        }
    }

    [Fact]
    public void ANonExistentFolderIsReportedAsSuch()
    {
        var missing = Path.Combine(Path.GetTempPath(), "mirrorhub-absent-" + Guid.NewGuid().ToString("N"));

        Assert.False(FFmpegVideoDecoder.TryConfigureSearchPath(missing, out var problem));
        Assert.Contains(missing, problem);
    }

    [Fact]
    public void LibraryFileNamesFollowThePlatformConvention()
    {
        var name = FFmpegVideoDecoder.NativeLibraryFileName("avcodec");

        if (OperatingSystem.IsWindows())   Assert.Matches(@"^avcodec-\d+\.dll$", name);
        else if (OperatingSystem.IsMacOS()) Assert.Matches(@"^libavcodec\.\d+\.dylib$", name);
        else                                Assert.Matches(@"^libavcodec\.so\.\d+$", name);
    }
}
