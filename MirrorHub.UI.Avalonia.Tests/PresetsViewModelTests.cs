using MirrorHub.Core.Models;
using MirrorHub.Core.Settings;
using MirrorHub.UI.Avalonia.ViewModels;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// Saving and opening workspaces.
/// </summary>
/// <remarks>
/// Opening a workspace stops mirrors, so the rules are asserted rather than
/// trusted — in particular the one that says a device already mirroring and
/// named by the preset is left alone. Restarting it would drop the video for
/// several seconds and lose whatever was on that phone.
/// </remarks>
public class PresetsViewModelTests : IDisposable
{
    private readonly string _settingsPath = Path.Combine(
        Path.GetTempPath(), "mirrorhub-presets-" + Guid.NewGuid().ToString("N") + ".json");

    private List<string> _mirroring = new();
    private List<string> _online = new();

    public (List<string> Started, List<string> Stopped) Applied { get; } = (new(), new());

    public void Dispose()
    {
        try { File.Delete(_settingsPath); } catch { }
    }

    private PresetsViewModel New() => new(
        new SettingsStore(_settingsPath),
        () => _mirroring,
        () => _online,
        serial => serial.ToUpperInvariant(),
        (start, stop) =>
        {
            Applied.Started.AddRange(start);
            Applied.Stopped.AddRange(stop);
            return Task.CompletedTask;
        });

    [Fact]
    public void SavingCapturesWhatIsMirroringNow()
    {
        _mirroring = new List<string> { "a", "b" };

        var vm = New();
        vm.NewName = "Test rack";
        vm.SaveCommand.Execute(null);

        var preset = Assert.Single(vm.Presets);
        Assert.Equal("Test rack", preset.Name);
        Assert.Equal(new[] { "a", "b" }, preset.DeviceSerials);
    }

    [Fact]
    public void SavingWithNothingMirroringIsRefusedWithAReason()
    {
        var vm = New();
        vm.NewName = "Empty";
        vm.SaveCommand.Execute(null);

        Assert.Empty(vm.Presets);
        Assert.Contains("Nothing is mirroring", vm.Status);
    }

    [Fact]
    public void ReusingANameOverwritesRatherThanDuplicating()
    {
        _mirroring = new List<string> { "a" };
        var vm = New();
        vm.NewName = "Rack";
        vm.SaveCommand.Execute(null);

        _mirroring = new List<string> { "a", "b" };
        vm.NewName = "rack";   // same name, different case
        vm.SaveCommand.Execute(null);

        var preset = Assert.Single(vm.Presets);
        Assert.Equal(2, preset.DeviceSerials.Count);
    }

    [Fact]
    public void PresetsSurviveBeingReopened()
    {
        _mirroring = new List<string> { "a" };
        var vm = New();
        vm.NewName = "Rack";
        vm.SaveCommand.Execute(null);

        // A second view model over the same file, as if the dialog were closed
        // and opened again.
        var reopened = New();

        Assert.Single(reopened.Presets);
        Assert.Equal("Rack", reopened.Presets[0].Name);
    }

    // --- Applying -----------------------------------------------------------

    [Fact]
    public async Task ADeviceAlreadyMirroringIsLeftRunning()
    {
        // The rule that matters. "a" is in the preset and already up, so it
        // must appear in neither list.
        _mirroring = new List<string> { "a" };
        _online = new List<string> { "a", "b" };

        var vm = New();
        vm.NewName = "Both";
        _mirroring = new List<string> { "a", "b" };
        vm.SaveCommand.Execute(null);

        _mirroring = new List<string> { "a" };
        vm.Selected = vm.Presets[0];

        await vm.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "b" }, Applied.Started);
        Assert.Empty(Applied.Stopped);
    }

    [Fact]
    public async Task ADeviceNotInTheWorkspaceIsStopped()
    {
        // Restoring a workspace means ending up with that workspace, not that
        // workspace plus whatever was already open.
        _mirroring = new List<string> { "a" };
        _online = new List<string> { "a", "b" };

        var vm = New();
        vm.NewName = "Just A";
        vm.SaveCommand.Execute(null);

        _mirroring = new List<string> { "a", "b" };
        vm.Selected = vm.Presets[0];

        await vm.ApplyCommand.ExecuteAsync(null);

        Assert.Empty(Applied.Started);
        Assert.Equal(new[] { "b" }, Applied.Stopped);
    }

    [Fact]
    public async Task ADeviceThatIsNotConnectedIsReportedRatherThanStarted()
    {
        _mirroring = new List<string> { "a", "gone" };
        _online = new List<string> { "a" };

        var vm = New();
        vm.NewName = "With a missing phone";
        vm.SaveCommand.Execute(null);

        _mirroring = new List<string>();
        vm.Selected = vm.Presets[0];

        await vm.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "a" }, Applied.Started);
        Assert.DoesNotContain("gone", Applied.Started);
        Assert.Contains("not connected", vm.Status);
    }

    [Fact]
    public async Task OpeningAWorkspaceThatIsAlreadyOpenDoesNothing()
    {
        _mirroring = new List<string> { "a" };
        _online = new List<string> { "a" };

        var vm = New();
        vm.NewName = "Same";
        vm.SaveCommand.Execute(null);
        vm.Selected = vm.Presets[0];

        await vm.ApplyCommand.ExecuteAsync(null);

        Assert.Empty(Applied.Started);
        Assert.Empty(Applied.Stopped);
        Assert.Contains("already open", vm.Status);
    }

    [Fact]
    public void SelectingAPresetShowsWhatOpeningItWouldDo()
    {
        // Before anything happens, because applying stops mirrors.
        _mirroring = new List<string> { "a", "b" };
        _online = new List<string> { "a", "b", "c" };

        var vm = New();
        vm.NewName = "Two";
        vm.SaveCommand.Execute(null);

        // The world moved while the dialog was open, which is exactly when a
        // stale summary would mislead.
        _mirroring = new List<string> { "a", "c" };
        vm.RefreshPlan();

        Assert.Contains("already mirroring", vm.PlanSummary);
        Assert.Contains("to start", vm.PlanSummary);
        Assert.Contains("to stop", vm.PlanSummary);
    }

    [Fact]
    public void DeletingRemovesItAndPersists()
    {
        _mirroring = new List<string> { "a" };
        var vm = New();
        vm.NewName = "Doomed";
        vm.SaveCommand.Execute(null);
        vm.Selected = vm.Presets[0];

        vm.DeleteCommand.Execute(null);

        Assert.Empty(vm.Presets);
        Assert.Empty(New().Presets);
    }
}
