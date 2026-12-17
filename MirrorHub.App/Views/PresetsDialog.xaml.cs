using MirrorHub.Core.Models;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using MirrorHub.App;
using MirrorHub.Core.Settings;

namespace MirrorHub.App.Views;

public partial class PresetsDialog : Window
{
    private readonly ObservableCollection<PresetDisplayItem> _presetItems = new();

    public WorkspacePreset? SelectedPreset { get; private set; }

    public PresetsDialog()
    {
        InitializeComponent();
        PresetsListBox.ItemsSource = _presetItems;
        Loaded += (_, _) => LoadPresets();
    }

    private void LoadPresets()
    {
        _presetItems.Clear();
        foreach (var p in App.MainVm.Settings.Presets)
        {
            _presetItems.Add(new PresetDisplayItem
            {
                Preset = p,
                Name = p.Name,
                Description = $"{p.ViewMode} View • {(p.GridColumns == 0 ? "Auto Columns" : $"{p.GridColumns} Columns")} • {StatusLabels.Devices(p.DeviceSerials.Count)} • Created {p.CreatedAt:yyyy-MM-dd HH:mm}"
            });
        }

        var any = _presetItems.Count > 0;
        PresetsEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        PresetsListBox.Visibility = any ? Visibility.Visible : Visibility.Collapsed;

        if (any && PresetsListBox.SelectedIndex < 0)
        {
            PresetsListBox.SelectedIndex = 0;
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        bool hasSelection = PresetsListBox.SelectedItem is PresetDisplayItem;
        ApplyBtn.IsEnabled = hasSelection;
        DeleteBtn.IsEnabled = hasSelection;

        ShowPlan(PresetsListBox.SelectedItem as PresetDisplayItem);
    }

    /// <summary>
    /// Shows what applying the selected preset would do.
    ///
    /// The same PresetPlan the application itself uses, so the preview cannot
    /// describe one reconciliation while another one runs.
    /// </summary>
    private void ShowPlan(PresetDisplayItem? item)
    {
        if (item?.Preset is not { } preset)
        {
            PlanSummary.Text = "Select a preset";
            PlanList.ItemsSource = null;
            return;
        }

        var mirroring = App.MainVm.MirroringSerials;
        var online = App.MainVm.Devices
            .Where(d => d.State == MirrorHub.Core.Models.DeviceState.Online)
            .Select(d => d.Serial);

        var plan = new PresetPlan(
            preset.DeviceSerials, mirroring, online,
            serial => App.MainVm.DisplayNameFor(serial));

        PlanSummary.Text = plan.Summary();

        PlanList.ItemsSource = plan.Steps
            .Select(step => new { step.Name, Action = Describe(step.Action) })
            .ToList();

        ApplyBtn.IsEnabled = !plan.IsNoOp;
        ApplyBtn.ToolTip = plan.IsNoOp
            ? "This preset is already what is on screen."
            : null;
    }

    /// <summary>
    /// The words, not the enum. "Unavailable" is a category; "not connected"
    /// is what the user can do something about.
    /// </summary>
    private static string Describe(PresetAction action) => action switch
    {
        PresetAction.Keep => "already mirroring",
        PresetAction.Start => "will start",
        PresetAction.Stop => "will stop",
        _ => "not connected",
    };

    private void OnSaveCurrentClick(object sender, RoutedEventArgs e)
    {
        var dlg = new NamePromptDialog(
            "Save preset",
            "Name this workspace preset. It stores the view mode, column count " +
            "and the devices currently mirroring.",
            $"Preset {App.MainVm.Settings.Presets.Count + 1}")
        { Owner = this };
        if (dlg.ShowDialog() != true) return;

        var input = dlg.EnteredName;

        var viewMode = App.MainVm.Settings.Ui.ViewMode;
        var cols = App.MainVm.Settings.Ui.GridColumns;
        var activeSerials = App.MainVm.MirroringSerials;

        App.MainVm.SavePreset(input.Trim(), viewMode, cols, activeSerials);
        LoadPresets();
    }

    private void OnApplyClick(object sender, RoutedEventArgs e)
    {
        if (PresetsListBox.SelectedItem is PresetDisplayItem item)
        {
            SelectedPreset = item.Preset;
            DialogResult = true;
        }
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (PresetsListBox.SelectedItem is PresetDisplayItem item)
        {
            var res = MessageBox.Show(
                $"Are you sure you want to delete preset '{item.Name}'?",
                "Confirm Delete",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (res == MessageBoxResult.Yes)
            {
                App.MainVm.DeletePreset(item.Name);
                LoadPresets();
            }
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}

public sealed class PresetDisplayItem
{
    public required WorkspacePreset Preset { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
}
