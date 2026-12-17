using MirrorHub.App;
using MirrorHub.Core.Settings;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// Several settings are baked into the scrcpy command line when a mirror
/// starts. Changing one while devices are mirroring did nothing visible at
/// all: the dialog closed, the value was saved, and every mirror on screen
/// carried on with the old one. The obvious reading is that the setting is
/// broken.
/// </summary>
public class SettingsImpactTests
{
    private static MirrorHubSettings Fresh() => new();

    [Fact]
    public void NoChangesMeansNothingToReport()
    {
        Assert.Empty(SettingsImpact.Between(Fresh(), Fresh()));
    }

    [Theory]
    [InlineData("MaxSize")]
    [InlineData("BitRate")]
    [InlineData("Codec")]
    public void VideoSettingsOnlyApplyToTheNextMirror(string property)
    {
        var after = Fresh();
        typeof(VideoSettings).GetProperty(property)!.SetValue(after.Video, "changed");

        var changes = SettingsImpact.Between(Fresh(), after);

        Assert.Single(changes);
        Assert.Equal(SettingScope.NextMirror, changes[0].Scope);
        Assert.True(SettingsImpact.NeedsMirrorRestart(changes));
    }

    /// <summary>
    /// Theme and text size are already live before Save is pressed, so they
    /// must not drag a restart prompt along with them.
    /// </summary>
    [Fact]
    public void AppearanceChangesDoNotAskToRestartAnything()
    {
        var after = Fresh();
        after.Ui.Theme = AppTheme.Light;
        after.Ui.TextScale = 1.25;

        var changes = SettingsImpact.Between(Fresh(), after);

        Assert.Equal(2, changes.Count);
        Assert.All(changes, c => Assert.Equal(SettingScope.Immediate, c.Scope));
        Assert.False(SettingsImpact.NeedsMirrorRestart(changes));
    }

    [Fact]
    public void TheRecordingFolderAppliesToTheNextRecording()
    {
        var after = Fresh();
        after.Recording.OutputFolder = @"D:\elsewhere";

        var changes = SettingsImpact.Between(Fresh(), after);

        Assert.Equal(SettingScope.NextRecording, changes.Single().Scope);
        Assert.False(SettingsImpact.NeedsMirrorRestart(changes));
    }

    [Fact]
    public void AudioAndClipboardAreMirrorScoped()
    {
        var after = Fresh();
        after.Audio.Enabled = !after.Audio.Enabled;
        after.Mirroring.ClipboardSync = !after.Mirroring.ClipboardSync;

        var changes = SettingsImpact.Between(Fresh(), after);

        Assert.Equal(2, changes.Count);
        Assert.True(SettingsImpact.NeedsMirrorRestart(changes));
    }

    /// <summary>
    /// A text-scale difference too small to see is not a change. Comparing
    /// doubles for exact equality would report one every time the slider
    /// rounds differently.
    /// </summary>
    [Fact]
    public void AnImperceptibleTextScaleChangeIsNotAChange()
    {
        var after = Fresh();
        after.Ui.TextScale += 0.0001;

        Assert.Empty(SettingsImpact.Between(Fresh(), after));
    }

    /// <summary>
    /// The prompt names what changed and how many mirrors hold the old value.
    /// "Some settings require a restart" is a dialog people dismiss without
    /// reading, and then wonder why nothing happened.
    /// </summary>
    [Fact]
    public void ThePromptNamesWhatChangedAndHowMuchIsAffected()
    {
        var after = Fresh();
        after.Video.BitRate = "12M";

        var changes = SettingsImpact.Between(Fresh(), after);

        Assert.Equal(
            "Bit rate only applies when a mirror starts, and 3 mirrors are " +
            "already running with the old value.",
            SettingsImpact.RestartPrompt(changes, 3));
    }

    [Fact]
    public void ThePromptReadsAsEnglishForOneMirror()
    {
        var after = Fresh();
        after.Video.Codec = "h265";

        Assert.Contains("1 mirror is already running",
            SettingsImpact.RestartPrompt(SettingsImpact.Between(Fresh(), after), 1));
    }

    [Theory]
    [InlineData(2, "Max size and Bit rate")]
    [InlineData(3, "Max size, Bit rate and Video codec")]
    public void SeveralChangesAreListedAsASentence(int count, string expected)
    {
        var after = Fresh();
        after.Video.MaxSize = "800";
        if (count >= 2) after.Video.BitRate = "2M";
        if (count >= 3) after.Video.Codec = "av1";

        Assert.StartsWith(expected,
            SettingsImpact.RestartPrompt(SettingsImpact.Between(Fresh(), after), 1));
    }

    /// <summary>
    /// Only mirror-scoped changes reach the prompt. Offering to restart every
    /// mirror because the theme changed would be alarming and pointless.
    /// </summary>
    [Fact]
    public void ThePromptIgnoresChangesThatAreAlreadyLive()
    {
        var after = Fresh();
        after.Ui.Theme = AppTheme.Light;
        after.Video.BitRate = "2M";

        var prompt = SettingsImpact.RestartPrompt(SettingsImpact.Between(Fresh(), after), 2);

        Assert.StartsWith("Bit rate only applies", prompt);
        Assert.DoesNotContain("Theme", prompt);
    }
}
