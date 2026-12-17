using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MirrorHub.Core.Adb;
using MirrorHub.Core.Input;
using MirrorHub.Core.Models;
using MirrorHub.Core.Notifications;
using MirrorHub.Core.Scrcpy;
using MirrorHub.UI.Avalonia.Themes;
using MirrorHub.Core.Settings;

using MirrorHub.Streaming.Recording;
using MirrorHub.UI.Avalonia.Layout;

namespace MirrorHub.UI.Avalonia.ViewModels;

/// <summary>
/// The shell: a device list on one side, a grid of live mirrors on the other.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly AdbService _adb;
    private readonly AdbDeviceWatcher _watcher;
    private readonly SettingsStore _settingsStore;
    private MirrorHubSettings _settings;

    /// <summary>
    /// Transient notifications, over the window.
    /// </summary>
    /// <remarks>
    /// Alongside the status line rather than instead of it. The status line is
    /// one slot, so two things happening together means one is never seen —
    /// and anything worth telling the user about while they are looking
    /// elsewhere needs somewhere that is not a single line of grey text.
    /// </remarks>
    public ToastsViewModel Toasts { get; } = new();

    /// <summary>
    /// Every command by name, once the window has said what it offers.
    /// </summary>
    /// <remarks>
    /// Null until <see cref="AttachPalette"/>, because only the window knows
    /// which commands exist — the view model has some of them and the view has
    /// the rest. Deriving the list from that one map is what stops the palette
    /// listing something that does nothing.
    /// </remarks>
    public CommandPaletteViewModel? Palette { get; private set; }

    /// <summary>Gives the palette the window's command map.</summary>
    public void AttachPalette(IReadOnlyDictionary<string, System.Windows.Input.ICommand> commands)
    {
        Palette ??= new CommandPaletteViewModel(commands);
        OnPropertyChanged(nameof(Palette));
    }

    /// <summary>Every device adb reports, unfiltered.</summary>
    public ObservableCollection<AndroidDevice> Devices { get; } = new();

    /// <summary>
    /// The devices the list actually shows.
    /// </summary>
    /// <remarks>
    /// A separate collection rather than a filtered view over
    /// <see cref="Devices"/>, because the unfiltered set is still wanted:
    /// "mirror all online" means all of them, not all the ones matching
    /// whatever is in the search box. A filter hides rows; it does not change
    /// what the fleet is.
    /// </remarks>
    public ObservableCollection<AndroidDevice> VisibleDevices { get; } = new();

    /// <summary>What the user typed into the device search box.</summary>
    [ObservableProperty] private string? _deviceQuery;
    public ObservableCollection<MirrorTileViewModel> Tiles { get; } = new();

    [ObservableProperty] private AndroidDevice? _selectedDevice;
    [ObservableProperty] private string _statusMessage = "Looking for devices…";
    [ObservableProperty] private string? _blockingProblem;

    /// <summary>Grid or tabs. Persisted, because it is a working preference rather than a mode.</summary>
    [ObservableProperty] private ViewMode _viewMode;

    /// <summary>0 for automatic, otherwise a fixed column count.</summary>
    [ObservableProperty] private int _gridColumns;

    /// <summary>Columns the grid actually uses, after the breakpoint cap.</summary>
    [ObservableProperty] private int _effectiveColumns = 1;

    [ObservableProperty] private MirrorTileViewModel? _selectedTile;

    partial void OnSelectedDeviceChanged(AndroidDevice? value)
    {
        if (TileFor(value?.Serial) is not { } tile) return;
        SelectedTile = tile;
        if (IsFocusMode && FocusedTile != tile) ToggleFocus(tile);
    }

    partial void OnSelectedTileChanged(MirrorTileViewModel? oldValue, MirrorTileViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
    }

    /// <summary>
    /// The tile filling the window, or null for the normal layout.
    /// </summary>
    /// <remarks>
    /// A grid cell on a laptop is a few hundred pixels of a phone. Expanding
    /// one to the whole window is what makes the grid usable as a working view
    /// rather than only a monitoring one.
    /// </remarks>

    /// <summary>
    /// A device the user tried to mirror that cannot be, with advice attached.
    /// </summary>
    [ObservableProperty] private AndroidDevice? _deviceNeedingHelp;

    public string? DeviceHelpReason =>
        DeviceNeedingHelp is null ? null : DeviceAccessHelp.Describe(DeviceNeedingHelp.State);

    public string? DeviceHelpRemedy =>
        DeviceNeedingHelp is null ? null : DeviceAccessHelp.Remedy(DeviceNeedingHelp.State);

    public bool HasDeviceHelp => DeviceNeedingHelp is not null;

    partial void OnDeviceNeedingHelpChanged(AndroidDevice? value)
    {
        OnPropertyChanged(nameof(DeviceHelpReason));
        OnPropertyChanged(nameof(DeviceHelpRemedy));
        OnPropertyChanged(nameof(HasDeviceHelp));
    }

    [RelayCommand] private void DismissDeviceHelp() => DeviceNeedingHelp = null;

    // --- Recording every device into one video ------------------------------

    private CombinedRecordingDriver? _combined;
    private DispatcherTimer? _combinedClock;
    private DateTime _combinedStarted;

    [ObservableProperty] private bool _isRecordingCombined;

    /// <summary>Where the combined recording is going, while one is running.</summary>
    [ObservableProperty] private string? _combinedRecordingPath;

    /// <summary>
    /// Why recording every device into one video is unavailable, or null.
    /// </summary>
    /// <remarks>
    /// Answered before the control is offered rather than after it is pressed.
    /// The compact FFmpeg bundled with scrcpy has no H.264 encoder, so on that
    /// build this cannot work — and a button that is present everywhere and
    /// silently produces nothing on some builds is worse than one that is
    /// visibly unavailable with a reason attached.
    /// </remarks>
    public static string? CombinedRecordingUnavailable
    {
        get
        {
            if (!CombinedRecorder.IsSupported)
                return "This build has no H.264 encoder, so several devices cannot be combined "
                     + "into one video. Recording each device on its own is unaffected.";

            return null;
        }
    }

    public static bool CanRecordCombined => CombinedRecordingUnavailable is null;

    /// <summary>
    /// What the button says when hovered — the reason when it is unavailable,
    /// and what it does when it is not.
    /// </summary>
    public static string CombinedRecordingTooltip =>
        CombinedRecordingUnavailable
        ?? "Record every mirrored device into a single video.";

    /// <summary>
    /// Starts or stops one video of every mirrored device.
    /// </summary>
    /// <remarks>
    /// The frame rate is fixed and the picture is planned once, from the tiles
    /// present at the moment it starts. Both are properties of the file rather
    /// than choices — its dimensions are written into the header — so a device
    /// arriving later is not added and one that leaves goes black in the place
    /// it had. See <see cref="CombinedRecordingDriver"/>.
    /// </remarks>
    [RelayCommand]
    private void ToggleCombinedRecording()
    {
        if (IsRecordingCombined) { StopCombinedRecording(); return; }

        if (CombinedRecordingUnavailable is { } unavailable)
        {
            StatusMessage = unavailable;
            return;
        }

        if (Tiles.Count == 0)
        {
            StatusMessage = "Mirror at least one device first.";
            return;
        }

        var settings = _settingsStore.Load();
        var path = RecordingPaths.ForAllDevices(settings.Recording);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var driver = new CombinedRecordingDriver(new CombinedRecorderSink(path));

        if (!driver.Start(CurrentSources()))
        {
            StatusMessage = driver.Problem ?? "The recording could not be started.";
            driver.Dispose();
            return;
        }

        _combined = driver;
        _combinedStarted = DateTime.UtcNow;
        CombinedRecordingPath = path;
        IsRecordingCombined = true;

        // Its own timer, at the recording's frame rate. The tiles' clock ticks
        // once a second and only updates a caption; driving an encoder off it
        // would produce a one-frame-per-second video.
        _combinedClock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000.0 / CombinedFrameRate) };
        _combinedClock.Tick += (_, _) => TickCombinedRecording();
        _combinedClock.Start();

        StatusMessage = $"Recording {StatusLabels.Devices(Tiles.Count)} to {Path.GetFileName(path)}";
    }

    private const int CombinedFrameRate = 30;

    /// <summary>The mirrors as the recorder sees them, in tile order.</summary>
    private List<RecordingSource> CurrentSources()
        => Tiles.Select(t => new RecordingSource(t.VideoWidth, t.VideoHeight, t.LatestFrame)).ToList();

    private void TickCombinedRecording()
    {
        if (_combined is null) return;

        var elapsed = (long)(DateTime.UtcNow - _combinedStarted).TotalMilliseconds;

        // Wall clock rather than a tick count. A timer that fires late — and
        // this one will, behind six decoders — would otherwise make the
        // recording shorter than the thing it recorded.
        if (!_combined.Tick(CurrentSources(), elapsed))
        {
            // The case a status line serves worst: it stopped by itself, and
            // the user is looking at a phone rather than at the strip.
            Toasts.Error(
                "The combined recording stopped",
                "The encoder rejected a frame. The file has been closed and is playable.");

            StatusMessage = "The combined recording stopped unexpectedly.";
            StopCombinedRecording();
        }
    }

    /// <summary>Finishes the combined recording, if one is running.</summary>
    public void StopCombinedRecording()
    {
        if (_combined is null) return;

        _combinedClock?.Stop();
        _combinedClock = null;

        var path = CombinedRecordingPath;
        var frames = _combined.Ticks;

        _combined.Dispose();
        _combined = null;

        IsRecordingCombined = false;
        CombinedRecordingPath = null;

        StatusMessage = path is null
            ? "Recording stopped."
            : $"Saved {Path.GetFileName(path)} ({frames} frames).";

        if (path is not null)
            Toasts.Success("Recording saved", $"{Path.GetFileName(path)} · {frames} frames");
    }

    /// <summary>
    /// Which tile is where: the grid, the stage, the filmstrip, or filling the
    /// window.
    /// </summary>
    /// <remarks>
    /// <see cref="StageLayout"/> in Core, shared with the WPF build. The rules
    /// that are awkward are the ones about change — the focused device going
    /// offline, the last tile closing, and the fact that focus and fullscreen
    /// compose rather than replace each other, so leaving fullscreen has to
    /// return to whichever was underneath.
    /// </remarks>
    private readonly StageLayout _stage = new();

    /// <summary>The tile filling the window, with every piece of chrome hidden.</summary>
    public MirrorTileViewModel? FullscreenTile => TileFor(_stage.Fullscreen);

    /// <summary>The tile on the stage in focus mode.</summary>
    public MirrorTileViewModel? FocusedTile => TileFor(_stage.Focused);

    /// <summary>The small tiles along the foot of focus mode.</summary>
    public IReadOnlyList<MirrorTileViewModel> Filmstrip =>
        _stage.IsFocusMode
            ? Tiles.Where(t => t.Serial != _stage.Focused).ToList()
            : Array.Empty<MirrorTileViewModel>();

    public bool IsFullscreen => _stage.Fullscreen is not null;

    /// <summary>
    /// One device on the stage with the rest along the foot.
    /// </summary>
    /// <remarks>
    /// Deliberately not the same thing as fullscreen. Fullscreen hides every
    /// piece of chrome and is for watching one device; focus keeps the rail
    /// and the toolbar and is for working on one while the others stay
    /// visible. The WPF build draws the same distinction, and the two shells
    /// meaning different things by the same word is worse than either meaning.
    /// </remarks>
    public bool IsFocusMode => !IsFullscreen && _stage.IsFocusMode;

    public bool IsGridView => !IsFullscreen && !IsFocusMode && ViewMode == ViewMode.Grid;
    public bool IsTabsView => !IsFullscreen && !IsFocusMode && ViewMode == ViewMode.Tabs;

    /// <summary>Whether the rail, toolbar and status strip are shown.</summary>
    public bool IsChromeVisible => !IsFullscreen;

    private MirrorTileViewModel? TileFor(string? serial)
        => serial is null ? null : Tiles.FirstOrDefault(t => t.Serial == serial);

    /// <summary>
    /// Brings the stage's order in line with the tiles that exist.
    /// </summary>
    /// <remarks>
    /// Removals go through <see cref="StageLayout.Remove"/> rather than being
    /// cleared, because that is where the rule lives about what happens to
    /// focus when the focused device is the one that went.
    /// </remarks>
    private void SyncStage()
    {
        foreach (var serial in _stage.Order.Where(s => Tiles.All(t => t.Serial != s)).ToList())
            _stage.Remove(serial);

        foreach (var tile in Tiles) _stage.Add(tile.Serial);

        StageChanged();
    }

    private void StageChanged()
    {
        OnPropertyChanged(nameof(FullscreenTile));
        OnPropertyChanged(nameof(FocusedTile));
        OnPropertyChanged(nameof(Filmstrip));
        OnPropertyChanged(nameof(IsFullscreen));
        OnPropertyChanged(nameof(IsFocusMode));
        OnPropertyChanged(nameof(IsGridView));
        OnPropertyChanged(nameof(IsTabsView));
        OnPropertyChanged(nameof(IsChromeVisible));
    }

    /// <summary>Gives one device the stage, or returns to the grid.</summary>
    public void ToggleFocus(MirrorTileViewModel? tile)
    {
        if (tile is null) return;

        SelectedTile = tile;
        _stage.ToggleFocus(tile.Serial);
        StageChanged();
    }

    [RelayCommand]
    private void ToggleFocusOnSelection()
        => ToggleFocus(FocusedTile ?? SelectedTile ?? Tiles.FirstOrDefault());

    /// <summary>Fills the window with one device, hiding everything else.</summary>
    public void ToggleFullscreen(MirrorTileViewModel? tile)
    {
        if (tile is null) return;

        _stage.ToggleFullscreen(tile.Serial);
        StageChanged();
    }

    /// <summary>
    /// Sends a device button to whichever mirror has the stage.
    /// </summary>
    /// <returns>False when the chord was not a device key, or nothing is focused.</returns>
    /// <remarks>
    /// The focused tile, then the selected one — the same fallback the stage
    /// gestures use, so "the device I am driving" means one thing throughout.
    /// Nothing happens when neither exists, rather than the key going to an
    /// arbitrary tile: a Power sent to the wrong phone is not a small mistake.
    /// </remarks>
    public bool TrySendDeviceKey(string key, bool primary, bool alt, bool shift)
    {
        if (DeviceKeys.Match(key, primary, alt, shift) is not { } deviceKey) return false;

        var tile = FullscreenTile ?? FocusedTile ?? SelectedTile;
        if (tile is null) return false;

        _ = tile.SendDeviceKeyAsync(deviceKey.Keycode);
        StatusMessage = $"{deviceKey.Label} → {tile.Title}";
        return true;
    }

    /// <summary>
    /// Steps focus along the bench without going back to the grid to pick.
    /// </summary>
    public void FocusNext(int step)
    {
        _stage.FocusNext(step);
        StageChanged();
    }

    /// <summary>
    /// Leaves whichever of the two the user is in, innermost first.
    /// </summary>
    /// <remarks>
    /// Escape out of fullscreen returns to focus mode when that is what was
    /// underneath, rather than all the way to the grid. Dropping two levels on
    /// one keypress loses the arrangement the user was working in.
    /// </remarks>
    [RelayCommand]
    private void ExitStage()
    {
        if (_stage.Fullscreen is not null) _stage.ExitFullscreen();
        else _stage.ClearFocus();

        StageChanged();
    }

    /// <summary>The column picker's options: automatic, then 1 to 6.</summary>
    public IReadOnlyList<int> ColumnChoices { get; } = new[] { 0, 1, 2, 3, 4, 5, 6 };

    private double _windowWidth = 1280;
    private double _contentWidth = 1020;

    public MainViewModel(AdbService adb, SettingsStore settingsStore)
    {
        _adb = adb;
        _settingsStore = settingsStore;
        _settings = _settingsStore.Load();
        _viewMode = _settings.Ui.ViewMode;
        _gridColumns = _settings.Ui.GridColumns;
        _watcher = new AdbDeviceWatcher(_adb);

        // Filtered from the list itself, not from the one place that happens
        // to rebuild it. Anything that adds or removes a device — the watcher,
        // a Wi-Fi connect, a test — gets the filter applied without having to
        // remember to ask, which is how a filter quietly stops applying.
        Devices.CollectionChanged += (_, _) => { RefreshGroups(); ApplyDeviceFilter(); };

        // Same reasoning as the filter: the stage follows the tile collection
        // itself, not the handful of places that happen to add to it. A tile
        // added anywhere — a mirror, a workspace, a test — is on the stage's
        // order without anyone having to remember, and StageLayout.Remove gets
        // to do its job when one goes: losing the focused device moves focus
        // along rather than dropping the user into a grid they did not ask for.
        Tiles.CollectionChanged += (_, _) => SyncStage();

        _watcher.DevicesChanged += OnDevicesChanged;
        _watcher.PollError += ex => OnUi(() => StatusMessage = $"adb: {ex.Message}");

        RefreshGroups();
        BlockingProblem = DescribeBlockingProblem();
    }

    /// <summary>
    /// Begins watching for devices.
    /// </summary>
    /// <remarks>
    /// Separate from the constructor on purpose. Both of these reach outside
    /// the process — one spawns adb on a timer, the other makes an HTTP
    /// request — and a constructor that does either cannot be built in a test,
    /// or anywhere else that wants the view model without the side effects.
    /// </remarks>
    public void Start()
    {
        if (_started) return;
        _started = true;

        _watcher.Start();
        Toasts.Start();

        // One timer for every tile rather than one each: the only thing it
        // drives is a caption, and six timers to update six labels is six
        // wakeups a second for no benefit.
        _recordingClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _recordingClock.Tick += (_, _) =>
        {
            foreach (var tile in Tiles) tile.TickRecordingElapsed();
        };
        _recordingClock.Start();
    }

    private DispatcherTimer? _recordingClock;

    private bool _started;

    /// <summary>
    /// What stops mirroring from working at all, as a sentence — checked up
    /// front so the window can say so instead of every tile failing one by one
    /// with the same message.
    /// </summary>
    private static string? DescribeBlockingProblem()
    {
        if (App.ServerJarPath is null)
            return "scrcpy-server is missing from Resources/scrcpy. Run setup-scrcpy.ps1.";

        return App.DecoderProblem;
    }

    partial void OnDeviceQueryChanged(string? value) => ApplyDeviceFilter();

    /// <summary>
    /// Rebuilds the visible list from the query.
    /// </summary>
    /// <remarks>
    /// The selection is kept when it survives the filter and dropped when it
    /// does not — acting on a device that is no longer on screen is how the
    /// wrong phone gets mirrored.
    /// </remarks>
    private void ApplyDeviceFilter()
    {
        // The group first, then the text. A group is a saved filter, and the
        // two narrow rather than replace each other.
        var inGroup = DeviceGroups.MembersPresent(
            SelectedGroup?.Group, Devices.Select(d => d.Serial)).ToHashSet();

        var visible = DeviceFilter.Apply(
            Devices.Where(d => inGroup.Contains(d.Serial)), DeviceQuery,
            d => (d.Serial, d.Model, _settings.DeviceAliases.GetValueOrDefault(d.Serial)));

        VisibleDevices.Clear();
        foreach (var device in visible) VisibleDevices.Add(device);

        if (SelectedDevice is not null && !visible.Contains(SelectedDevice))
            SelectedDevice = visible.FirstOrDefault();

        OnPropertyChanged(nameof(IsFiltering));
        OnPropertyChanged(nameof(EmptyDeviceListMessage));
        OnPropertyChanged(nameof(CanSaveGroup));
        SaveGroupCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Whether a query is narrowing the list right now.</summary>
    public bool IsFiltering => !string.IsNullOrWhiteSpace(DeviceQuery) || SelectedGroup is not null;

    /// <summary>
    /// What to show in place of the list when it is empty.
    /// </summary>
    /// <remarks>
    /// An empty list under a search box reads equally as "nothing is
    /// connected" and "your search matched nothing", and those want opposite
    /// reactions from the user.
    /// </remarks>
    public string EmptyDeviceListMessage => DeviceFilter.DescribeEmpty(DeviceQuery, Devices.Count);

    /// <summary>Clears the search box.</summary>
    [RelayCommand]
    private void ClearDeviceQuery() => DeviceQuery = null;

    // --- Device groups ------------------------------------------------------

    /// <summary>The saved groups, as they read in a picker.</summary>
    public ObservableCollection<DeviceGroupRow> Groups { get; } = new();

    /// <summary>
    /// The group narrowing the list, or null for the whole fleet.
    /// </summary>
    /// <remarks>
    /// Alongside the text filter rather than instead of it: a group is a
    /// saved filter, and wanting "the tablets, the one called Bench 3" is an
    /// ordinary thing to want.
    /// </remarks>
    [ObservableProperty] private DeviceGroupRow? _selectedGroup;

    [ObservableProperty] private string _newGroupName = string.Empty;

    partial void OnSelectedGroupChanged(DeviceGroupRow? value) => ApplyDeviceFilter();

    public bool CanSaveGroup => !string.IsNullOrWhiteSpace(NewGroupName) && VisibleDevices.Count > 0;

    partial void OnNewGroupNameChanged(string value)
    {
        SaveGroupCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSaveGroup));
    }

    /// <summary>
    /// Saves whatever the list is currently showing, under a name.
    /// </summary>
    /// <remarks>
    /// The visible devices, not the whole fleet — the point is to name a
    /// selection someone has just made with the filter, which is the tedious
    /// half of the job.
    /// </remarks>
    [RelayCommand(CanExecute = nameof(CanSaveGroup))]
    private void SaveGroup()
    {
        if (!DeviceGroups.Save(_settings.DeviceGroups, NewGroupName, VisibleDevices.Select(d => d.Serial)))
        {
            StatusMessage = "A group needs a name and at least one device.";
            return;
        }

        _settingsStore.Save(_settings);
        var name = NewGroupName.Trim();
        NewGroupName = string.Empty;

        RefreshGroups();
        SelectedGroup = Groups.FirstOrDefault(g => g.Name == name);

        Toasts.Success($"Saved “{name}”", StatusLabels.Devices(SelectedGroup?.Group.Serials.Count ?? 0));
    }

    [RelayCommand]
    private void DeleteGroup()
    {
        if (SelectedGroup is not { } row) return;

        if (DeviceGroups.Delete(_settings.DeviceGroups, row.Name))
        {
            _settingsStore.Save(_settings);
            SelectedGroup = null;
            RefreshGroups();
            StatusMessage = $"Deleted the group “{row.Name}”.";
        }
    }

    /// <summary>Rebuilds the picker, re-describing each group against what is here.</summary>
    private void RefreshGroups()
    {
        var present = Devices.Select(d => d.Serial).ToList();
        var selected = SelectedGroup?.Name;

        Groups.Clear();
        foreach (var group in _settings.DeviceGroups)
            Groups.Add(new DeviceGroupRow(group, DeviceGroups.Describe(group, present)));

        if (selected is not null)
            SelectedGroup = Groups.FirstOrDefault(g => g.Name == selected);
    }

    private void OnDevicesChanged(IReadOnlyList<AndroidDevice> devices) => OnUi(() =>
    {
        Devices.Clear();
        foreach (var device in devices) Devices.Add(device);

        StatusMessage = devices.Count switch
        {
            0 => "No devices. Plug one in, or connect over Wi-Fi.",
            1 => "1 device",
            _ => $"{devices.Count} devices",
        };

        // A tile for a device that has gone away has nothing to show and is
        // holding an adb forward open. Drop it.
        foreach (var orphan in Tiles.Where(t => devices.All(d => d.Serial != t.Serial)).ToList())
        {
            Tiles.Remove(orphan);
            _ = orphan.DisposeAsync();

            // Coalesced, because unplugging a hub drops six at once and six
            // toasts shoving each other off the screen tell you less than one
            // saying six.
            Toasts.Show(new Toast(ToastKind.Warning, $"{orphan.Title} disconnected")
            {
                CoalesceKey = "device-disconnected",
                CountedTitleFormat = "{0} devices disconnected",
            });
        }

        RecalculateColumns();
        if (SelectedTile is not null && !Tiles.Contains(SelectedTile)) SelectedTile = Tiles.FirstOrDefault();

        SyncStage();
    });

    /// <summary>
    /// Lists devices now rather than waiting for the next poll.
    /// </summary>
    /// <remarks>
    /// The list is already under a second behind, so this is not about speed.
    /// It is what someone reaches for when the list looks wrong, and it
    /// restarts the adb server on the way — which is the thing that is usually
    /// actually wrong.
    /// </remarks>
    [RelayCommand]
    private async Task RefreshDevicesAsync()
    {
        try
        {
            await _watcher.RefreshNowAsync();
        }
        catch (Exception ex)
        {
            OnUi(() => StatusMessage = $"adb: {ex.Message}");
        }
    }

    // --- Layout -------------------------------------------------------------

    /// <summary>
    /// Records the current size so the column count can respond to it.
    /// </summary>
    public void UpdateAvailableSize(double windowWidth, double contentWidth)
    {
        _windowWidth = windowWidth;
        _contentWidth = contentWidth;
        RecalculateColumns();
    }

    private void RecalculateColumns()
        => EffectiveColumns = GridLayout.ColumnsFor(Tiles.Count, _windowWidth, _contentWidth, GridColumns);

    partial void OnGridColumnsChanged(int value)
    {
        RecalculateColumns();
        _settings.Ui.GridColumns = value;
        PersistUi();
    }

    partial void OnViewModeChanged(ViewMode value)
    {
        OnPropertyChanged(nameof(IsGridView));
        OnPropertyChanged(nameof(IsTabsView));

        _settings.Ui.ViewMode = value;
        PersistUi();
    }

    [RelayCommand] private void ShowGrid() => ShowLayout(ViewMode.Grid);
    [RelayCommand] private void ShowTabs() => ShowLayout(ViewMode.Tabs);

    private void ShowLayout(ViewMode mode)
    {
        if (_stage.IsFocusMode)
        {
            _stage.ClearFocus();
            StageChanged();
        }
        ViewMode = mode;
    }

    [RelayCommand]
    private void SwitchTheme()
    {
        var next = ThemeManager.Effective == AppTheme.Light ? AppTheme.Dark : AppTheme.Light;
        if (!ThemeManager.Apply(next))
        {
            StatusMessage = "Could not load the requested theme.";
            return;
        }
        try
        {
            var current = _settingsStore.Load();
            current.Ui.Theme = next;
            _settingsStore.Save(current);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not save theme: {ex.Message}";
        }
    }

    /// <summary>
    /// Saves the view preferences.
    /// </summary>
    /// <remarks>
    /// Re-read, mutate, write: the settings file is shared with the WPF build
    /// and holds far more than the view mode, so writing back a copy loaded at
    /// startup would silently revert anything changed in between.
    /// </remarks>
    private void PersistUi()
    {
        try
        {
            var current = _settingsStore.Load();
            current.Ui.ViewMode = ViewMode;
            current.Ui.GridColumns = GridColumns;
            _settingsStore.Save(current);
        }
        catch (Exception ex)
        {
            // A preference that cannot be saved is not worth interrupting the
            // session for; it just will not persist.
            StatusMessage = $"Could not save view settings: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task MirrorSelectedAsync()
    {
        if (SelectedDevice is { } device) await MirrorAsync(device);
    }

    [RelayCommand]
    private async Task MirrorAllAsync()
    {
        // Sequential, not Task.WhenAll: each start pushes the JAR and opens an
        // adb forward, and adb serialises badly enough that six at once is
        // slower overall and much likelier to hit the forward-bind race.
        foreach (var device in Devices.Where(d => d.State == DeviceState.Online).ToList())
            await MirrorAsync(device);
    }

    public async Task MirrorAsync(AndroidDevice device)
    {
        if (BlockingProblem is not null) return;
        if (Tiles.Any(t => t.Serial == device.Serial)) return;

        if (device.State != DeviceState.Online)
        {
            // Name the cause and the fix. "Unknown" sends the user searching,
            // and on Linux the answer is a udev rule they will not guess.
            var reason = DeviceAccessHelp.Describe(device.State);
            StatusMessage = reason is null
                ? $"{DisplayNameFor(device.Serial)} is not ready ({device.State})."
                : $"{DisplayNameFor(device.Serial)}: {reason}";

            DeviceNeedingHelp = device;
            return;
        }

        DeviceNeedingHelp = null;

        var tile = new MirrorTileViewModel(device, _adb, App.AdbPath, App.ServerJarPath!);
        Tiles.Add(tile);

        // Put it where the bench says it belongs rather than at the end.
        var arranged = TileOrder.Arrange(Tiles.Select(t => t.Serial), _settings.Ui.TileOrder);
        for (var i = 0; i < arranged.Count; i++)
        {
            var index = Tiles.IndexOf(Tiles.First(t => t.Serial == arranged[i]));
            if (index != i) Tiles.Move(index, i);
        }

        RecalculateColumns();
        SelectedTile ??= tile;

        // Load the latest global and per-device video preferences.
        _settings = _settingsStore.Load();
        var options = ScrcpyOptions.FromSettings(_settings, device.Serial);
        await tile.StartAsync(options);
    }

    [RelayCommand]
    private async Task StopAllAsync()
    {
        foreach (var tile in Tiles.ToList())
        {
            Tiles.Remove(tile);
            await tile.DisposeAsync();
        }

        SelectedTile = null;
        RecalculateColumns();
    }

    /// <summary>
    /// Moves a tile to where another one sits, and remembers the arrangement.
    /// </summary>
    /// <remarks>
    /// A bench of phones has a physical layout worth matching, and adb's own
    /// order changes as devices are plugged and unplugged — so the arrangement
    /// is remembered separately from whatever order they were discovered in.
    /// </remarks>
    public void ReorderTiles(string draggedSerial, string targetSerial)
    {
        var current = Tiles.Select(t => t.Serial).ToList();
        var moved = TileOrder.Move(current, draggedSerial, targetSerial);

        if (moved.SequenceEqual(current)) return;

        // The stage keeps its own order, which is what stepping focus along
        // walks. Leaving it behind would step through the bench in the order
        // the tiles happened to be created in.
        _stage.Move(draggedSerial, targetSerial);

        for (var i = 0; i < moved.Count; i++)
        {
            var index = Tiles.IndexOf(Tiles.First(t => t.Serial == moved[i]));
            if (index != i) Tiles.Move(index, i);
        }

        PersistTileOrder();
    }

    private void PersistTileOrder()
    {
        try
        {
            var settings = _settingsStore.Load();

            settings.Ui.TileOrder = TileOrder
                .Remember(Tiles.Select(t => t.Serial).ToList(), settings.Ui.TileOrder)
                .ToList();

            _settingsStore.Save(settings);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not save the tile order: {ex.Message}";
        }
    }

    /// <summary>The name to show for a serial: the user's alias, else the model.</summary>
    public string DisplayNameFor(string serial)
    {
        if (_settings.DeviceAliases.TryGetValue(serial, out var alias) && !string.IsNullOrWhiteSpace(alias))
            return alias;

        var device = Devices.FirstOrDefault(d => d.Serial == serial);
        return string.IsNullOrWhiteSpace(device?.Model) ? serial : device!.Model!;
    }

    /// <summary>
    /// Brings the mirrored set in line with a workspace.
    /// </summary>
    /// <remarks>
    /// Stops first, then starts. The other order can leave more devices
    /// mirroring at once than either the old or the new workspace wanted,
    /// which on a laptop is the moment decoding falls behind.
    ///
    /// Note what is absent: devices already mirroring and named by the preset
    /// appear in neither list, so they are left running. Restarting them would
    /// drop the video for several seconds and lose whatever was on screen.
    /// </remarks>
    public async Task ApplyWorkspaceAsync(IReadOnlyList<string> toStart, IReadOnlyList<string> toStop)
    {
        foreach (var serial in toStop)
        {
            var tile = Tiles.FirstOrDefault(t => t.Serial == serial);
            if (tile is not null) await CloseAsync(tile);
        }

        foreach (var serial in toStart)
        {
            var device = Devices.FirstOrDefault(d => d.Serial == serial);
            if (device is not null) await MirrorAsync(device);
        }
    }

    public async Task CloseAsync(MirrorTileViewModel tile)
    {
        Tiles.Remove(tile);
        if (ReferenceEquals(SelectedTile, tile)) SelectedTile = Tiles.FirstOrDefault();
        RecalculateColumns();
        await tile.DisposeAsync();
    }

    /// <summary>
    /// Stops every session before the process exits. Each one owns a server
    /// process and an adb forward on the device, and neither is cleaned up by
    /// the process simply ending.
    /// </summary>
    public async Task ShutdownAsync()
    {
        _recordingClock?.Stop();
        _recordingClock = null;

        // Before the tiles go. Finishing the file writes the MP4 index, and
        // without it the recording holds every byte of video and opens in
        // nothing — so closing the window mid-take must not skip this.
        StopCombinedRecording();

        await _watcher.DisposeAsync();

        foreach (var tile in Tiles.ToList())
            await tile.DisposeAsync();

        Tiles.Clear();
    }

    private static void OnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }
}

/// <summary>A saved device group, and how it reads against the bench today.</summary>
public sealed record DeviceGroupRow(DeviceGroup Group, string Description)
{
    public string Name => Group.Name;
}
