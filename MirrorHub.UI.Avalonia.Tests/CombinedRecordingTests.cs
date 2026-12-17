using MirrorHub.Core.Adb;
using MirrorHub.Core.Settings;
using MirrorHub.Streaming.Recording;
using MirrorHub.UI.Avalonia.Converters;
using MirrorHub.UI.Avalonia.ViewModels;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// Offering — or declining to offer — one video of every device.
/// </summary>
/// <remarks>
/// Whether this works depends on which FFmpeg was bundled, so the shell has to
/// say which case it is in. On the build that ships on Windows today there is
/// no H.264 encoder, and these cover what that user sees: a control that is
/// visibly unavailable with a reason, rather than one that looks fine and
/// produces nothing.
/// </remarks>
public class CombinedRecordingTests : IDisposable
{
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(), "mirrorhub-combined-ui-" + Guid.NewGuid().ToString("N"));

    public CombinedRecordingTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { }
    }

    private MainViewModel New()
        => new(new AdbService("adb"), new SettingsStore(Path.Combine(_folder, "settings.json")));

    // --- Saying which case we are in ----------------------------------------

    [Fact]
    public void AvailabilityAgreesWithTheReason()
    {
        // Two properties, one answer. A control enabled by one and explained
        // by the other would eventually disagree.
        Assert.Equal(
            MainViewModel.CombinedRecordingUnavailable is null,
            MainViewModel.CanRecordCombined);
    }

    [Fact]
    public void AvailabilityAgreesWithTheRecorder()
    {
        // The shell must not form its own opinion about what FFmpeg can do.
        if (!CombinedRecorder.IsSupported)
            Assert.False(MainViewModel.CanRecordCombined);
    }

    [Fact]
    public void TheReasonNamesTheCauseAndWhatStillWorks()
    {
        if (MainViewModel.CanRecordCombined) return;

        var reason = MainViewModel.CombinedRecordingUnavailable!;

        Assert.Contains("encoder", reason);

        // The useful half. Someone who cannot combine devices can still record
        // each of them, and being told so is the difference between a
        // limitation and a dead end.
        Assert.Contains("each device on its own", reason);
    }

    [Fact]
    public void TheTooltipCarriesTheReasonWhenThereIsOne()
    {
        // The button is disabled, so the tooltip is the only place left to
        // explain it.
        if (MainViewModel.CanRecordCombined)
            Assert.DoesNotContain("encoder", MainViewModel.CombinedRecordingTooltip);
        else
            Assert.Equal(MainViewModel.CombinedRecordingUnavailable, MainViewModel.CombinedRecordingTooltip);
    }

    [Fact]
    public void TheTooltipAlwaysSaysSomething()
    {
        Assert.False(string.IsNullOrWhiteSpace(MainViewModel.CombinedRecordingTooltip));
    }

    // --- Pressing it --------------------------------------------------------

    [Fact]
    public void WithNothingMirroredItSaysSoRatherThanStarting()
    {
        var vm = New();

        vm.ToggleCombinedRecordingCommand.Execute(null);

        Assert.False(vm.IsRecordingCombined);
        Assert.Null(vm.CombinedRecordingPath);

        // Either message is correct depending on the build; both are an
        // explanation rather than silence.
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusMessage));
        Assert.NotEqual("Looking for devices…", vm.StatusMessage);
    }

    [Fact]
    public void OnABuildThatCannotEncodeItExplainsInsteadOfFailingQuietly()
    {
        if (MainViewModel.CanRecordCombined) return;

        var vm = New();
        vm.ToggleCombinedRecordingCommand.Execute(null);

        Assert.Equal(MainViewModel.CombinedRecordingUnavailable, vm.StatusMessage);
        Assert.False(vm.IsRecordingCombined);
    }

    [Fact]
    public void StoppingWhenNothingIsRunningDoesNothing()
    {
        var vm = New();
        var before = vm.StatusMessage;

        vm.StopCombinedRecording();

        Assert.Equal(before, vm.StatusMessage);
        Assert.False(vm.IsRecordingCombined);
    }

    // --- The label ----------------------------------------------------------

    [Fact]
    public void TheButtonNamesTheActionRatherThanTheState()
    {
        // "Recording…" beside a button that stops it leaves the user guessing
        // whether pressing it starts another one.
        var converter = new CombinedRecordLabelConverter();

        Assert.Equal("Record all", converter.Convert(false, typeof(string), null, null!));
        Assert.Equal("Stop recording all", converter.Convert(true, typeof(string), null, null!));
    }
}
