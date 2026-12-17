using MirrorHub.Streaming.Decoder;
using MirrorHub.Streaming.Recording;
using Xunit;

namespace MirrorHub.Streaming.Tests;

/// <summary>
/// Reading a finished recording back.
/// </summary>
/// <remarks>
/// Needs a demuxer, which the compact FFmpeg bundled with scrcpy does not
/// have — it is built <c>--enable-demuxer=image2</c> and nothing else, because
/// scrcpy only ever writes files. So what runs everywhere is the refusal, and
/// that is what these cover.
/// </remarks>
[Collection("ffmpeg-native")]
public class RecordingProbeTests : IDisposable
{
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(), "mirrorhub-probe-" + Guid.NewGuid().ToString("N"));

    public RecordingProbeTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { }
    }

    private string Write(string name, int bytes = 4096)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    [Fact]
    public void AMissingFileIsReportedAsSuchRatherThanAsACorruptOne()
    {
        var details = RecordingProbe.Read(Path.Combine(_folder, "gone.mp4"));

        Assert.True(details.IsUnavailable);

        // Only distinguishable where reading is possible at all; on other
        // builds the unsupported message is the honest answer.
        if (RecordingProbe.IsSupported) Assert.Contains("no longer there", details.Problem);
    }

    [Fact]
    public void AFileThatIsNotAVideoIsRefusedWithoutThrowing()
    {
        // Four kilobytes of zeroes. The gallery probes whatever is in the
        // folder, and something that is not a recording must not take the
        // window down.
        var details = RecordingProbe.Read(Write("junk.mp4"));

        Assert.True(details.IsUnavailable);
        Assert.NotNull(details.Problem);
        Assert.Null(details.Duration);
    }

    [Fact]
    public void AThumbnailOfSomethingUnreadableIsNullRatherThanAnException()
    {
        // A thumbnail is decoration. Nothing about it is worth interrupting
        // someone looking through their recordings.
        Assert.Null(RecordingProbe.ReadThumbnail(Write("junk.mp4")));
        Assert.Null(RecordingProbe.ReadThumbnail(Path.Combine(_folder, "gone.mp4")));
    }

    [Fact]
    public void SupportMatchesWhatTheProbeFound()
    {
        // One answer, in one place.
        Assert.Equal(FFmpegProbe.Current.CanInspectRecordings, RecordingProbe.IsSupported);
    }

    [Fact]
    public void WithoutADemuxerItSaysSoRatherThanBlamingTheFile()
    {
        // The user's file is fine; this build cannot read it. Telling them the
        // recording is corrupt would send them looking for a problem that is
        // not there.
        if (RecordingProbe.IsSupported) return;

        var details = RecordingProbe.Read(Write("real.mp4"));

        Assert.Contains("this build", details.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnavailableDetailsCarryNoMisleadingNumbers()
    {
        var details = RecordingDetails.Unavailable("nope");

        Assert.Null(details.Duration);
        Assert.Equal(0, details.Width);
        Assert.Equal(0, details.Height);
        Assert.Null(details.Codec);
    }
}
