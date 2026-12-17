using MirrorHub.Core.Models;
using MirrorHub.Streaming.Protocol;
using MirrorHub.Streaming.Recording;
using Xunit;

namespace MirrorHub.Streaming.Tests;

/// <summary>
/// A recording across pauses.
/// </summary>
/// <remarks>
/// Uses a fake sink, so the rules are covered on every platform without the
/// native FFmpeg the real recorder needs. What is asserted here is what a user
/// would notice: which files appear, that each one can actually be played from
/// its first frame, and that pausing does not leave empty files behind.
/// </remarks>
public class RecordingSessionTests
{
    private sealed class FakeSink : IPacketSink
    {
        private readonly List<VideoPacket> _written = new();

        public FakeSink(string path) => Path = path;

        public string Path { get; }
        public long PacketsWritten => _written.Count;
        public TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(1);
        public bool Started { get; private set; }
        public bool Stopped { get; private set; }
        public byte[]? Extradata { get; private set; }
        public IReadOnlyList<VideoPacket> Written => _written;

        public bool StartResult { get; set; } = true;

        public bool Start(uint codecId, int width, int height, ReadOnlySpan<byte> extradata)
        {
            Started = StartResult;
            Extradata = extradata.ToArray();
            return StartResult;
        }

        public void Write(VideoPacket packet) => _written.Add(packet);
        public void Stop() => Stopped = true;
        public void Dispose() { }
    }

    private static VideoPacket Config(params byte[] data) => new(0, true, false, data);
    private static VideoPacket Key(long pts = 0) => new(pts, false, true, new byte[] { 1, 2, 3 });
    private static VideoPacket Delta(long pts = 0) => new(pts, false, false, new byte[] { 4, 5 });

    private static (RecordingSession Session, List<FakeSink> Sinks) New(string first = "/tmp/Pixel.mp4")
    {
        var sinks = new List<FakeSink>();

        var session = new RecordingSession(first, path =>
        {
            var sink = new FakeSink(path);
            sinks.Add(sink);
            return sink;
        });

        session.Configure(ScrcpyProtocol.CodecH264, 1080, 2400);
        return (session, sinks);
    }

    [Fact]
    public void RecordingWaitsForAKeyFrame()
    {
        var (session, sinks) = New();
        session.Start();

        session.Offer(Config(9, 9));
        session.Offer(Delta());   // mid-GOP: nothing decodable starts here

        Assert.Empty(sinks);

        session.Offer(Key());

        var sink = Assert.Single(sinks);
        Assert.True(sink.Started);
    }

    [Fact]
    public void RecordingWaitsForTheParameterSetsToo()
    {
        // A key frame without SPS/PPS produces a file no player can open.
        var (session, sinks) = New();
        session.Start();

        session.Offer(Key());

        Assert.Empty(sinks);
    }

    [Fact]
    public void TheConfigPacketBecomesTheStreamExtradata()
    {
        var (session, sinks) = New();
        session.Start();
        session.Offer(Config(0x67, 0x42));
        session.Offer(Key());

        Assert.Equal(new byte[] { 0x67, 0x42 }, sinks[0].Extradata);

        // And is not also written as a frame, which confuses players that take
        // the parameter sets from the container.
        Assert.All(sinks[0].Written, p => Assert.False(p.IsConfig));
    }

    [Fact]
    public void PausingAndResumingWritesNumberedParts()
    {
        var (session, sinks) = New("/tmp/Pixel.mp4");
        session.Start();
        session.Offer(Config(1));
        session.Offer(Key(0));
        session.Offer(Delta(100));

        session.Pause();
        session.Resume();
        session.Offer(Key(200));

        Assert.Equal(2, sinks.Count);
        Assert.Equal("/tmp/Pixel.mp4", session.Segments[0]);
        Assert.EndsWith("Pixel_part2.mp4", session.Segments[1]);
    }

