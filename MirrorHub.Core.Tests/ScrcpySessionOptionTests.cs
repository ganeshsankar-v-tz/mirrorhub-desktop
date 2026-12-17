using MirrorHub.Core.Scrcpy;
using MirrorHub.Core.Settings;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// Audio forwarding and input control are both fixed when a scrcpy session
/// starts, so the per-tile toggles work by rebuilding the options and
/// restarting. These check the rebuild keeps everything else intact — a copy
/// helper that dropped a field would silently reset a user's resolution or
/// re-enable a screen they had turned off.
/// </summary>
public class ScrcpySessionOptionTests
{
    private static ScrcpyOptions Full() => new()
    {
        MaxSize = "1280",
        VideoBitRate = "4M",
        VideoCodec = "h265",
        NoAudio = false,
        NoControl = false,
        StayAwake = true,
        TurnScreenOff = true,
        NoClipboardAutosync = true,
    };

    private static void AssertUnrelatedFieldsSurvive(ScrcpyOptions o)
    {
        Assert.Equal("1280", o.MaxSize);
        Assert.Equal("4M", o.VideoBitRate);
        Assert.Equal("h265", o.VideoCodec);
        Assert.True(o.StayAwake);
        Assert.True(o.TurnScreenOff);
        Assert.True(o.NoClipboardAutosync);
    }

    [Fact]
    public void MutingOnlyChangesAudio()
    {
        var muted = Full().WithAudio(false);

        Assert.True(muted.NoAudio);
        Assert.False(muted.NoControl);
        AssertUnrelatedFieldsSurvive(muted);
        Assert.Contains("--no-audio", muted.ToArgs());
    }

    [Fact]
    public void UnmutingOnlyChangesAudio()
    {
        var loud = Full().WithAudio(true);

        Assert.False(loud.NoAudio);
        AssertUnrelatedFieldsSurvive(loud);
        Assert.DoesNotContain("--no-audio", loud.ToArgs());
    }

    [Fact]
    public void ViewOnlyPassesNoControl()
    {
        var locked = Full().WithControl(false);

        Assert.True(locked.NoControl);
        Assert.False(locked.NoAudio);     // untouched
        AssertUnrelatedFieldsSurvive(locked);
        Assert.Contains("--no-control", locked.ToArgs());
    }

    [Fact]
    public void AllowingInputClearsNoControl()
    {
        var open = Full().WithControl(false).WithControl(true);

        Assert.False(open.NoControl);
        Assert.DoesNotContain("--no-control", open.ToArgs());
    }

    [Fact]
    public void TheTwoTogglesCompose()
    {
        // A tile can be both muted and view-only; applying one must not undo
        // the other, which is how they are layered in BuildOptions.
        var both = Full().WithAudio(false).WithControl(false);

        Assert.True(both.NoAudio);
        Assert.True(both.NoControl);
        AssertUnrelatedFieldsSurvive(both);
    }

    [Fact]
    public void MaxSizeOverrideKeepsTheSessionToggles()
    {
        var o = Full().WithAudio(false).WithControl(false).WithMaxSize("720");

        Assert.Equal("720", o.MaxSize);
        Assert.True(o.NoAudio);
        Assert.True(o.NoControl);
    }

    [Fact]
    public void DeviceGroupsDefaultToEmpty()
        => Assert.Empty(new MirrorHubSettings().DeviceGroups);
}
