using MirrorHub.Streaming.Decoder;
using Xunit;

namespace MirrorHub.Streaming.Tests;

/// <summary>
/// What the bundled FFmpeg can do, asked rather than assumed.
/// </summary>
public class FFmpegCapabilityRulesTests
{
    private static FFmpegCapabilities Caps(
        string? encoder = "libopenh264",
        bool read = true,
        bool write = true,
        string? problem = null)
        => new(encoder, read, write, problem);

    [Fact]
    public void CombinedRecordingNeedsAnEncoderAndAMuxer()
    {
        Assert.True(Caps().CanRecordCombined);

        // Composing several mirrors into one picture means encoding the
        // result. There is nothing to remux.
        Assert.False(Caps(encoder: null).CanRecordCombined);
        Assert.False(Caps(write: false).CanRecordCombined);
    }

    [Fact]
    public void InspectingARecordingNeedsOnlyToReadIt()
    {
        Assert.True(Caps(encoder: null, write: false).CanInspectRecordings);
        Assert.False(Caps(read: false).CanInspectRecordings);
    }

    [Fact]
    public void ABuildWithNothingLoadedSaysSo()
    {
        var caps = Caps(encoder: null, read: false, write: false, problem: "avcodec-62 was not found");

        Assert.True(caps.IsUnavailable);
        Assert.False(caps.CanRecordCombined);
        Assert.False(caps.CanInspectRecordings);
    }

    [Fact]
    public void AWorkingBuildIsNotReportedAsUnavailable()
    {
        Assert.False(Caps().IsUnavailable);

        // Including one that can decode but not encode, which is what the
        // scrcpy bundle is. Mirroring works; combined recording does not.
        Assert.False(Caps(encoder: null, write: true).IsUnavailable);
    }
}

/// <summary>
/// The probe against whatever FFmpeg is actually here.
/// </summary>
/// <remarks>
/// <para>
/// Both outcomes matter. On a developer machine the libraries are present and
/// this records what that build really has — the capability numbers this
/// feature was planned against came from measuring, not from reading a
/// configure line. On a build agent they are absent, because the binaries are
/// fetched rather than committed, and the probe has to answer with a problem
/// instead of throwing out of a static initialiser.
/// </para>
/// <para>
/// Runs in its own collection: the search path and the cached answer are both
/// process-wide, and cannot be set twice.
/// </para>
/// </remarks>
[Collection("ffmpeg-native")]
public class FFmpegProbeTests
{
    /// <summary>The bundled library folder, or null if this checkout has none.</summary>
    private static string? BundleFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);

        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "MirrorHub.App", "Resources", "scrcpy");

            if (Directory.Exists(candidate)
                && File.Exists(Path.Combine(candidate, FFmpegVideoDecoder.NativeLibraryFileName("avcodec"))))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    [Fact]
    public void ItAnswersWhetherOrNotFFmpegIsThere()
    {
        var folder = BundleFolder();

        if (folder is null)
        {
            // The normal case on a build agent. The point is that it returns
            // rather than throws: a missing native library surfaces as a
            // sentence in the window, not as a crash before anything is drawn.
            var missing = FFmpegProbe.Probe();

            Assert.True(missing.IsUnavailable || !missing.CanRecordCombined);
            Assert.False(missing.CanRecordCombined && missing.H264Encoder is null);
            return;
        }

        Assert.True(FFmpegVideoDecoder.TryConfigureSearchPath(folder, out var problem), problem);

        var caps = FFmpegProbe.Probe();

        Assert.Null(caps.Problem);

        // Decoding is the one thing every bundle must do, and it is what
        // mirroring depends on. Recording a container needs a muxer.
        Assert.True(caps.CanWriteMp4, "the bundled FFmpeg cannot write MP4, so recording cannot work");

        // Whether there is an encoder is exactly what differs between the
        // trimmed scrcpy build and a general one, and it is the thing combined
        // recording turns on. Asserted as a consistent pair rather than as a
        // fixed answer, because both bundles are legitimate.
        Assert.Equal(caps.H264Encoder is not null && caps.CanWriteMp4, caps.CanRecordCombined);
        Assert.Equal(caps.CanReadMp4, caps.CanInspectRecordings);
    }

    [Fact]
    public void TheAnswerIsCachedBecauseItCannotChange()
    {
        var first = FFmpegProbe.Current;
        var second = FFmpegProbe.Current;

        Assert.Same(first, second);

        FFmpegProbe.Reset();
        Assert.NotSame(first, FFmpegProbe.Current);
    }
}

/// <summary>
/// Keeps the native probes off the same thread as anything else that sets
/// <c>ffmpeg.RootPath</c>, which is process-wide and cannot be set twice.
/// </summary>
[CollectionDefinition("ffmpeg-native", DisableParallelization = true)]
public sealed class FFmpegNativeCollection { }