    [Fact]
    public void ThePartNamesMatchWhatTheGalleryParses()
    {
        // The recorder and the gallery must agree, or every pause shows up as
        // an unrelated recording.
        var (session, _) = New("/tmp/Pixel.mp4");
        session.Start();
        session.Offer(Config(1));
        session.Offer(Key(0));
        session.Pause();
        session.Resume();
        session.Offer(Key(1));
        session.Pause();
        session.Resume();
        session.Offer(Key(2));

        Assert.Equal(3, session.Segments.Count);

        for (var i = 0; i < session.Segments.Count; i++)
        {
            var (name, part) = RecordingSegments.Identify(session.Segments[i]);
            Assert.Equal("Pixel", name);
            Assert.Equal(i + 1, part);
        }
    }

    [Fact]
    public void EverySegmentStartsOnItsOwnKeyFrame()
    {
        var (session, sinks) = New();
        session.Start();
        session.Offer(Config(1));
        session.Offer(Key(0));

        session.Pause();
        session.Resume();

        // Deltas after a resume are discarded until the next key frame, or the
        // new file opens with grey blocks.
        session.Offer(Delta(10));
        session.Offer(Delta(20));
        Assert.Single(sinks);

        session.Offer(Key(30));
        Assert.Equal(2, sinks.Count);
        Assert.True(sinks[1].Written[0].IsKeyFrame);
    }

    [Fact]
    public void ASegmentThatNeverReceivedAPacketIsNotLeftBehind()
    {
        // Pausing immediately after resuming would otherwise leave a zero-byte
        // file in the user's recordings folder.
        var (session, sinks) = New();
        session.Start();
        session.Offer(Config(1));
        session.Offer(Key(0));

        session.Pause();
        session.Resume();
        session.Pause();   // no key frame arrived, so no second file was opened

        Assert.Single(session.Segments);
        Assert.Single(sinks);
    }

    [Fact]
    public void StoppingClosesTheFile()
    {
        // The trailer is what makes an MP4 playable; a file left unclosed has
        // every byte of video in it and opens in nothing.
        var (session, sinks) = New();
        session.Start();
        session.Offer(Config(1));
        session.Offer(Key(0));

        session.Stop();

        Assert.True(sinks[0].Stopped);
        Assert.False(session.IsRecording);
    }

    [Fact]
    public void DisposingClosesAnUnstoppedRecording()
    {
        var (session, sinks) = New();
        session.Start();
        session.Offer(Config(1));
        session.Offer(Key(0));

        session.Dispose();

        Assert.True(sinks[0].Stopped);
    }

    [Fact]
    public void DurationIsTheTotalAcrossSegments()
    {
        // "How long was that recording" should not require adding the parts up
        // by hand.
        var (session, sinks) = New();
        session.Start();
        session.Offer(Config(1));
        session.Offer(Key(0));
        session.Pause();
        session.Resume();
        session.Offer(Key(1));
        session.Stop();

        Assert.Equal(2, sinks.Count);
        Assert.Equal(TimeSpan.FromSeconds(2), session.TotalDuration);
    }

    [Fact]
    public void AFailedSinkDoesNotCountAsASegment()
    {
        var sinks = new List<FakeSink>();
        var session = new RecordingSession("/tmp/Pixel.mp4", path =>
        {
            var sink = new FakeSink(path) { StartResult = false };
            sinks.Add(sink);
            return sink;
        });

        session.Configure(ScrcpyProtocol.CodecH264, 1080, 2400);
        session.Start();
        session.Offer(Config(1));
        session.Offer(Key(0));

        Assert.Empty(session.Segments);
        Assert.False(session.IsRecording);
    }

    [Fact]
    public void PacketsAreIgnoredUntilRecordingStarts()
    {
        var (session, sinks) = New();

        session.Offer(Config(1));
        session.Offer(Key(0));

        Assert.Empty(sinks);
        Assert.False(session.IsRecording);
    }
}
