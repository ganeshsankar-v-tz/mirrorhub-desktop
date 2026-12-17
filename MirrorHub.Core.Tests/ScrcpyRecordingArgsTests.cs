using MirrorHub.Core.Scrcpy;
using MirrorHub.Core.Settings;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// The recorder is a second scrcpy session next to the live mirror. It has to
/// honour the encoding settings (that is the whole point — recordings used to
/// ignore them) while leaving device-wide screen behaviour to the mirror.
/// </summary>
public class ScrcpyRecordingArgsTests
{
    private static ScrcpyOptions Options(string? maxSize = "1280", string? bitRate = "4M",
        string? codec = "h265", bool noAudio = false)
        => new()
        {
            MaxSize = maxSize,
            VideoBitRate = bitRate,
            VideoCodec = codec,
            NoAudio = noAudio,
            StayAwake = true,
            TurnScreenOff = true,
            NoClipboardAutosync = true,
            NoControl = true,
        };

    [Fact]
    public void CarriesTheEncodingSettings()
    {
        var args = Options().ToRecordingArgs().ToList();

        Assert.Equal(
            new[] { "--max-size", "1280", "--video-bit-rate", "4M", "--video-codec", "h265" },
            args);
    }

    [Fact]
    public void LeavesDeviceStateFlagsToTheMirror()
    {
        // Repeating these on a second session would have the two fight over
        // the phone's screen and clipboard.
        var args = Options().ToRecordingArgs().ToList();

        Assert.DoesNotContain("--stay-awake", args);
        Assert.DoesNotContain("--turn-screen-off", args);
        Assert.DoesNotContain("--no-clipboard-autosync", args);
        Assert.DoesNotContain("--no-control", args);
    }

    [Fact]
    public void MutedAudioIsRecordedSilent()
    {
        Assert.Contains("--no-audio", Options(noAudio: true).ToRecordingArgs());
        Assert.DoesNotContain("--no-audio", Options(noAudio: false).ToRecordingArgs());
    }

    [Fact]
    public void EmptyValuesFallThroughToScrcpyDefaults()
    {
        var args = Options(maxSize: "", bitRate: null, codec: "  ").ToRecordingArgs().ToList();

        Assert.Empty(args);
    }

    [Fact]
    public void LocalVideoSettingsReachTheRecording()
    {
        var settings = new MirrorHubSettings();
        settings.Video.MaxSize = "4096";
        settings.Video.BitRate = "32M";

        var args = ScrcpyOptions.FromSettings(settings, serial: null).ToRecordingArgs().ToList();

        var maxSizeIdx = args.IndexOf("--max-size");
        Assert.True(maxSizeIdx >= 0);
        Assert.Equal(settings.Video.MaxSize, args[maxSizeIdx + 1]);
    }
}
