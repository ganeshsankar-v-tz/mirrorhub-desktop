using MirrorHub.Core.Scrcpy;
using MirrorHub.Core.Settings;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// How a per-device override resolves against the global setting.
/// </summary>
/// <remarks>
/// Pinned because the settings UI depends on it and gets no feedback if it is
/// wrong: an override that silently falls back looks exactly like one that was
/// never saved. The rule is that an unset *or empty* override inherits, which
/// means "device native" — an empty resolution — is expressible globally but
/// not per-device.
/// </remarks>
public class DeviceOverrideTests
{
    private const string Serial = "ABC123";

    private static MirrorHubSettings SettingsWith(DeviceOverride? over, string globalMaxSize = "1600")
    {
        var settings = new MirrorHubSettings();
        settings.Video.MaxSize = globalMaxSize;
        settings.Video.BitRate = "8M";
        settings.Video.Codec = "h264";

        if (over is not null) settings.DeviceOverrides[Serial] = over;

        return settings;
    }

    [Fact]
    public void AnOverrideWithAValueWins()
    {
        var options = ScrcpyOptions.FromSettings(
            SettingsWith(new DeviceOverride { MaxSize = "720" }), Serial);

        Assert.Equal("720", options.MaxSize);
    }

    [Fact]
    public void FieldsTheOverrideLeavesUnsetStillComeFromTheGlobal()
    {
        var options = ScrcpyOptions.FromSettings(
            SettingsWith(new DeviceOverride { MaxSize = "720" }), Serial);

        Assert.Equal("8M", options.VideoBitRate);
        Assert.Equal("h264", options.VideoCodec);
    }

    [Fact]
    public void AnEmptyOverrideInheritsRatherThanMeaningNative()
    {
        // The distinction the device-settings dialog has to respect: empty is
        // indistinguishable from unset here, so offering "device native" as a
        // per-device choice would be a control that does nothing.
        var options = ScrcpyOptions.FromSettings(
            SettingsWith(new DeviceOverride { MaxSize = "" }), Serial);

        Assert.Equal("1600", options.MaxSize);
    }

    [Fact]
    public void NativeResolutionIsExpressibleGlobally()
    {
        var options = ScrcpyOptions.FromSettings(SettingsWith(null, globalMaxSize: ""));

        Assert.True(string.IsNullOrEmpty(options.MaxSize));
        Assert.DoesNotContain("--max-size", options.ToArgs());
    }

    [Fact]
    public void AnOverrideForAnotherDeviceIsIgnored()
    {
        var settings = SettingsWith(new DeviceOverride { MaxSize = "480" });

        var options = ScrcpyOptions.FromSettings(settings, "SOME-OTHER-SERIAL");

        Assert.Equal("1600", options.MaxSize);
    }

    [Fact]
    public void NoSerialMeansGlobalOnly()
    {
        var settings = SettingsWith(new DeviceOverride { MaxSize = "480" });

        Assert.Equal("1600", ScrcpyOptions.FromSettings(settings).MaxSize);
    }

    [Fact]
    public void AnOverrideWithNothingSetIsIndistinguishableFromNone()
    {
        // Which is why the dialog removes such an entry rather than storing it.
        Assert.True(new DeviceOverride().IsEmpty);
        Assert.True(new DeviceOverride { MaxSize = "", BitRate = " ", Codec = null }.IsEmpty);
        Assert.False(new DeviceOverride { Codec = "h265" }.IsEmpty);
    }
}
