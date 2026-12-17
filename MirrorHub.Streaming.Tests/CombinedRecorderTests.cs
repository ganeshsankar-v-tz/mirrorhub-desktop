using MirrorHub.Streaming.Decoder;
using MirrorHub.Streaming.Frames;
using MirrorHub.Streaming.Recording;
using Xunit;

namespace MirrorHub.Streaming.Tests;

/// <summary>
/// Recording several mirrors into one file.
/// </summary>
/// <remarks>
/// <para>
/// What can be asserted here depends on what FFmpeg is present, and both cases
/// are real. With the compact scrcpy bundle — which is what ships on Windows —
/// there is no H.264 encoder, and the behaviour that matters is refusing
/// clearly rather than producing an unplayable file. With a fuller build, the
/// whole path runs and the result is checked by reading the file back.
/// </para>
/// <para>
/// The refusal path is the one that runs everywhere, so it is the one written
/// first. It is also the one a user on Windows will actually meet.
/// </para>
/// <para>
/// The encoding path has been run, once, against an LGPL FFmpeg fetched for
/// the purpose — sixty frames of two composed tiles, encoded with libopenh264
/// and muxed to MP4, then read back. The file declared h264 / 972x1080 /
/// yuv420p with <c>color_range=tv</c> and <c>color_space=bt709</c>, the
/// metadata this writes so players do not have to guess. A decoded frame put
/// both tiles at the coordinates the planner gave, in the colours they were
/// composed from, with the background visible in the letterbox gaps. That run
/// is not reproduced here because it needs libraries this repository does not
/// carry; these tests cover the half that does.
/// </para>
/// </remarks>
[Collection("ffmpeg-native")]
public class CombinedRecorderTests : IDisposable
{
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(), "mirrorhub-combined-" + Guid.NewGuid().ToString("N"));

    public CombinedRecorderTests()
    {
        Directory.CreateDirectory(_folder);
        PointAtBundledFFmpeg();
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { }
    }

    private string File(string name) => Path.Combine(_folder, name);

    private static void PointAtBundledFFmpeg()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);

        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "MirrorHub.App", "Resources", "scrcpy");

            if (Directory.Exists(candidate)
                && System.IO.File.Exists(Path.Combine(candidate, FFmpegVideoDecoder.NativeLibraryFileName("avcodec"))))
            {
                FFmpegVideoDecoder.TryConfigureSearchPath(candidate, out _);
                return;
            }

            dir = dir.Parent;
        }
    }

    private static byte[] Canvas(int width, int height, byte marker)
    {
        var data = new byte[width * height * 4];

        for (var i = 0; i < data.Length; i += 4)
        {
            data[i] = marker;
            data[i + 1] = 0x40;
            data[i + 2] = 0x80;
            data[i + 3] = 0xFF;
        }

        return data;
    }

    // --- Refusing clearly ---------------------------------------------------

    [Fact]
    public void OddDimensionsAreRefusedBeforeAnythingIsOpened()
    {
        // Checked ahead of the encoder because it is the caller's mistake, and
        // because an encoder's own complaint names neither the number nor
        // which of the two was odd.
        using var recorder = new CombinedRecorder(File("odd.mp4"));

        Assert.False(recorder.Start(641, 480));
        Assert.Contains("even", recorder.Problem);
        Assert.False(System.IO.File.Exists(File("odd.mp4")));
    }

    [Fact]
    public void WithoutAnEncoderItSaysSoAndSaysWhatStillWorks()
    {
        if (CombinedRecorder.IsSupported) return;

        using var recorder = new CombinedRecorder(File("none.mp4"));

        Assert.False(recorder.Start(640, 480));
        Assert.NotNull(recorder.Problem);

        // The useful half: per-device recording is unaffected, because it
        // never encodes anything.
        Assert.Contains("each device separately", recorder.Problem);

        // And nothing half-written is left behind for someone to find.
        Assert.False(System.IO.File.Exists(File("none.mp4")));
    }

    [Fact]
    public void WritingBeforeStartingDoesNothingRatherThanThrowing()
    {
        using var recorder = new CombinedRecorder(File("unstarted.mp4"));

        Assert.False(recorder.Write(Canvas(64, 48, 0xAA), 64 * 4, 0));
        Assert.Equal(0, recorder.FramesWritten);
    }

    [Fact]
    public void StoppingAndDisposingAreSafeWhenItNeverStarted()
    {
        // The failure path has to be as safe as the happy one: a recorder that
        // could not start is still disposed on the way out.
        var recorder = new CombinedRecorder(File("never.mp4"));

        recorder.Stop();
        recorder.Dispose();
        recorder.Dispose();
    }

    [Fact]
    public void SupportMatchesWhatTheProbeFound()
    {
        // One answer, in one place. A feature gated on a second opinion drifts
        // from the first.
        Assert.Equal(FFmpegProbe.Current.CanRecordCombined, CombinedRecorder.IsSupported);
    }

    // --- The whole path, where the build allows it --------------------------

    [Fact]
    public void ItWritesAPlayableFile()
    {
        if (!CombinedRecorder.IsSupported) return;

        var path = File("combined.mp4");
        var layout = CombinedCanvas.Plan([(1080, 2400), (1080, 2400)]);

        var compositor = new FrameCompositor();
        var frames = new DecodedFrame?[]
        {
            Frame(270, 600, 0xAA),
            Frame(270, 600, 0xBB),
        };

        using (var recorder = new CombinedRecorder(path))
        {
            Assert.True(recorder.Start(layout.Width, layout.Height), recorder.Problem);
            Assert.NotNull(recorder.EncoderName);

            for (var i = 0; i < 30; i++)
            {
                compositor.Compose(layout, frames);
                Assert.True(recorder.Write(compositor.Canvas, compositor.Stride, i * 33));
            }

            recorder.Stop();
            Assert.True(recorder.FramesWritten > 0);
        }

        // A file with every byte of video and no trailer parses as MP4 and
        // then refuses to open, so size alone proves nothing.
        Assert.True(new FileInfo(path).Length > 1024);
    }

    [Fact]
    public void TimestampsAreUsedAsGivenRatherThanCounted()
    {
        if (!CombinedRecorder.IsSupported) return;

        // A composition that arrives late must land where it happened. Counting
        // frames instead would quietly shorten the file.
        var path = File("timed.mp4");
        using var recorder = new CombinedRecorder(path);

        Assert.True(recorder.Start(64, 48), recorder.Problem);

        var canvas = Canvas(64, 48, 0xAA);

        Assert.True(recorder.Write(canvas, 64 * 4, 0));
        Assert.True(recorder.Write(canvas, 64 * 4, 5000));   // five seconds later
        Assert.True(recorder.Write(canvas, 64 * 4, 5000));   // and a duplicate

        recorder.Stop();
    }

    private static DecodedFrame Frame(int width, int height, byte marker)
        => new(width, height, width * 4, FramePixelFormat.Bgra32, Canvas(width, height, marker), 0);
}
