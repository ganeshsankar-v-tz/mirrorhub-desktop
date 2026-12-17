using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MirrorHub.Core.Models;
using MirrorHub.Core.Settings;

namespace MirrorHub.UI.Avalonia.ViewModels;

/// <summary>
/// Saved workspaces: which devices were mirrored, and how they were laid out.
/// </summary>
/// <remarks>
/// The plan is worked out and shown before anything happens, because applying
/// a preset stops mirrors — which is not a thing to find out about afterwards.
/// <see cref="PresetPlan"/> holds those rules and is shared with the WPF build.
/// </remarks>
public sealed partial class PresetsViewModel : ObservableObject
{
    private readonly SettingsStore _store;
    private readonly Func<IReadOnlyList<string>> _mirroringSerials;
    private readonly Func<IReadOnlyList<string>> _onlineSerials;
    private readonly Func<string, string> _nameOf;
    private readonly Func<IReadOnlyList<string>, IReadOnlyList<string>, Task> _apply;

    private MirrorHubSettings _settings;

    public ObservableCollection<WorkspacePreset> Presets { get; } = new();

    [ObservableProperty] private WorkspacePreset? _selected;
    [ObservableProperty] private string _newName = string.Empty;
    /// <summary>The outcome of the last thing the user did.</summary>
    [ObservableProperty] private string? _status;

    /// <summary>
    /// What opening the selected workspace would do, shown before it happens.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="Status"/> because they are different things and
    /// were overwriting each other — saving a workspace replaced the plan with
    /// "Saved 2 devices", so the next click acted on a summary the user had
    /// never seen.
    /// </remarks>
    [ObservableProperty] private string? _planSummary;

    [ObservableProperty] private bool _isApplying;

    /// <param name="apply">
    /// Given (serials to start, serials to stop), makes it so. Injected rather
    /// than reached for, so the plan can be tested without a device.
    /// </param>
    public PresetsViewModel(
        SettingsStore store,
        Func<IReadOnlyList<string>> mirroringSerials,
        Func<IReadOnlyList<string>> onlineSerials,
        Func<string, string> nameOf,
        Func<IReadOnlyList<string>, IReadOnlyList<string>, Task> apply)
    {
        _store = store;
        _mirroringSerials = mirroringSerials;
        _onlineSerials = onlineSerials;
        _nameOf = nameOf;
        _apply = apply;

        _settings = store.Load();
        foreach (var preset in _settings.Presets) Presets.Add(preset);
    }

    public bool CanSave => !string.IsNullOrWhiteSpace(NewName) && !IsApplying;
    public bool CanApply => Selected is not null && !IsApplying;

    partial void OnNewNameChanged(string value) => SaveCommand.NotifyCanExecuteChanged();

    partial void OnSelectedChanged(WorkspacePreset? value)
    {
        ApplyCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        RefreshPlan();
    }

    /// <summary>
    /// Recomputes the summary from the world as it is now.
    /// </summary>
    /// <remarks>
    /// The plan depends on which devices are mirroring and online, and both
    /// change while this dialog is open. Without a refresh the summary can
    /// describe a workspace that no longer matches reality, immediately before
    /// an action that stops mirrors. Applying always rebuilds the plan, so the
    /// action itself is never stale — only what the user was shown.
    /// </remarks>
    public void RefreshPlan()
        => PlanSummary = Selected is null ? null : DescribePlan(Selected).Summary();

    partial void OnIsApplyingChanged(bool value)
    {
        SaveCommand.NotifyCanExecuteChanged();
        ApplyCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }

    /// <summary>What applying the selected preset would do, before it happens.</summary>
    public PresetPlan DescribePlan(WorkspacePreset preset) =>
        new(preset.DeviceSerials, _mirroringSerials(), _onlineSerials(), _nameOf);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        var name = NewName.Trim();
        var mirroring = _mirroringSerials();

        if (mirroring.Count == 0)
        {
            Status = "Nothing is mirroring, so there is no workspace to save.";
            return;
        }

        var preset = new WorkspacePreset
        {
            Name = name,
            DeviceSerials = mirroring.ToList(),
            ViewMode = _settings.Ui.ViewMode,
            GridColumns = _settings.Ui.GridColumns,
        };

        // Replace by name rather than accumulating duplicates: saving over a
        // preset is what the user means by using the same name again.
        var existing = Presets.FirstOrDefault(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        if (existing is not null) Presets.Remove(existing);
        Presets.Add(preset);

        Persist();

        NewName = string.Empty;
        Selected = preset;
        RefreshPlan();
        Status = $"Saved {StatusLabels.Devices(preset.DeviceSerials.Count)} as \"{name}\".";
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        if (Selected is not { } preset) return;

        var plan = DescribePlan(preset);

        if (plan.IsNoOp)
        {
            Status = "That workspace is already open.";
            return;
        }

        IsApplying = true;
        Status = $"Applying: {plan.Summary()}";
        PlanSummary = plan.Summary();

        try
        {
            // Keep is deliberately not in either list. A device already
            // mirroring must not be torn down and started again — that drops
            // the video for several seconds and loses whatever the user was
            // doing on that phone.
            await _apply(plan.Serials(PresetAction.Start), plan.Serials(PresetAction.Stop));

            var missing = plan.Count(PresetAction.Unavailable);
            Status = missing == 0
                ? $"Opened \"{preset.Name}\"."
                : $"Opened \"{preset.Name}\" — {StatusLabels.Devices(missing)} not connected.";

            RefreshPlan();
        }
        catch (Exception ex)
        {
            Status = $"Could not apply \"{preset.Name}\": {ex.Message}";
        }
        finally
        {
            IsApplying = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Delete()
    {
        if (Selected is not { } preset) return;

        Presets.Remove(preset);
        Selected = null;
        Persist();

        Status = $"Deleted \"{preset.Name}\".";
    }

    /// <summary>
    /// Writes the preset list back.
    /// </summary>
    /// <remarks>
    /// Re-read, mutate, write. The settings file holds far more than presets
    /// and is shared with the WPF build, so saving a copy loaded when this
    /// dialog opened would revert anything changed since.
    /// </remarks>
    private void Persist()
    {
        try
        {
            _settings = _store.Load();
            _settings.Presets = Presets.ToList();
            _store.Save(_settings);
        }
        catch (Exception ex)
        {
            Status = $"Could not save presets: {ex.Message}";
        }
    }
}
