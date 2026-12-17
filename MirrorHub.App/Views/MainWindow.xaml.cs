using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;
using System.Diagnostics;
using System.IO;
using System.Windows.Interop;
using MirrorHub.App.Controls;
using MirrorHub.App.Interop;
using MirrorHub.App.Recording;
using MirrorHub.Core.Access;
using MirrorHub.Core.Models;
using MirrorHub.Core.Scrcpy;
using MirrorHub.Core.Settings;

using Serilog;

using System.ComponentModel;
using System.Windows.Data;
using MirrorHub.App.Notifications;
using MirrorHub.Core.Notifications;

namespace MirrorHub.App.Views;

/// <summary>
/// One entry in the "recent issues" popup.
///
/// Public and top-level because WPF data-binds to it by reflection; and it
/// carries the severity as a <em>name</em> rather than a resolved brush so the
/// template can pick the colour at render time and survive a theme switch.
/// </summary>
public sealed record IssueEntry(string Time, string Message, string Level);

public partial class MainWindow : Window
{
    private readonly Dictionary<string, MirrorTile> _tiles = new();

    private bool _viewInitDone;
    private MirrorTile? _fullscreenTile;

    /// <summary>
    /// Who is where on the stage. The placement rules live in StageLayout,
    /// where they can be tested without a window; this class moves the visuals
    /// to match what it says.
    /// </summary>
    private readonly StageLayout _stage = new();


    public MainWindow()
    {
        InitializeComponent();
        App.MainVm.DevicesChanged += OnDevicesChanged;
        // A view rather than the collection itself, so filtering never mutates
        // what the rest of the app is looking at, and selection survives it.
        _deviceView = CollectionViewSource.GetDefaultView(App.MainVm.Devices);
        _deviceView.Filter = MatchesFilter;
        DeviceList.ItemsSource = _deviceView;

        // Apply persisted view mode + columns before any user interaction so
        // the Checked/SelectionChanged handlers below don't re-persist during load.
        var ui = App.MainVm.Settings.Ui;
        ViewTabsRadio.IsChecked = ui.ViewMode == ViewMode.Tabs;
        ViewGridRadio.IsChecked = ui.ViewMode == ViewMode.Grid;
        SelectColumnsPreference(ui.GridColumns);
        _viewInitDone = true;
        ApplyViewMode();
        RestoreWindowPlacement();
        UpdateVoiceChrome();

        // The bar grows a button's width when a recording starts; the toasts
        // above it have to move with it.
        FullscreenBar.SizeChanged += (_, _) => UpdateToastClearance();

        // An overlay is a real window even when what it holds is empty, so the
        // toasts are given one only while there is a toast to put in it.
        Toasts.Stack.Visible.CollectionChanged += (_, _) =>
            ToastOverlay.ShowOverlay = Toasts.Stack.Visible.Count > 0;

        Loaded += (_, _) =>
        {
            if (!App.MainVm.ScrcpyAvailable)
            {
                SetStatus($"scrcpy.exe missing at: {App.MainVm.ScrcpyPath}", StatusLevel.Error);
            }
            UpdateChrome();

            if (!App.MainVm.Settings.FirstRunCompleted)
                ShowWelcomeWizard();

            InstallGlobalHotkeys();

        };
        Closed += (_, _) =>
        {
            _hotkeys?.Dispose();
        };
        SizeChanged += (_, _) => RelayoutGrid();
        PreviewKeyDown += (_, ke) =>
        {
            if (ke.Key != Key.Escape) return;

            // An expanded tile is the innermost layer, so Esc peels that off
            // first and only leaves app-wide fullscreen on a second press.
            if (_fullscreenTile is not null)
            {
                ExitFullscreen();
                ke.Handled = true;
            }
            else if (_fullscreenMode)
            {
                SetFullscreenMode(false);
                ke.Handled = true;
            }
        };
    }

    // -------------------------------------------------------------------
    //  Window placement
    //
    //  Reopening at a fixed 1400x820 in the middle of the primary monitor is
    //  wrong for anyone who works on a second screen or keeps the window
    //  maximised — which, for a wall of phone mirrors, is most people.
    // -------------------------------------------------------------------

    private void RestoreWindowPlacement()
    {
        var saved = App.MainVm.Settings.Ui.Window;
        if (saved is null || saved.Width < MinWidth || saved.Height < MinHeight) return;

        // Refuse a position that is no longer on any monitor: a window restored
        // onto a display that has since been unplugged is invisible, and the
        // user has no way to tell the app even opened.
        if (!IsOnScreen(saved)) return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = saved.Left;
        Top = saved.Top;
        Width = saved.Width;
        Height = saved.Height;
        if (saved.Maximized) WindowState = WindowState.Maximized;
    }

    private static bool IsOnScreen(WindowPlacement placement)
    {
        // A generous overlap test against the whole virtual desktop: enough of
        // the title bar has to be reachable to drag the window back.
        const double MinVisible = 120;

        var left = SystemParameters.VirtualScreenLeft;
        var top = SystemParameters.VirtualScreenTop;
        var right = left + SystemParameters.VirtualScreenWidth;
        var bottom = top + SystemParameters.VirtualScreenHeight;

        var overlapX = Math.Min(placement.Left + placement.Width, right) - Math.Max(placement.Left, left);
        var overlapY = Math.Min(placement.Top + placement.Height, bottom) - Math.Max(placement.Top, top);

        return overlapX >= MinVisible && overlapY >= MinVisible;
    }

    private void SaveWindowPlacement()
    {
        try
        {
            // RestoreBounds holds the un-maximised rectangle, which is what has
            // to be remembered — saving the maximised size would leave a window
            // that fills the screen even after un-maximising.
            var bounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;

            if (bounds.Width < 1 || bounds.Height < 1) return;

            var settings = App.MainVm.Settings;
            settings.Ui.Window = new WindowPlacement
            {
                Left = bounds.Left,
                Top = bounds.Top,
                Width = bounds.Width,
                Height = bounds.Height,
                // Fullscreen maximises on the way in; remembering that would
                // reopen maximised for a user who never asked for it.
                Maximized = WindowState == WindowState.Maximized && !_fullscreenMode,
            };
            App.MainVm.SaveSettings(settings);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not save window placement");
        }
    }


    private ICollectionView? _deviceView;

    /// <summary>
    /// Matches a device against the filter box. Name and serial both, because
    /// people search by whichever they happen to have in front of them.
    /// </summary>
    private bool MatchesFilter(object item)
    {
        var text = FilterBox?.Text?.Trim();
        if (string.IsNullOrEmpty(text)) return true;
        if (item is not AndroidDevice d) return true;

        return App.MainVm.DisplayNameFor(d.Serial)
                   .Contains(text, StringComparison.CurrentCultureIgnoreCase)
            || d.Serial.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    private void CmdFilterDevices(object sender, ExecutedRoutedEventArgs e)
    {
        // Reveal it first: the box is hidden below six devices, and a shortcut
        // that focuses something invisible is a shortcut that does nothing.
        FilterRow.Visibility = Visibility.Visible;
        FilterBox.Focus();
        FilterBox.SelectAll();
    }

    /// <summary>
    /// The empty state's one action, which differs by why the list is empty.
    /// Clearing a filter and rescanning for hardware are not the same problem.
    /// </summary>
    private void OnFleetEmptyAction(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(FilterBox.Text))
        {
            FilterBox.Clear();
            FilterBox.Focus();
            return;
        }

        OnRefreshClick(sender, e);
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs e)
    {
        // Selection is kept deliberately, including for rows the filter hides:
        // narrowing the list is a way of finding something, not a way of
        // changing what you had already picked.
        _deviceView?.Refresh();
        UpdateChrome();
    }

    private void OnDevicesChanged() => Dispatcher.Invoke(() =>
    {
        RestoreDeviceSelection();
        UpdateChrome();
    });

    /// <summary>
    /// Serials the user picked in the sidebar, remembered across list updates.
    ///
    /// <see cref="AndroidDevice"/> is a record, so a device that merely changes
    /// state is replaced by a new instance — and WPF answers a replaced item by
    /// dropping it from the selection. Without this the selection silently
    /// vanished the moment the selected phone finished authorising, and
    /// "Add Selected" replied "Select a device first".
    /// </summary>
    private readonly List<string> _selectedSerials = new();

    /// <summary>
    /// Set while the code below is driving the selection, so its own changes
    /// are not mistaken for the user's.
    /// </summary>
    private bool _suppressSelectionMemory;

    private void OnDeviceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionMemory) return;

        foreach (var d in e.AddedItems.OfType<AndroidDevice>())
            if (!_selectedSerials.Contains(d.Serial)) _selectedSerials.Add(d.Serial);

        foreach (var d in e.RemovedItems.OfType<AndroidDevice>())
        {
            // Still in the list → the user really deselected it. Gone → the
            // reconcile replaced that instance, and the pick should survive.
            if (App.MainVm.Devices.Contains(d)) _selectedSerials.Remove(d.Serial);
        }

        UpdateSelectionBar();
    }

    /// <summary>
    /// Re-selects remembered devices that lost their selection to a list
    /// update. Purely additive — clearing first would fire removals for rows
    /// the user still has picked.
    /// </summary>
    private void RestoreDeviceSelection()
    {
        _selectedSerials.RemoveAll(s => App.MainVm.Devices.All(d => d.Serial != s));

        var previous = _suppressSelectionMemory;
        _suppressSelectionMemory = true;
        try
        {
            foreach (var serial in _selectedSerials)
            {
                var match = App.MainVm.Devices.FirstOrDefault(d => d.Serial == serial);
                if (match is not null && !DeviceList.SelectedItems.Contains(match))
                    DeviceList.SelectedItems.Add(match);
            }
        }
        finally { _suppressSelectionMemory = previous; }

        // The suppressed path above returns before the bar is touched, so the
        // restore updates it here instead.
        UpdateSelectionBar();
    }

    /// <summary>
    /// The selection action bar. Present only while something is selected.
    ///
    /// The old sidebar footer kept six buttons on screen permanently, most of
    /// them disabled most of the time. A control that is usually disabled
    /// stops being read: people learn the shape of the corner and skip it, so
    /// the one occasion it matters is the occasion it is missed.
    /// </summary>
    private void UpdateSelectionBar()
    {
        var n = DeviceList.SelectedItems.Count;

        SelectionBar.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (n == 0) return;

        SelectionCountText.Text = n == 1 ? "1 selected" : $"{n} selected";
        MirrorSelectedLabel.Text = StatusLabels.MirrorSelected(n);

        // The label is drawn, but the button's Content is a panel, so WPF has
        // no string to derive a name from.
        AutomationProperties.SetName(MirrorSelectedBtn, MirrorSelectedLabel.Text);
    }

    private void OnClearSelectionClick(object sender, RoutedEventArgs e)
    {
        DeviceList.SelectedItems.Clear();
        _selectedSerials.Clear();
        UpdateSelectionBar();

        // Focus goes back to the list rather than vanishing with the bar that
        // held it, which would strand a keyboard user at the top of the window.
        DeviceList.Focus();
    }

    /// <summary>
    /// Opens the fleet menu from its own button. Without this the menu is
    /// right-click only, which is not discoverable from a "…" affordance.
    /// </summary>
    private void OnFleetMenuClick(object sender, RoutedEventArgs e)
    {
        var button = (FrameworkElement)sender;
        if (button.ContextMenu is not { } menu) return;

        // Labels state their scope before they run.
        MirrorAllMenu.Header = "Mirror all online";
        StopAllMenu.Header = StatusLabels.StopAll(_tiles.Count);
        StopAllMenu.IsEnabled = _tiles.Count > 0;

        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>Devices the user has selected in the sidebar, in list order.</summary>
    private List<AndroidDevice> SelectedDevices()
        => DeviceList.SelectedItems.OfType<AndroidDevice>().ToList();


    // -------------------------------------------------------------------
    //  Shortcuts that survive a focused mirror
    //
    //  A tile hosts a window owned by scrcpy, so once the user clicks a phone
    //  every keystroke goes to that process and WPF's InputBindings stop
    //  firing. Registering these with the OS routes them back to us. See
    //  HotkeyManager for the scoping rules (held only while MirrorHub is the
    //  active app, and nothing bare-alphabetic, so the device keeps its keys).
    // -------------------------------------------------------------------

    private HotkeyManager? _hotkeys;
    private int _escapeHotkeyId = -1;

    private void InstallGlobalHotkeys()
    {
        if (_hotkeys is not null) return;
        _hotkeys = new HotkeyManager(this);

        // The gesture is derived from the command; the action is not.
        //
        // T22 first wrote this as command.Execute(null, this), which looked
        // tidier and did nothing at all. A registered hotkey is delivered as
        // WM_HOTKEY, so WPF never sees the keystroke and never routes it - if
        // the handler does not do the work itself, the gesture is simply dead.
        // That silently killed eight shortcuts that had worked the day before,
        // including the Ctrl+K palette, and no test noticed because every test
        // here asks about gestures rather than about what they run.
        //
        // Calling the handlers directly is what the original five did, and it
        // is why they worked. The duplication worth removing was of gestures,
        // which drift; an explicit action per shortcut is the part that has to
        // be real.
        foreach (var shortcut in GlobalShortcuts.All)
        {
            var gesture = GlobalShortcuts.GestureOf(shortcut);
            var action = ActionFor(shortcut.CommandName);
            if (gesture is null || action is null) continue;

            var label = GlobalShortcuts.CommandOf(shortcut)?.Text ?? shortcut.CommandName;
            _hotkeys.Add(gesture.Modifiers, gesture.Key, action, label);
        }

        // The device keys. Ctrl+Alt, uniformly, so nothing bare-alphabetic is
        // taken from the phone.
        foreach (var key in GlobalShortcuts.DeviceKeys)
        {
            var entry = key;
            _hotkeys.Add(GlobalShortcuts.DeviceKeyModifiers, entry.Key,
                () => SendKeyToFocusedDevice(entry.Keycode, entry.Label),
                entry.Label);
        }

        // Esc is claimed only while something is expanded: the rest of the time
        // it has to keep reaching the phone.
        _escapeHotkeyId = _hotkeys.Add(ModifierKeys.None, Key.Escape,
            OnEscapeHotkey, "Leave fullscreen", enabled: false);
    }

    /// <summary>
    /// What a globally-registered gesture actually does.
    ///
    /// Returning null means "declared but not wired", which
    /// EveryGlobalShortcutIsWiredToSomething turns into a failing test rather
    /// than a dead key.
    /// </summary>
    private Action? ActionFor(string commandName) => commandName switch
    {
        nameof(AppCommands.ToggleFullscreen) => () => SetFullscreenMode(!_fullscreenMode),
        nameof(AppCommands.CommandPalette)   => ToggleCommandPalette,
        nameof(AppCommands.ToggleFocus)      => ToggleFocusMode,
        nameof(AppCommands.MirrorAllOnline)  => () => OnMirrorAllClick(this, new RoutedEventArgs()),
        nameof(AppCommands.BroadcastText)    => () => OnBroadcastClick(this, new RoutedEventArgs()),
        nameof(AppCommands.StopAll)          => () => OnStopAllClick(this, new RoutedEventArgs()),

        nameof(AppCommands.RecordPage) => () =>
        {
                OnRecordPageClick(this, new RoutedEventArgs());
        },

        _ => null,
    };

    /// <summary>
    /// Sends a device key to whichever mirror the user is working in.
    ///
    /// "Whichever" is the whole question. Fullscreen is unambiguous, and so is
    /// focus mode. With a plain grid of six tiles there is no such thing as
    /// the current device, and guessing would send a power button press to an
    /// arbitrary phone - so it says so instead.
    /// </summary>
    private void SendKeyToFocusedDevice(int keycode, string label)
    {
        var serial = _fullscreenTile?.Serial ?? _stage.Focused;

        if (serial is null && _tiles.Count == 1) serial = _tiles.Keys.First();

        if (serial is null || !_tiles.TryGetValue(serial, out var tile))
        {
            SetStatus(
                _tiles.Count == 0
                    ? $"{label} needs a mirrored device."
                    : $"{label} needs one device in focus — press Ctrl+Enter first.",
                StatusLevel.Warn);
            return;
        }

        tile.SendKeycode(keycode);
        SetStatus($"{label} → {App.MainVm.DisplayNameFor(serial)}");
    }

    /// <summary>
    /// F6 and Shift+F6, handled before anything else sees them.
    ///
    /// Not a RoutedUICommand: F6 has to work from wherever focus currently is,
    /// including inside a list or a text box that would otherwise swallow it,
    /// and it is about moving focus rather than about doing anything.
    /// </summary>
    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F6) return;

        CycleZone(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
        e.Handled = true;
    }

    // ----- Responsive layout ------------------------------------------------

    private LayoutSize _layout = LayoutSize.Regular;

    /// <summary>
    /// Fits the chrome to the window.
    ///
    /// At 880px - the window's own declared MinWidth - the toolbar used to be
    /// cut off mid-"Presets", and Sync Controls, the navigation keys, Record
    /// and Broadcast were unreachable. Not cramped: impossible to press, at a
    /// size the application itself says it supports. Confirmed by screenshot
    /// in T16 and left for T36.
    /// </summary>
    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ApplyLayoutSize();
    }

    private void ApplyLayoutSize()
    {
        var size = Breakpoints.For(ActualWidth);
        if (size == _layout && IsLoaded) return;

        _layout = size;

        SidebarColumn.Width = new GridLength(Breakpoints.SidebarWidth(size));

        // Labels first. The icon stays and the tooltip still carries the
        // words, so nothing is lost that a hover cannot recover - whereas a
        // control that folds into a menu is one press further away.
        var labels = Breakpoints.ToolbarLabels(size) ? Visibility.Visible : Visibility.Collapsed;

        FullscreenLabel.Visibility = labels;
        PresetsLabel.Visibility = labels;
        SyncControlsLabel.Visibility = labels;
        BroadcastLabel.Visibility = labels;

        // Then the controls, and only the ones with another route.
        var overflow = Breakpoints.ToolbarOverflow(size);

        var folded = overflow ? Visibility.Collapsed : Visibility.Visible;

        ToolbarOverflowBtn.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;

        PresetsBtn.Visibility = folded;
        SyncGroup.Visibility = folded;
        BroadcastBtn.Visibility = folded;

        // The columns picker goes too. In Compact the cap is two, so the
        // choice is between one and two - which the window size has already
        // very nearly made. It stays reachable in Settings.
        ColumnsPickerPanel.Visibility = folded;

        // What must not fold, at any width: the view-mode switch, fullscreen,
        // record, and the overflow that holds the rest. Everything here has
        // either no other route or is the way back out of a state.

        RelayoutGrid();
    }

    private void OnToolbarOverflowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } button) return;

        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // ----- F6: moving between zones ----------------------------------------

    /// <summary>
    /// The four zones, in the order they appear on screen.
    ///
    /// Tab walks every control in a window; F6 walks the regions. In a layout
    /// with a rail, a device list, a stage and a status rail, tabbing from the
    /// fleet panel to the toolbar means passing through every device row on
    /// the way, which is why the convention exists on every desktop platform.
    /// </summary>
    private FrameworkElement[] Zones() => new FrameworkElement[]
    {
        Rail,
        Sidebar,
        TopToolbar,
        StatusStrip,
    };

    /// <summary>
    /// Moves to the next zone that can actually take focus.
    ///
    /// Skipping the ones that cannot matters: in fullscreen most of these are
    /// collapsed, and a cycle that lands on a hidden zone strands the keyboard
    /// user with no visible focus at all.
    /// </summary>
    private void CycleZone(int step)
    {
        var zones = Zones();

        var current = Array.FindIndex(zones, z => z.IsKeyboardFocusWithin);
        if (current < 0) current = -1;

        for (var i = 1; i <= zones.Length; i++)
        {
            var next = zones[((current + i * step) % zones.Length + zones.Length) % zones.Length];

            if (next.Visibility != Visibility.Visible || !next.IsEnabled) continue;
            if (!next.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))) continue;

            // Name the zone rather than just moving: a focus ring appearing
            // somewhere new is easy to miss, and a screen reader gets nothing
            // from the move on its own.
            SetStatus($"{ZoneName(next)} — F6 moves on, Shift+F6 goes back.");
            return;
        }
    }

    private string ZoneName(FrameworkElement zone) =>
        ReferenceEquals(zone, Rail) ? "Navigation"
        : ReferenceEquals(zone, Sidebar) ? "Devices"
        : ReferenceEquals(zone, TopToolbar) ? "Workspace toolbar"
        : "Status";

    private void OnEscapeHotkey()
    {
        // Same peel-one-layer-at-a-time order as the in-app Esc handler.
        if (_fullscreenTile is not null) ExitFullscreen();
        else if (_fullscreenMode) SetFullscreenMode(false);
    }

    /// <summary>
    /// Claims Esc exactly while there is a fullscreen state to leave.
    /// </summary>
    private void UpdateEscapeHotkey()
    {
        if (_hotkeys is null || _escapeHotkeyId < 0) return;
        _hotkeys.SetEnabled(_escapeHotkeyId, _fullscreenMode || _fullscreenTile is not null);
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        SetStatus("Refreshing…");
        await App.MainVm.RefreshDevicesAsync();
        UpdateChrome();
        SetStatus(StatusLabels.Devices(App.MainVm.Devices.Count) + " detected");
    }

    private async void OnConnectWifiClick(object sender, RoutedEventArgs e)
    {
        var dlg = new ConnectWifiDialog { Owner = this };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.HostPort))
        {
            SetStatus($"Connecting to {dlg.HostPort}…");
            var ok = await App.MainVm.ConnectWifiAsync(dlg.HostPort);

            if (ok) RememberConnection(dlg.HostPort);

            SetStatus(
                ok ? $"Connected {dlg.HostPort}" : $"Failed to connect {dlg.HostPort}",
                ok ? StatusLevel.Info : StatusLevel.Error);
        }
    }

    /// <summary>
    /// Records an address that worked, so it does not have to be looked up on
    /// the phone again next time.
    ///
    /// Successes only. Remembering one that failed would offer it back with
    /// the same confidence as one that worked, and the most common reason for
    /// a failure here is a typo.
    /// </summary>
    private void RememberConnection(string hostPort)
    {
        // adb may not have reported the device yet, in which case the address
        // is remembered without a name and picks one up on a later connect.
        var name = App.MainVm.Devices
            .FirstOrDefault(d => d.Serial.Equals(hostPort, StringComparison.OrdinalIgnoreCase))
            is { } device
            ? App.MainVm.DisplayNameFor(device)
            : null;

        var settings = App.MainVm.Settings;
        settings.RecentConnections = RecentConnections.Remember(
            settings.RecentConnections, hostPort, name, DateTime.Now);

        App.MainVm.SaveSettings(settings);
    }

    private void OnPairWifiClick(object sender, RoutedEventArgs e)
    {
        var dlg = new PairWifiDialog { Owner = this };
        dlg.ShowDialog();
        // Refresh after closing so a freshly-paired device shows up
        _ = App.MainVm.RefreshDevicesAsync();
    }

    private async void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsDialog { Owner = this };
        if (dlg.ShowDialog() != true) return;

        // The dialog decides whether restarting is even worth asking about,
        // because only it knows what changed.
        //
        // This used to ask on every save with a tile open: "3 mirror(s) are
        // running with the old settings. Restart them now to apply?" - after
        // changing the theme, which was already live, or the recording folder,
        // which a running mirror does not care about. A prompt that appears
        // when nothing needs it is a prompt people learn to dismiss, and then
        // they dismiss the one that mattered.
        if (!dlg.RestartMirrorsRequested)
        {
            SetStatus(_tiles.Count == 0
                ? "Settings saved."
                : "Settings saved. Running mirrors keep their current settings.");
            return;
        }

        await RestartAllMirrorsAsync();
    }

    /// <summary>
    /// Restarts every open mirror against the current settings, one at a time —
    /// the same pacing a batch start needs, for the same reason.
    /// </summary>
    private async Task RestartAllMirrorsAsync()
    {
        var serials = _tiles.Keys.ToList();

        for (var i = 0; i < serials.Count; i++)
        {
            var serial = serials[i];
            if (!_tiles.TryGetValue(serial, out var tile)) continue;

            var name = App.MainVm.DisplayNameFor(serial);
            SetStatus($"Restarting {name} ({i + 1}/{serials.Count})…");

            try
            {
                tile.ShowPlaceholder($"Applying new settings to {name}…", warn: false);
                tile.Detach();
                var proc = App.MainVm.RestartMirror(serial);
                tile.Attach(proc);

                await Dispatcher.Yield(DispatcherPriority.Background);
                if (i < serials.Count - 1)
                    await WaitForStreamAsync(App.MainVm.TryGetProcess(serial), StartupOverlapCap);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Restarting {Serial} to apply settings", serial);
                SetStatus($"Could not restart {name}: {ex.Message}",
                    StatusLevel.Error);
                return;
            }
        }

        SetStatus($"New settings applied to {StatusLabels.Mirroring(serials.Count)}.");
    }

    public void ShowWelcomeWizard()
    {
        var w = new WelcomeWizard { Owner = this };
        w.ShowDialog();
    }

    // ----- Device row label + context menu -----

    private void OnDeviceLabelLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBlock tb && tb.DataContext is AndroidDevice d)
            tb.Text = App.MainVm.DisplayNameFor(d);
    }

    private AndroidDevice? DeviceFromSender(object sender)
    {
        if (sender is MenuItem mi && mi.Parent is ContextMenu cm
            && cm.PlacementTarget is FrameworkElement fe
            && fe.DataContext is AndroidDevice d) return d;
        return DeviceList.SelectedItem as AndroidDevice;
    }

    private async void OnCtxMirror(object sender, RoutedEventArgs e)
    {
        var clicked = DeviceFromSender(sender);
        var selected = SelectedDevices();

        // Right-clicking inside a multi-selection acts on the whole selection,
        // which is what every file manager does.
        if (clicked is not null && selected.Count > 1
            && selected.Any(d => d.Serial == clicked.Serial))
        {
            await StartMirrorBatchAsync(selected
                .Where(d => d.State == DeviceState.Online && !_tiles.ContainsKey(d.Serial))
                .ToList());
            return;
        }

        StartMirrorFor(clicked);
    }

    private void OnCtxOverrides(object sender, RoutedEventArgs e)
    {
        var d = DeviceFromSender(sender);
        if (d is null) return;
        var name = App.MainVm.DisplayNameFor(d);
        var dlg = new DeviceOverrideDialog(d.Serial, name) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            var ov = App.MainVm.GetOverride(d.Serial);
            SetStatus(ov is null
                ? $"Overrides cleared for {name}"
                : $"Overrides updated for {name} (applies to new mirror sessions)");
        }
    }

    private void OnCtxRename(object sender, RoutedEventArgs e)
    {
        var d = DeviceFromSender(sender);
        if (d is null) return;

        App.MainVm.Settings.DeviceAliases.TryGetValue(d.Serial, out var current);
        var dlg = new RenameDialog(d.Serial, current) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            App.MainVm.SetAlias(d.Serial, dlg.Alias);
            RefreshDeviceLabels();

            // Live-update any open tile for this serial, tab header included.
            SetTileTitle(d.Serial, App.MainVm.DisplayNameFor(d.Serial, d.Model));

            SetStatus(dlg.Alias is null
                ? $"Alias cleared for {d.Serial}"
                : $"Named {d.Serial} → {dlg.Alias}");
        }
    }

    private void OnCtxCopySerial(object sender, RoutedEventArgs e)
    {
        var d = DeviceFromSender(sender);
        if (d is null) return;
        try
        {
            Clipboard.SetText(d.Serial);
            SetStatus($"Copied serial: {d.Serial}");
        }
        catch (Exception ex)
        {
            SetStatus("Clipboard error: " + ex.Message, StatusLevel.Warn);
        }
    }

    private async void OnCtxDisconnect(object sender, RoutedEventArgs e)
    {
        var d = DeviceFromSender(sender);
        if (d is null) return;
        if (d.Transport != DeviceTransport.Tcp)
        {
            SetStatus("Disconnect only applies to Wi-Fi (TCP) devices.",
                StatusLevel.Warn);
            return;
        }
        SetStatus($"Disconnecting {d.Serial}…");
        try
        {
            await App.MainVm.DisconnectAsync(d.Serial);
            await App.MainVm.RefreshDevicesAsync();
            SetStatus($"Disconnected {d.Serial}");
        }
        catch (Exception ex)
        {
            SetStatus("Disconnect failed: " + ex.Message, StatusLevel.Error);
        }
    }

    /// <summary>
    /// Renames an open mirror everywhere it appears — the tile header and, in
    /// Tabs view, the tab itself. Matching on the TabItem's Tag rather than its
    /// content covers a tile that is currently expanded, whose tab is holding
    /// an empty slot for it.
    /// </summary>
    private void SetTileTitle(string serial, string title)
    {
        if (!_tiles.TryGetValue(serial, out var tile)) return;
        tile.SetTitle(title);

        foreach (var item in MirrorTabs.Items)
            if (item is TabItem ti && (string?)ti.Tag == serial) ti.Header = title;
    }

    /// <summary>
    /// Re-renders the sidebar rows after an alias change. The labels are set
    /// imperatively in <see cref="OnDeviceLabelLoaded"/>, so the containers have
    /// to be rebuilt — which also clears the selection, hence the restore.
    /// </summary>
    private void RefreshDeviceLabels()
    {
        var previous = _suppressSelectionMemory;
        _suppressSelectionMemory = true;
        try { DeviceList.Items.Refresh(); }
        finally { _suppressSelectionMemory = previous; }

        RestoreDeviceSelection();
    }

    // ----- Keyboard shortcut handlers -----

    private void CmdRefreshDevices(object sender, ExecutedRoutedEventArgs e) => OnRefreshClick(sender, e);
    private void CmdOpenSettings(object sender, ExecutedRoutedEventArgs e)   => OnSettingsClick(sender, e);
    private void CmdMirrorAll(object sender, ExecutedRoutedEventArgs e)      => OnMirrorAllClick(sender, e);
    private void CmdRecordPage(object sender, ExecutedRoutedEventArgs e)     => OnRecordPageClick(sender, e);
    private void CmdStopAll(object sender, ExecutedRoutedEventArgs e)        => OnStopAllClick(sender, e);
    private void CmdConnectWifi(object sender, ExecutedRoutedEventArgs e)    => OnConnectWifiClick(sender, e);
    private void CmdPairWifi(object sender, ExecutedRoutedEventArgs e)       => OnPairWifiClick(sender, e);
    private void CmdShowWelcome(object sender, ExecutedRoutedEventArgs e)    => ShowWelcomeWizard();
    private void CmdBroadcastText(object sender, ExecutedRoutedEventArgs e)  => OnBroadcastClick(sender, e);
    private void CmdOpenGallery(object sender, ExecutedRoutedEventArgs e)    => OnRecordingsGalleryClick(sender, e);

    private void OnBroadcastClick(object sender, RoutedEventArgs e)
    {
        var dlg = new BroadcastDialog { Owner = this };
        dlg.ShowDialog();
    }

    private void OnRecordingsGalleryClick(object sender, RoutedEventArgs e)
    {
        var dlg = new RecordingsGalleryDialog { Owner = this };
        dlg.ShowDialog();
    }

    private async void OnBroadcastHomeClick(object sender, RoutedEventArgs e)
        => await App.MainVm.BroadcastKeyEventAsync(3); // KEYCODE_HOME

    private async void OnBroadcastBackClick(object sender, RoutedEventArgs e)
        => await App.MainVm.BroadcastKeyEventAsync(4); // KEYCODE_BACK

    private async void OnBroadcastRecentsClick(object sender, RoutedEventArgs e)
        => await App.MainVm.BroadcastKeyEventAsync(187); // KEYCODE_APP_SWITCH

    private void OnSyncControlsToggled(object sender, RoutedEventArgs e)
    {
        App.MainVm.SyncControlsEnabled = SyncControlsToggle.IsChecked == true;
    }

    // ----- Device groups -----
    //
    // A group is just "these phones" — the test rack, the Android 13 shelf.
    // Built as a menu rather than another dialog: mirroring a saved set is a
    // one-click action, and making the user open and dismiss a window for it
    // would cost more than it saves.

    private void OnGroupsClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = GroupsBtn,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };

        var groups = App.MainVm.DeviceGroups;
        if (groups.Count == 0)
        {
            menu.Items.Add(new MenuItem
            {
                Header = "No groups yet — select devices, then save them as a group",
                IsEnabled = false,
            });
        }
        else
        {
            foreach (var group in groups)
            {
                var online = group.Serials.Count(s => App.MainVm.Devices
                    .Any(d => d.Serial == s && d.State == DeviceState.Online));

                var item = new MenuItem
                {
                    Header = $"Mirror “{group.Name}” ({online}/{group.Serials.Count} online)",
                    IsEnabled = online > 0,
                };
                var captured = group;
                item.Click += async (_, _) => await MirrorGroupAsync(captured);
                menu.Items.Add(item);
            }
        }

        menu.Items.Add(new Separator());

        var selected = SelectedDevices();
        var save = new MenuItem
        {
            Header = selected.Count > 0
                ? $"Save {StatusLabels.Devices(selected.Count).ToLowerInvariant()} as a group…"
                : "Save selection as a group… (select devices first)",
            IsEnabled = selected.Count > 0,
        };
        save.Click += (_, _) => SaveSelectionAsGroup(selected);
        menu.Items.Add(save);

        if (groups.Count > 0)
        {
            var delete = new MenuItem { Header = "Delete group" };
            foreach (var group in groups)
            {
                var item = new MenuItem { Header = group.Name };
                var captured = group;
                item.Click += (_, _) => DeleteGroup(captured);
                delete.Items.Add(item);
            }
            menu.Items.Add(delete);
        }

        menu.IsOpen = true;
    }

    private async Task MirrorGroupAsync(MirrorHub.Core.Settings.DeviceGroup group)
    {
        var targets = group.Serials
            .Select(serial => App.MainVm.Devices.FirstOrDefault(d => d.Serial == serial))
            .Where(d => d is not null && d.State == DeviceState.Online && !_tiles.ContainsKey(d.Serial))
            .Select(d => d!)
            .ToList();

        if (targets.Count == 0)
        {
            SetStatus($"Nothing to start for “{group.Name}” — its devices are offline or already mirroring.",
                StatusLevel.Warn);
            return;
        }

        if (!await StartMirrorBatchAsync(targets))
        {
            SetStatus($"'{group.Name}' not started — another batch of mirrors is still starting.",
                StatusLevel.Warn);
            return;
        }

        var absent = group.Serials.Count(serial => App.MainVm.Devices
            .All(d => d.Serial != serial || d.State != DeviceState.Online));
        if (absent > 0)
            SetStatus($"Started “{group.Name}” — {StatusLabels.Devices(absent)} in the group are not connected.",
                StatusLevel.Warn);
    }

    private void SaveSelectionAsGroup(List<AndroidDevice> selected)
    {
        var dlg = new NamePromptDialog(
            "Save device group",
            $"Name this group of {StatusLabels.Devices(selected.Count)}. You can mirror them " +
            "together later from the same menu.",
            $"Group {App.MainVm.DeviceGroups.Count + 1}",
            App.MainVm.DeviceGroups.Select(g => g.Name).ToList())
        { Owner = this };

        if (dlg.ShowDialog() != true) return;

        App.MainVm.SaveDeviceGroup(dlg.EnteredName, selected.Select(d => d.Serial));
        SetStatus($"Saved group “{dlg.EnteredName}” with {StatusLabels.Devices(selected.Count)}.");
    }

    private void DeleteGroup(MirrorHub.Core.Settings.DeviceGroup group)
    {
        var answer = MessageBox.Show(this,
            $"Delete the group “{group.Name}”?\n\nThe devices themselves are not affected.",
            "MirrorHub", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;

        App.MainVm.DeleteDeviceGroup(group.Name);
        SetStatus($"Deleted group “{group.Name}”.");
    }

    private void OnPresetsClick(object sender, RoutedEventArgs e)
    {
        var dlg = new PresetsDialog { Owner = this };
        if (dlg.ShowDialog() == true && dlg.SelectedPreset != null)
        {
            ApplyWorkspacePreset(dlg.SelectedPreset);
        }
    }

    /// <summary>
    /// Restores a saved workspace.
    ///
    /// The reconciliation is worked out first, as a <see cref="PresetPlan"/>,
    /// and only then carried out. That is what makes "a device already
    /// mirroring is left alone" checkable: restarting a live mirror drops its
    /// video for several seconds, loses whatever the user was doing on that
    /// phone, and is indistinguishable from a crash.
    /// </summary>
    private async void ApplyWorkspacePreset(MirrorHub.Core.Settings.WorkspacePreset preset)
    {
        var plan = PlanFor(preset);

        if (plan.IsNoOp)
        {
            SetStatus($"'{preset.Name}' is already what is on screen — {plan.Summary()}.");
            return;
        }

        // What to go back to. Captured before anything is torn down, and from
        // the live workspace rather than from any preset, because undo has to
        // restore what the user actually had.
        var before = PresetPlan.SnapshotFor(_tiles.Keys);
        var beforeView = App.MainVm.Settings.Ui.ViewMode;
        var beforeColumns = App.MainVm.Settings.Ui.GridColumns;

        var stopping = plan.Serials(PresetAction.Stop);
        if (stopping.Count > 0)
        {
            var recording = stopping
                .Where(s => _tiles[s].IsRecording)
                .Select(s => App.MainVm.DisplayNameFor(s))
                .ToList();
            if (!ConfirmStopRecordings(recording)) return;

            foreach (var serial in stopping) RemoveTile(serial);
        }

        App.MainVm.Settings.Ui.ViewMode = preset.ViewMode;
        App.MainVm.Settings.Ui.GridColumns = preset.GridColumns;
        App.MainVm.SaveSettings(App.MainVm.Settings);

        if (preset.ViewMode == MirrorHub.Core.Settings.ViewMode.Grid) ViewGridRadio.IsChecked = true;
        else ViewTabsRadio.IsChecked = true;

        SelectColumnsPreference(preset.GridColumns);

        var targets = plan.Serials(PresetAction.Start)
            .Select(serial => App.MainVm.Devices.FirstOrDefault(d => d.Serial == serial))
            .Where(d => d is not null)
            .Select(d => d!)
            .ToList();

        ApplyViewMode();
        UpdateChrome();
        RelayoutGrid();

        if (!await StartMirrorBatchAsync(targets))
        {
            SetStatus($"'{preset.Name}' not applied — another batch of mirrors is still starting.",
                StatusLevel.Warn);
            return;
        }

        var unavailable = plan.Count(PresetAction.Unavailable);

        SetStatus(unavailable > 0
            ? $"Applied '{preset.Name}' — {plan.Summary()}."
            : $"Applied '{preset.Name}' — {plan.Summary()}.",
            unavailable > 0 ? StatusLevel.Warn : StatusLevel.Info);

        // Applying a preset stops mirrors, and the user may have picked the
        // wrong one from a list of names. Ten seconds is long enough to notice
        // the grid change and act, short enough that the offer does not linger
        // over a workspace they have started using.
        Toasts.Show(new Toast(
            unavailable > 0 ? ToastKind.Warning : ToastKind.Success,
            $"Applied '{preset.Name}'",
            plan.Summary(),
            "Undo",
            () => RestoreWorkspace(before, beforeView, beforeColumns)));
    }

    /// <summary>The plan for a preset against the workspace as it is now.</summary>
    private PresetPlan PlanFor(MirrorHub.Core.Settings.WorkspacePreset preset) =>
        new(preset.DeviceSerials,
            _tiles.Keys,
            App.MainVm.Devices
                .Where(d => d.State == MirrorHub.Core.Models.DeviceState.Online)
                .Select(d => d.Serial),
            serial => App.MainVm.DisplayNameFor(serial));

    /// <summary>
    /// Puts the workspace back the way undo found it.
    ///
    /// Reuses the same reconciliation: the devices to restore are just another
    /// wanted set, so undo keeps whatever the new preset started that the old
    /// workspace also had, rather than stopping and restarting it.
    /// </summary>
    private async void RestoreWorkspace(
        IReadOnlyList<string> serials,
        MirrorHub.Core.Settings.ViewMode viewMode,
        int columns)
    {
        var plan = new PresetPlan(
            serials,
            _tiles.Keys,
            App.MainVm.Devices
                .Where(d => d.State == MirrorHub.Core.Models.DeviceState.Online)
                .Select(d => d.Serial),
            serial => App.MainVm.DisplayNameFor(serial));

        foreach (var serial in plan.Serials(PresetAction.Stop)) RemoveTile(serial);

        App.MainVm.Settings.Ui.ViewMode = viewMode;
        App.MainVm.Settings.Ui.GridColumns = columns;
        App.MainVm.SaveSettings(App.MainVm.Settings);

        if (viewMode == MirrorHub.Core.Settings.ViewMode.Grid) ViewGridRadio.IsChecked = true;
        else ViewTabsRadio.IsChecked = true;

        SelectColumnsPreference(columns);
        ApplyViewMode();

        var targets = plan.Serials(PresetAction.Start)
            .Select(serial => App.MainVm.Devices.FirstOrDefault(d => d.Serial == serial))
            .Where(d => d is not null)
            .Select(d => d!)
            .ToList();

        await StartMirrorBatchAsync(targets);

        UpdateChrome();
        RelayoutGrid();
        SetStatus("Workspace restored.");
    }

    // ----- Reorder tiles -----

    private void ReorderTiles(string draggedSerial, string targetSerial)
    {
        Log.Debug("Tile reorder requested: {Dragged} onto {Target}", draggedSerial, targetSerial);
        if (draggedSerial == targetSerial) return;
        if (!_tiles.TryGetValue(draggedSerial, out var srcTile) ||
            !_tiles.TryGetValue(targetSerial, out var dstTile)) return;

        // The stage's own order has to follow. The grid is reordered by moving
        // items in the visual container, and _stage.Order is what rebuilds
        // that container when focus mode ends — so without this, focusing and
        // unfocusing would quietly undo an arrangement made by hand.
        _stage.Move(draggedSerial, targetSerial);

        var isGrid = App.MainVm.Settings.Ui.ViewMode == ViewMode.Grid;

        if (isGrid)
        {
            var srcIdx = MirrorGrid.Items.IndexOf(srcTile);
            var dstIdx = MirrorGrid.Items.IndexOf(dstTile);
            if (!MoveItem(MirrorGrid.Items, srcIdx, dstIdx)) return;
        }
        else
        {
            int srcIdx = -1, dstIdx = -1;
            for (var i = 0; i < MirrorTabs.Items.Count; i++)
            {
                if (MirrorTabs.Items[i] is TabItem ti)
                {
                    if (ReferenceEquals(ti.Content, srcTile)) srcIdx = i;
                    else if (ReferenceEquals(ti.Content, dstTile)) dstIdx = i;
                }
            }
            if (!MoveItem(MirrorTabs.Items, srcIdx, dstIdx)) return;

            // Keep looking at the tile that was dragged, not whatever tab
            // happens to sit at the old index now.
            foreach (var item in MirrorTabs.Items)
            {
                if (item is TabItem ti && ReferenceEquals(ti.Content, srcTile))
                {
                    MirrorTabs.SelectedItem = ti;
                    break;
                }
            }
        }

        PersistTileOrder();
        RelayoutGrid();
        SetStatus($"Moved {App.MainVm.DisplayNameFor(draggedSerial)} to " +
                  $"{App.MainVm.DisplayNameFor(targetSerial)}'s position.");
    }

    /// <summary>
    /// Moves one item to another's position, shifting everything in between —
    /// the behaviour a drag implies. This used to swap the two instead, so
    /// dragging the last tile to the front also flung the front tile to the
    /// back, which nobody asked for.
    ///
    /// Removing before inserting matters: holding the same visual in the
    /// collection twice, even momentarily, is something WPF rejects. After the
    /// removal, inserting at <paramref name="to"/> lands on the target's old
    /// position whichever direction the drag went.
    /// </summary>
    private static bool MoveItem(System.Windows.Controls.ItemCollection items, int from, int to)
    {
        if (from < 0 || to < 0 || from == to) return false;
        if (from >= items.Count || to >= items.Count) return false;

        var item = items[from];
        items.RemoveAt(from);
        items.Insert(to, item);
        return true;
    }

    private void PersistTileOrder()
    {
        var order = new List<string>();
        if (App.MainVm.Settings.Ui.ViewMode == ViewMode.Grid)
        {
            foreach (var it in MirrorGrid.Items)
                if (it is MirrorTile mt) order.Add(mt.Serial);
        }
        else
        {
            foreach (var it in MirrorTabs.Items)
                if (it is TabItem ti && ti.Content is MirrorTile mt) order.Add(mt.Serial);
        }
        App.MainVm.Settings.Ui.TileOrder = order;
        App.MainVm.SaveSettings(App.MainVm.Settings);
    }

    /// <summary>
    /// A recording in flight owns an open MP4, so the close is deferred once
    /// while the encoder writes its trailer — otherwise the file is unplayable.
    /// Covers both the combined grid recording and any per-tile recordings.
    /// </summary>
    private bool _closeDeferred;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        var tilesRecording = _tiles.Values.Any(t => t.IsRecording);
        if (!_closeDeferred && (_pageRecorder is not null || tilesRecording))
        {
            _closeDeferred = true;
            e.Cancel = true;
            _ = FinishRecordingThenCloseAsync();
            return;
        }

        SaveWindowPlacement();
        base.OnClosing(e);
    }

    private async Task FinishRecordingThenCloseAsync()
    {
        SetStatus("Finishing recording before closing…");
        await FinishAllRecordingsAsync();
        Close();
    }

    /// <summary>
    /// Finalises every recording this window owns — the combined grid recording
    /// and each tile's own — waiting for scrcpy to write the MP4 trailers.
    /// Public because the updater has to do the same before it hands over to
    /// the installer and takes the process down.
    /// </summary>
    public async Task FinishAllRecordingsAsync()
    {
        try { await StopPageRecordingAsync(); }
        catch (Exception ex) { Log.Error(ex, "Stopping page recording during close"); }

        // Per-tile recordings are separate scrcpy processes; each needs its
        // WM_CLOSE acknowledged before we go away, or the MP4 has no trailer.
        foreach (var tile in _tiles.Values.Where(t => t.IsRecording).ToList())
        {
            try { await tile.FinishRecordingAsync(); }
            catch (Exception ex)
            {
                Log.Error(ex, "Stopping recording for {Serial} during close", tile.Serial);
            }
        }
    }

    /// <summary>
    /// Describes work that quitting right now would interrupt, or null when
    /// there is none. Used to decide whether an action that ends the session
    /// (installing an update) may proceed silently or has to ask first.
    /// </summary>
    public string? DescribeWorkInProgress()
    {
        // Named, not counted. "2 recordings will be stopped" leaves the user
        // to work out which two, and the answer decides whether they press
        // Continue - one of them might be the hour-long capture they started
        // before lunch.
        var recording = _tiles
            .Where(kv => kv.Value.IsRecording)
            .Select(kv => App.MainVm.DisplayNameFor(kv.Key))
            .ToList();

        if (_pageRecorder is not null) recording.Add("the combined recording");

        return WorkInProgress.Describe(recording, _tiles.Count);
    }

    /// <summary>
    /// True when closing now would lose something that cannot be redone.
    /// Losing a mirror costs seconds; losing footage costs the footage.
    /// </summary>
    public bool HasUnrecoverableWork() =>
        _tiles.Values.Any(t => t.IsRecording) || _pageRecorder is not null;

    // ----- Per-tile fullscreen -----

    private void ToggleFullscreen(MirrorTile tile)
    {
        // Capture the current tile first: ExitFullscreen clears _fullscreenTile, so comparing
        // against the field afterwards always looks like a different tile and re-enters.
        var current = _fullscreenTile;
        if (current is not null)
        {
            ExitFullscreen();
            if (!ReferenceEquals(tile, current)) EnterFullscreen(tile);
        }
        else EnterFullscreen(tile);
    }

    private ViewMode _preFullscreenMode;
    private TabItem? _preFullscreenTabItem;
    private int _preFullscreenGridIndex = -1;
    private GridLength _preFullscreenSidebarWidth;
    private double _preFullscreenSidebarMinWidth;
    private double _preFullscreenMainMinWidth;
    private string _preFullscreenTitle = "MirrorHub";

    /// <summary>
    /// Whether the chrome is currently hidden. Two independent features hide it
    /// — expanding a single tile and app-wide fullscreen — and they can be on at
    /// the same time, so the captured "restore to this" values must only ever be
    /// taken from a visible chrome.
    /// </summary>
    private bool _chromeHidden;

    /// <summary>
    /// Hides every piece of app chrome (sidebar, toolbar, status strip) so a
    /// fullscreen tile owns the whole window; restores it verbatim when leaving fullscreen.
    ///
    /// Every value it overwrites is captured on the way down and replayed on the way up —
    /// no hard-coded restores, so changing the XAML can't silently desync this.
    /// </summary>
    private void SetChromeVisible(bool visible)
    {
        // Already in the requested state: re-hiding would capture the hidden
        // values as the ones to restore, and re-showing would undo a hide the
        // other feature still wants.
        if (_chromeHidden == !visible) return;
        _chromeHidden = !visible;

        if (!visible)
        {
            _preFullscreenSidebarWidth = SidebarColumn.Width;
            _preFullscreenSidebarMinWidth = SidebarColumn.MinWidth;
            _preFullscreenMainMinWidth = MainColumn.MinWidth;
            _preFullscreenTitle = Title;

            Sidebar.Visibility = Visibility.Collapsed;
            SidebarColumn.MinWidth = 0;
            SidebarColumn.Width = new GridLength(0);
            MainColumn.MinWidth = 0;

            // The rail never collapses in normal use, but fullscreen means
            // fullscreen: every widget around the mirrors goes.
            Rail.Visibility = Visibility.Collapsed;
            RailColumn.Width = new GridLength(0);

            TopToolbar.Visibility = Visibility.Collapsed;
            StatusStrip.Visibility = Visibility.Collapsed;

            // The status strip is the usual place for the "press Esc" hint, but it
            // was just collapsed. The title bar is the only chrome still on screen,
            // so the way out of fullscreen goes there.
            Title = $"{_preFullscreenTitle} — Fullscreen (press Esc to restore)";
        }
        else
        {
            Sidebar.Visibility = Visibility.Visible;
            SidebarColumn.MinWidth = _preFullscreenSidebarMinWidth;
            SidebarColumn.Width = _preFullscreenSidebarWidth;
            MainColumn.MinWidth = _preFullscreenMainMinWidth;

            Rail.Visibility = Visibility.Visible;
            RailColumn.Width = new GridLength(56);

            TopToolbar.Visibility = Visibility.Visible;
            StatusStrip.Visibility = Visibility.Visible;

            Title = _preFullscreenTitle;
        }
    }

    // ----- App-wide fullscreen (every widget hidden, mirrors only) -----

    /// <summary>
    /// True while the whole window is in fullscreen: the device sidebar, the
    /// toolbar, both banners and the status strip are hidden and only the mirror
    /// grid (or tabs) is left. Unlike <see cref="_fullscreenTile"/> this expands
    /// nothing — every open mirror stays on screen, just without the widgets
    /// around it.
    /// </summary>
    private bool _fullscreenMode;
    private WindowState _preFullscreenWindowState = WindowState.Normal;

    private void OnToggleFullscreenClick(object sender, RoutedEventArgs e)
        => SetFullscreenMode(FullscreenToggle.IsChecked == true);

    private void CmdToggleFullscreen(object sender, ExecutedRoutedEventArgs e)
        => SetFullscreenMode(!_fullscreenMode);

    /// <summary>
    /// Peels one layer, matching Esc: an expanded tile first, then app-wide
    /// fullscreen. The bar is now shown for both, so it can't assume which.
    /// </summary>
    private void OnExitFullscreenOverlayClick(object sender, RoutedEventArgs e)
    {
        if (_fullscreenTile is not null) ExitFullscreen();
        else SetFullscreenMode(false);
    }

    private void SetFullscreenMode(bool on)
    {
        // The toggle is also driven from F11 and the floating button, so its
        // checked state is pushed rather than trusted.
        FullscreenToggle.IsChecked = on;
        if (on == _fullscreenMode) return;
        _fullscreenMode = on;

        if (on)
        {
            // Filling the screen is the other half of "fullscreen" — a window left
            // at its restored size would only have lost its widgets. A window the
            // user had already maximised is left alone.
            _preFullscreenWindowState = WindowState;
            if (WindowState == WindowState.Normal) WindowState = WindowState.Maximized;
            SetChromeVisible(false);
        }
        else
        {
            // A single tile may still be expanded (Esc peels that off first), and
            // it wants the chrome hidden too — so only restore when nothing else does.
            if (_fullscreenTile is null) SetChromeVisible(true);
            if (_preFullscreenWindowState == WindowState.Normal
                && WindowState == WindowState.Maximized)
                WindowState = WindowState.Normal;
        }

        UpdateFullscreenOverlay();
        UpdateChrome();
        RelayoutGrid();
    }

    /// <summary>
    /// Shows the floating control bar whenever the chrome is hidden. It is the
    /// only visible way out once the toolbar is gone, and — because the sidebar
    /// holds the recording buttons — the only way to stop a combined recording
    /// without leaving fullscreen first.
    /// </summary>
    private void UpdateFullscreenOverlay()
    {
        FullscreenOverlay.ShowOverlay = _chromeHidden;
        UpdateToastClearance();
        UpdateEscapeHotkey();
    }

    /// <summary>
    /// Keeps the toasts clear of the fullscreen bar.
    ///
    /// They share the bottom-right corner, and used to share a Grid with it —
    /// so declaration order decided which was drawn on top. Each is now in its
    /// own overlay window, between which there is no such order, so the toasts
    /// are moved up by however tall the bar actually is.
    /// </summary>
    private void UpdateToastClearance()
    {
        const double shadowSlack = -8;          // matches ToastOverlay's resting margin
        const double assumedBarHeight = 44;     // before the bar has ever been laid out

        if (!_chromeHidden)
        {
            ToastOverlay.AnchorMargin = shadowSlack;
            return;
        }

        var bar = FullscreenBar.ActualHeight > 0 ? FullscreenBar.ActualHeight : assumedBarHeight;
        ToastOverlay.AnchorMargin = shadowSlack + bar + 12;
    }

    // ----- Command palette -------------------------------------------------

    /// <summary>
    /// Entries currently listed, so Enter runs the same thing the list shows.
    /// </summary>
    private readonly List<(PaletteEntry Entry, RoutedUICommand Command)> _paletteAll = new();

    /// <summary>
    /// Shown once, until the palette is actually used. A migration note that
    /// keeps reappearing after the user has understood it becomes furniture.
    /// </summary>
    private bool _paletteMigrationSeen;

    private void CmdCommandPalette(object sender, ExecutedRoutedEventArgs e)
        => ToggleCommandPalette();

    /// <summary>
    /// The work, with no event arguments, so the OS-registered gesture and the
    /// WPF command binding can both reach it. A hotkey arrives as WM_HOTKEY
    /// and has no routed event to hand over.
    /// </summary>
    /// <summary>What had focus before the palette opened, so it can be given back.</summary>
    private IInputElement? _focusBeforePalette;

    private void ToggleCommandPalette()
    {
        if (PaletteOverlay.Visibility == Visibility.Visible) { ClosePalette(); return; }

        // Dismissing the palette should leave the user where they were, not at
        // the top of the window. Esc is the most common way out of it, and it
        // usually means "not that, carry on".
        _focusBeforePalette = Keyboard.FocusedElement;

        BuildPaletteCatalog();

        // The note answers the question the user is about to ask, in the place
        // they are looking, rather than in a toast they will miss.
        var note = _paletteMigrationSeen ? null : GestureMigrations.NoteFor("Ctrl+K");
        PaletteMigrationText.Text = note ?? string.Empty;
        PaletteMigrationNote.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;

        PaletteQuery.Text = string.Empty;
        RefreshPalette();

        PaletteOverlay.Visibility = Visibility.Visible;
        PaletteQuery.Focus();
    }

    /// <summary>
    /// Every command, with the scope that owns it.
    ///
    /// Built from AppCommands by reflection rather than listed here, for the
    /// same reason the cheat sheet is: a palette that has to be updated by
    /// hand is a palette that quietly stops listing new commands.
    /// </summary>
    private void BuildPaletteCatalog()
    {
        _paletteAll.Clear();

        foreach (var field in typeof(AppCommands).GetFields())
        {
            if (field.GetValue(null) is not RoutedUICommand command) continue;

            // The palette is a way to run commands, not a way to discover
            // itself.
            if (ReferenceEquals(command, AppCommands.CommandPalette)) continue;

            _paletteAll.Add((
                new PaletteEntry(
                    command.Text,
                    ScopeOf(field.Name),
                    GestureText.For(command).FirstOrDefault() ?? string.Empty,
                    command.CanExecute(null, this)),
                command));
        }
    }

    /// <summary>
    /// Which zone owns a command. The same four scopes the layout is built
    /// from, so the palette groups things the way the window does.
    /// </summary>
    private static string ScopeOf(string name) => name switch
    {
        nameof(AppCommands.OpenSettings) or nameof(AppCommands.ShowWelcome)
            or nameof(AppCommands.OpenGallery) => "App",

        nameof(AppCommands.RefreshDevices) or nameof(AppCommands.FilterDevices)
            or nameof(AppCommands.MirrorAllOnline) or nameof(AppCommands.StopAll)
            or nameof(AppCommands.ConnectWifi) or nameof(AppCommands.PairWifi) => "Fleet",

        _ => "Workspace",
    };

    private void RefreshPalette()
    {
        var ranked = PaletteSearch.Rank(_paletteAll.Select(x => x.Entry), PaletteQuery.Text);

        PaletteList.ItemsSource = ranked;
        if (ranked.Count > 0) PaletteList.SelectedIndex = 0;
    }

    private void OnPaletteQueryChanged(object sender, TextChangedEventArgs e) => RefreshPalette();

    /// <summary>
    /// The arrows move the list while the caret stays in the box, so the user
    /// never has to leave what they are typing to choose what they typed.
    /// </summary>
    private void OnPaletteKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                ClosePalette();
                e.Handled = true;
                break;

            case Key.Enter:
                RunSelectedPaletteEntry();
                e.Handled = true;
                break;

            case Key.Down:
                MovePaletteSelection(1);
                e.Handled = true;
                break;

            case Key.Up:
                MovePaletteSelection(-1);
                e.Handled = true;
                break;
        }
    }

    private void MovePaletteSelection(int step)
    {
        var count = PaletteList.Items.Count;
        if (count == 0) return;

        var next = PaletteList.SelectedIndex + step;

        // Clamped rather than wrapped: a list that jumps from the bottom back
        // to the top is disorienting when you are holding the key down.
        PaletteList.SelectedIndex = Math.Clamp(next, 0, count - 1);
        PaletteList.ScrollIntoView(PaletteList.SelectedItem);
    }

    private void OnPaletteRun(object sender, MouseButtonEventArgs e) => RunSelectedPaletteEntry();

    private void RunSelectedPaletteEntry()
    {
        if (PaletteList.SelectedItem is not PaletteEntry entry) return;

        var match = _paletteAll.FirstOrDefault(x => x.Entry.Title == entry.Title);
        if (match.Command is null) return;

        if (!entry.Enabled)
        {
            SetStatus($"{entry.Title} is not available right now.", StatusLevel.Warn);
            return;
        }

        // Close first. The command may open a dialog, and running it behind a
        // still-visible overlay leaves the dialog looking disabled.
        ClosePalette();
        match.Command.Execute(null, this);
    }

    private void ClosePalette()
    {
        PaletteOverlay.Visibility = Visibility.Collapsed;
        _paletteMigrationSeen = true;

        // A collapsed overlay cannot hold focus, so without this it goes
        // nowhere and Tab restarts from the top of the window.
        if (_focusBeforePalette is not null) Keyboard.Focus(_focusBeforePalette);
        else DeviceList.Focus();

        _focusBeforePalette = null;
    }

    /// <summary>Clicking the dimmed backdrop dismisses; clicking the card does not.</summary>
    private void OnPaletteBackdropClick(object sender, MouseButtonEventArgs e) => ClosePalette();

    private void OnPaletteCardClick(object sender, MouseButtonEventArgs e) => e.Handled = true;

    // ----- Focus mode ------------------------------------------------------

    /// <summary>
    /// Ctrl+Enter. Gives the focused device the stage, or hands it back.
    ///
    /// Bare Enter was the original plan and is the wrong key: Enter belongs to
    /// whatever has focus - the device filter, a dialog's default button, a
    /// text field - and a window-level binding on it would fire in all of
    /// them. Ctrl+Enter costs one modifier and takes nothing away.
    /// </summary>
    private void CmdToggleFocus(object sender, ExecutedRoutedEventArgs e) => ToggleFocusMode();

    /// <summary>See <see cref="ToggleCommandPalette"/> for why this is split.</summary>
    private void ToggleFocusMode()
    {
        // A tabbed stage already shows one device large; focus mode has
        // nothing to add there and two ways of saying the same thing is worse
        // than one.
        if (App.MainVm.Settings.Ui.ViewMode == ViewMode.Tabs)
        {
            SetStatus("Focus mode applies to the grid view.", StatusLevel.Warn);
            return;
        }

        var target = _stage.Focused
                     ?? SelectedDevices().FirstOrDefault()?.Serial
                     ?? _stage.Order.FirstOrDefault();

        if (target is null || !_tiles.ContainsKey(target))
        {
            SetStatus("Mirror a device first.", StatusLevel.Warn);
            return;
        }

        _stage.ToggleFocus(target);
        ApplyStage();

        SetStatus(_stage.IsFocusMode
            ? $"Focused {App.MainVm.DisplayNameFor(target)}. Ctrl+Enter returns to the grid."
            : "Back to the grid.");
    }

    /// <summary>
    /// Moves the tiles to wherever <see cref="_stage"/> says they belong.
    ///
    /// Every tile is detached from its current parent before any is attached,
    /// because a visual with two parents throws and a half-applied layout is
    /// the state this method exists to make impossible.
    /// </summary>
    private void ApplyStage()
    {
        if (_fullscreenTile is not null) return;   // fullscreen owns the stage

        MirrorGrid.Items.Clear();
        Filmstrip.Items.Clear();
        FocusStage.Child = null;

        if (!_stage.IsFocusMode)
        {
            foreach (var serial in _stage.Order)
                if (_tiles.TryGetValue(serial, out var t)) MirrorGrid.Items.Add(t);

            FocusLayout.Visibility = Visibility.Collapsed;
            MirrorScroll.Visibility = Visibility.Visible;
            RelayoutGrid();
            return;
        }

        foreach (var serial in _stage.Order)
        {
            if (!_tiles.TryGetValue(serial, out var tile)) continue;

            if (_stage.SlotOf(serial) == StageSlot.Stage)
            {
                FocusStage.Child = tile;
            }
            else
            {
                // Small enough to be a filmstrip, large enough to tell two
                // devices apart. A 90px thumbnail of a phone screen is a
                // rectangle.
                tile.Width = 200;
                tile.Height = 300;
                Filmstrip.Items.Add(tile);
            }
        }

        MirrorScroll.Visibility = Visibility.Collapsed;
        FocusLayout.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Puts every tile back in the grid without forgetting that focus mode is
    /// on, so fullscreen can borrow the stage and hand it back.
    /// </summary>
    private void SuspendFocusVisuals()
    {
        if (!_stage.IsFocusMode) return;

        Filmstrip.Items.Clear();
        FocusStage.Child = null;
        FocusLayout.Visibility = Visibility.Collapsed;

        foreach (var serial in _stage.Order)
        {
            if (!_tiles.TryGetValue(serial, out var tile)) continue;

            // Undo the filmstrip sizing, or the tile keeps it in the grid.
            tile.Width = double.NaN;
            tile.Height = double.NaN;
            MirrorGrid.Items.Add(tile);
        }

        MirrorScroll.Visibility = Visibility.Visible;
    }

    private void EnterFullscreen(MirrorTile tile)
    {
        if (!_tiles.ContainsValue(tile) || _fullscreenTile is not null) return;

        // Focus mode is suspended, not cancelled: the tiles go back to the
        // grid so the code below can find this one there, and _stage still
        // remembers the focus so ExitFullscreen can restore it. Leaving
        // fullscreen must return the user to what they were doing, not to a
        // grid they did not ask for.
        SuspendFocusVisuals();

        _fullscreenTile = tile;
        _preFullscreenMode = App.MainVm.Settings.Ui.ViewMode;

        // Detach from whatever container currently hosts the tile
        _preFullscreenGridIndex = MirrorGrid.Items.IndexOf(tile);
        if (_preFullscreenGridIndex >= 0)
        {
            MirrorGrid.Items.RemoveAt(_preFullscreenGridIndex);
        }
        else
        {
            foreach (var item in MirrorTabs.Items)
            {
                if (item is TabItem ti && ReferenceEquals(ti.Content, tile))
                {
                    ti.Content = null;
                    _preFullscreenTabItem = ti;
                    break;
                }
            }
        }

        // Hide the normal containers plus all surrounding chrome, then reveal the fullscreen host
        MirrorScroll.Visibility  = Visibility.Collapsed;
        MirrorTabs.Visibility    = Visibility.Collapsed;
        SetChromeVisible(false);
        FullscreenHost.Child     = tile;
        FullscreenHost.Visibility = Visibility.Visible;

        tile.SetFullscreenIcon(true);
        UpdateFullscreenOverlay();
        // No SetStatus here: SetChromeVisible(false) just collapsed the status strip,
        // so anything written to it is invisible until ExitFullscreen overwrites it.
        // The "press Esc" hint goes in the window title instead.
    }

    private void ExitFullscreen()
    {
        var tile = _fullscreenTile;
        if (tile is null) return;
        _fullscreenTile = null;

        FullscreenHost.Child = null;
        FullscreenHost.Visibility = Visibility.Collapsed;
        // App-wide fullscreen outlives an expanded tile: leaving the tile must not
        // hand back the widgets the user asked to hide.
        if (!_fullscreenMode) SetChromeVisible(true);
        UpdateFullscreenOverlay();

        // Re-attach to the original container
        if (_preFullscreenTabItem is not null)
        {
            _preFullscreenTabItem.Content = tile;
            _preFullscreenTabItem = null;
        }
        else
        {
            var idx = _preFullscreenGridIndex >= 0 && _preFullscreenGridIndex <= MirrorGrid.Items.Count
                ? _preFullscreenGridIndex
                : MirrorGrid.Items.Count;
            MirrorGrid.Items.Insert(idx, tile);
        }
        _preFullscreenGridIndex = -1;

        try { tile.SetFullscreenIcon(false); } catch { }

        // Hand the stage back to focus mode if that is what was underneath.
        _stage.ExitFullscreen();
        if (_stage.IsFocusMode) ApplyStage();

        UpdateChrome();
        RelayoutGrid();
        SetStatus(_tiles.Count == 0 ? "Ready" : StatusLabels.Mirroring(_tiles.Count));
    }

    // ----- APK drop on the main area installs on every open tile -----

    /// <summary>
    /// Whether a drop carried any file, ignoring the feature flag. Used only to
    /// decide whether a refusal is worth explaining.
    /// </summary>
    private static bool LooksLikeFileDrop(IDataObject data)
        => data.GetDataPresent(DataFormats.FileDrop)
           && data.GetData(DataFormats.FileDrop) is string[] files
           && files.Any(File.Exists);

    /// <summary>
    /// A drop carrying only directories. Pushing one would need a recursive
    /// copy; refusing out loud beats appearing to do nothing.
    /// </summary>
    private static bool LooksLikeFolderDrop(IDataObject data)
        => data.GetDataPresent(DataFormats.FileDrop)
           && data.GetData(DataFormats.FileDrop) is string[] entries
           && entries.Any(Directory.Exists)
           && !entries.Any(File.Exists);

    private void OnMainDragEnter(object sender, DragEventArgs e) => SetDropEffect(e);

    private void OnMainDragOver(object sender, DragEventArgs e) => SetDropEffect(e);

    private static void SetDropEffect(DragEventArgs e)
    {
        // Gated here rather than at the drop site so the drag cursor already
        // reads "no" — the user finds out before letting go, not after.
        e.Effects = MirrorTile.ClassifyDrop(e.Data, out _) != DropAction.None
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnMainDrop(object sender, DragEventArgs e)
    {
        // A drop on a tile bubbles up — if the tile handled it, skip.
        if (e.Handled) return;

        var action = MirrorTile.ClassifyDrop(e.Data, out var file);
        if (action == DropAction.None)
        {
            // Almost always a folder: ClassifyDrop only accepts files, and a
            // drop that produces no message at all reads as a bug now that
            // arbitrary files are otherwise accepted.
            if (LooksLikeFolderDrop(e.Data))
                SetStatus("Folders can't be sent to a device — drop individual files.",
                    StatusLevel.Warn);
            return;
        }

        if (_tiles.Count == 0)
        {
            SetStatus("Start at least one mirror before dropping a file.",
                StatusLevel.Warn);
            return;
        }

        var name = Path.GetFileName(file);
        var installing = action == DropAction.Install;

        SetStatus(installing
            ? $"Installing {name} on {StatusLabels.Devices(_tiles.Count)}…"
            : $"Copying {name} to {StatusLabels.Devices(_tiles.Count)}…");

        var tiles = _tiles.Values.ToList();
        await Task.WhenAll(tiles.Select(t => installing ? t.InstallAsync(file) : t.PushAsync(file)));

        SetStatus(installing
            ? $"Install of {name} finished on all tiles."
            : $"{name} copied to all tiles ({MirrorHub.Core.Adb.AdbService.DefaultPushDirectory}).");
        e.Handled = true;
    }

    /// <summary>Reports a file that landed on a device, from a tile's push.</summary>
    public void NotifyDeviceFileCopied(string deviceName, string fileName, string remotePath)
        => SetStatus($"Copied {fileName} to {deviceName} — {remotePath}");



    private void OnDeviceDoubleClick(object sender, RoutedEventArgs e)
        => StartMirrorFor(DeviceList.SelectedItem as AndroidDevice);

    private async void OnStartMirrorClick(object sender, RoutedEventArgs e)
    {
        var selected = SelectedDevices();
        if (selected.Count == 0)
        {
            SetStatus("Select a device first (Ctrl or Shift to pick several)",
                StatusLevel.Warn);
            return;
        }

        if (selected.Count == 1)
        {
            StartMirrorFor(selected[0]);
            return;
        }

        // Several at once goes through the same staggered path as "Mirror all":
        // two scrcpy clients setting up their adb tunnels at the same moment
        // race each other.
        await StartMirrorBatchAsync(selected
            .Where(d => d.State == DeviceState.Online && !_tiles.ContainsKey(d.Serial))
            .ToList());
    }

    private bool _mirrorAllRunning;

    /// <summary>
    /// Longest wait for one device to start streaming before the next launch in
    /// a "Mirror all" batch goes ahead anyway.
    /// </summary>
    private static readonly TimeSpan StartupOverlapCap = TimeSpan.FromSeconds(6);

    /// <summary>
    /// How long a mirror may sit with no video before it is restarted once
    /// automatically. Healthy starts reach video in 1-2 s; a stalled scrcpy
    /// never recovers on its own, and a restart clears it (which is what a user
    /// closing and re-opening the tile was doing by hand).
    /// </summary>
    private static readonly TimeSpan StallRetryAfter = TimeSpan.FromSeconds(12);

    private readonly HashSet<string> _stallRetried = new();

    /// <summary>Waits until a session is streaming, has died, or the cap expires.</summary>
    private static async Task WaitForStreamAsync(ScrcpyProcess? proc, TimeSpan cap)
    {
        if (proc is null) return;
        var deadline = DateTime.UtcNow + cap;
        while (DateTime.UtcNow < deadline)
        {
            if (!proc.IsRunning) return;
            if (proc.WindowHandle != IntPtr.Zero || proc.FirstFrameSeen) return;
            await Task.Delay(100);
        }
    }

    /// <summary>
    /// Restarts a mirror that never produced video. One retry per tile — if the
    /// second attempt also stalls, the tile's own timeout message explains it.
    /// </summary>
    private async Task MonitorMirrorStartupAsync(string serial, ScrcpyProcess proc)
    {
        await Task.Delay(StallRetryAfter);

        if (!_tiles.TryGetValue(serial, out var tile)) return;          // tile closed
        if (!ReferenceEquals(App.MainVm.TryGetProcess(serial), proc)) return; // already replaced
        if (proc.WindowHandle != IntPtr.Zero) return;                  // streaming fine
        if (!proc.IsRunning) return;                                   // died; exit path reports it
        if (!_stallRetried.Add(serial)) return;                        // already retried once

        var name = App.MainVm.DisplayNameFor(serial);
        Log.Warning("Mirror produced no video within {Seconds}s — restarting {Serial}",
            StallRetryAfter.TotalSeconds, serial);
        SetStatus($"{name} didn't start streaming — retrying…", StatusLevel.Warn);

        try
        {
            tile.ShowPlaceholder($"No video yet — restarting {name}…", warn: true);
            tile.Detach();
            tile.Attach(App.MainVm.RestartMirror(serial));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Auto-retry failed for {Serial}", serial);
            SetStatus($"Retry failed for {name}: {ex.Message}", StatusLevel.Error);
        }
    }

    private async void OnMirrorAllClick(object sender, RoutedEventArgs e)
    {
        var targets = App.MainVm.Devices
            .Where(d => d.State == DeviceState.Online && !_tiles.ContainsKey(d.Serial))
            .ToList();

        if (targets.Count == 0)
        {
            SetStatus(_tiles.Count > 0
                    ? "Every online device is already mirroring"
                    : "No online devices to mirror",
                StatusLevel.Warn);
            return;
        }

        await StartMirrorBatchAsync(targets);
    }

    /// <summary>
    /// Starts several mirrors one at a time. Shared by "Mirror all online" and
    /// a multi-device "Add Selected" — both need the same pacing, because two
    /// scrcpy clients negotiating their adb tunnels at once race each other:
    /// one reports "Connection refused" and the other can hang with no video.
    /// </summary>
    /// <returns>
    /// False when the batch was declined because one is already running — the
    /// caller must not then report success, which is how applying a preset
    /// mid-batch used to say "Applied" while starting nothing.
    /// </returns>
    private async Task<bool> StartMirrorBatchAsync(List<AndroidDevice> targets)
    {
        if (targets.Count == 0) return true;   // nothing to do is not a failure
        if (_mirrorAllRunning) return false;

        _mirrorAllRunning = true;
        MirrorSelectedBtn.IsEnabled = false;
        try
        {
            for (var i = 0; i < targets.Count; i++)
            {
                var d = targets[i];
                SetStatus(
                    $"Starting {App.MainVm.DisplayNameFor(d)} ({i + 1}/{targets.Count})… " +
                    "tiles turn live as each device streams its first frame.");

                StartMirrorFor(d);

                // Let the new tile lay out (which creates its native host) and
                // repaint before launching the next scrcpy. Without this the
                // whole batch starts inside one blocked UI frame: nothing is
                // drawn until the last launch returns, and the windows can
                // arrive before there is anything to embed them into.
                await Dispatcher.Yield(DispatcherPriority.Background);

                // Then wait for this device to actually start streaming before
                // launching the next one. Two scrcpy clients setting up their
                // adb tunnels at the same moment race each other — one reports
                // "Connection refused" and the other can hang forever with no
                // video, which is the "device UI never shows" symptom. Starting
                // them one at a time removes the overlap; the cap keeps a slow
                // device from holding up the rest of the batch.
                if (i < targets.Count - 1)
                    await WaitForStreamAsync(App.MainVm.TryGetProcess(d.Serial), StartupOverlapCap);
            }

            SetStatus(StatusLabels.Mirroring(_tiles.Count));
            return true;
        }
        finally
        {
            _mirrorAllRunning = false;
            MirrorSelectedBtn.IsEnabled = true;
        }
    }

    private void OnStopAllClick(object sender, RoutedEventArgs e)
    {
        // One prompt for the whole batch rather than one per recording tile.
        var recording = _tiles.Values
            .Where(t => t.IsRecording)
            .Select(t => App.MainVm.DisplayNameFor(t.Serial))
            .ToList();
        if (!ConfirmStopRecordings(recording)) return;

        foreach (var serial in _tiles.Keys.ToList())
            RemoveTile(serial);
    }

    // ----- Whole-grid recording (every device in one video) -----

    private PageRecorder? _pageRecorder;
    private DispatcherTimer? _pageRecTicker;
    private bool _pageRecBusy;
    private string? _lastPageRecording;

    private async void OnRecordPageClick(object sender, RoutedEventArgs e)
    {
        if (_pageRecBusy) return;
        _pageRecBusy = true;
        RecordPageBtn.IsEnabled = false;
        FsRecordBtn.IsEnabled = false;
        try
        {
            if (_pageRecorder is null) await StartPageRecordingAsync();
            else                       await StopPageRecordingAsync();
        }
        finally
        {
            _pageRecBusy = false;
            RecordPageBtn.IsEnabled = true;
            FsRecordBtn.IsEnabled = true;
        }
    }

    private async Task StartPageRecordingAsync()
    {
        if (!PageRecorder.IsSupported)
        {
            SetStatus("Recording needs Windows 10 version 1903 or newer.",
                StatusLevel.Error);
            return;
        }
        if (_tiles.Count == 0)
        {
            SetStatus("Start mirroring at least one device before recording.",
                StatusLevel.Warn);
            return;
        }

        var target = CaptureTarget();
        if (!TryMeasureCapture(target, out var crop))
        {
            SetStatus("The mirror area is too small to record.", StatusLevel.Warn);
            return;
        }

        // Narration is arranged before the encoder exists, because the audio
        // track has to be declared alongside the video one. A microphone that
        // cannot be opened is reported and then stepped over — a screen
        // recording is still worth having without a voice on it.
        VoiceCapture? voice = null;
        if (App.MainVm.Settings.Recording.VoiceOver)
        {
            var (capture, error) = await VoiceCapture.TryStartAsync();
            voice = capture;
            if (capture is null)
                SetStatus($"Recording without narration — {error}.", StatusLevel.Warn);
        }

        var path = App.MainVm.BuildPageRecordingPath();
        var recorder = new PageRecorder(path, crop.Width, crop.Height, voice: voice);
        recorder.Failed += message => Dispatcher.BeginInvoke(new Action(async () =>
        {
            SetStatus("Recording stopped: " + message, StatusLevel.Error);
            await StopPageRecordingAsync();
        }));

        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            await recorder.StartAsync(hwnd, crop.X, crop.Y);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to start page recording");
            SetStatus("Could not start recording: " + ex.Message, StatusLevel.Error);
            await recorder.DisposeAsync();
            return;
        }

        _pageRecorder = recorder;

        // Keeps the elapsed readout live and re-measures the crop, so adding or
        // removing tiles mid-recording doesn't drift the framing.
        _pageRecTicker = new DispatcherTimer(TimeSpan.FromMilliseconds(250),
            DispatcherPriority.Background, OnPageRecTick, Dispatcher);
        _pageRecTicker.Start();

        UpdatePageRecordingChrome();
        SetStatus(recorder.HasVoice
            ? $"Recording {StatusLabels.Devices(_tiles.Count)} to one video, with narration…"
            : $"Recording {StatusLabels.Devices(_tiles.Count)} to one video…");
    }

    private async Task StopPageRecordingAsync()
    {
        var recorder = _pageRecorder;
        if (recorder is null) return;
        _pageRecorder = null;

        _pageRecTicker?.Stop();
        _pageRecTicker = null;

        UpdatePageRecordingChrome();
        SetStatus("Finishing recording…");

        string? saved = null;
        try
        {
            saved = await recorder.StopAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to stop page recording");
        }

        if (saved is null)
        {
            SetStatus("Recording failed — nothing was saved. See the log for details.",
                StatusLevel.Error);
            return;
        }

        _lastPageRecording = saved;
        RenameLastPageRecordingMenu.IsEnabled = true;

        NotifyFileSaved("Saved " + Path.GetFileName(saved), saved);
    }

    // ----- Narration --------------------------------------------------------

    /// <summary>
    /// Arms the microphone for the next combined recording, or mutes the one
    /// already running.
    ///
    /// Two jobs, because the answer to "record my voice" genuinely differs
    /// either side of the record button. An MP4's audio track has to be
    /// declared before the first frame is written, so a recording that started
    /// silent cannot grow one — but one that started with narration can be
    /// silenced, and muting leaves the silence in place rather than cutting the
    /// track short, which is what keeps it in step with the picture.
    /// </summary>
    private void OnVoiceClick(object sender, RoutedEventArgs e)
    {
        var recorder = _pageRecorder;

        if (recorder is not null)
        {
            if (!recorder.HasVoice)
            {
                SetStatus(
                    "This recording was started without narration — the audio track "
                    + "has to exist from the first frame. Turn voice on before recording.",
                    StatusLevel.Warn);
                return;
            }

            recorder.IsVoiceMuted = !recorder.IsVoiceMuted;
            SetStatus(recorder.IsVoiceMuted
                ? "Microphone muted — the recording keeps running."
                : "Microphone live again.");
        }
        else
        {
            var on = !App.MainVm.Settings.Recording.VoiceOver;
            App.MainVm.Settings.Recording.VoiceOver = on;
            App.MainVm.SaveSettings(App.MainVm.Settings);
            SetStatus(on
                ? "Your voice will be recorded with the next combined recording."
                : "Combined recordings will be silent.");
        }

        UpdateVoiceChrome();
    }

    /// <summary>
    /// Reflects narration state on both voice buttons — the toolbar's and the
    /// fullscreen bar's, which are the same control drawn in the two places the
    /// user can be standing.
    /// </summary>
    private void UpdateVoiceChrome()
    {
        var recorder = _pageRecorder;

        // Live is "a microphone is being recorded right now"; armed is "it will
        // be, next time". They read differently and must look different, or a
        // muted recording is indistinguishable from a narrated one.
        var live = recorder is { HasVoice: true, IsVoiceMuted: false };
        var armed = recorder is null && App.MainVm.Settings.Recording.VoiceOver;

        var glyph = (string)FindResource(live || armed ? "IconMic" : "IconMicOff");

        var (name, tip) = recorder switch
        {
            { HasVoice: true, IsVoiceMuted: true } =>
                ("Unmute the microphone", "Unmute the microphone — the recording keeps running"),
            { HasVoice: true } =>
                ("Mute the microphone", "Mute the microphone — the recording keeps running"),
            not null =>
                ("Voice narration is unavailable for this recording",
                 "This recording was started without narration — turn voice on before recording"),
            _ when armed =>
                ("Do not record my voice", "Your voice will be recorded with the next combined recording"),
            _ =>
                ("Record my voice with the video", "Record my voice with the video"),
        };

        VoicePageIcon.Text = glyph;
        VoicePageIcon.Foreground = (Brush)FindResource(live || armed ? "TextAccent" : "TextTertiary");
        VoicePageBtn.ToolTip = tip;
        VoicePageBtn.IsEnabled = recorder is not { HasVoice: false };
        AutomationProperties.SetName(VoicePageBtn, name);

        FsVoiceIcon.Text = glyph;
        FsVoiceIcon.Foreground = (Brush)FindResource(
            live || armed ? "InvariantRecordPulse" : "InvariantTextSecondary");
        FsVoiceBtn.ToolTip = tip;
        FsVoiceBtn.IsEnabled = VoicePageBtn.IsEnabled;
        AutomationProperties.SetName(FsVoiceBtn, name);
    }

    private void OnPausePageClick(object sender, RoutedEventArgs e)
    {
        var recorder = _pageRecorder;
        if (recorder is null) return;

        if (recorder.IsPaused)
        {
            if (recorder.Resume())
                SetStatus($"Recording resumed at {Format(recorder.RecordedDuration)}.");
        }
        else if (recorder.Pause())
        {
            SetStatus(
                $"Recording paused at {Format(recorder.RecordedDuration)} — " +
                "paused time is left out of the video.",
                StatusLevel.Warn);
        }

        UpdatePageRecordingChrome();
    }

    /// <summary>Reflects recorder state on the record/pause buttons.</summary>
    private void UpdatePageRecordingChrome()
    {
        var recorder = _pageRecorder;
        var active = recorder is not null;
        var paused = recorder?.IsPaused == true;

        RecordPageLabel.Text = active ? "Stop recording" : "Record all";
        RecordPageIcon.Text = (string)FindResource(active ? "IconStop" : "IconRecord");
        RecordPageIcon.Foreground = (Brush)FindResource(active ? "Fg" : "Danger");

        // Quiet at rest, loud while running. The label is only drawn once
        // there is something to stop; before that the toolbar would be
        // carrying a word for a state nobody is in.
        RecordPageLabel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

        // An icon-only button still has to have a name, or it is a nameless
        // control to everyone not looking at it.
        AutomationProperties.SetName(RecordPageBtn, RecordPageLabel.Text);

        RecordPageTimer.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        RecordPageTimer.Foreground = (Brush)FindResource(paused ? "Fg2" : "Danger");
        if (!active) RecordPageTimer.Text = "00:00";

        PausePageBtn.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        PausePageIcon.Text = (string)FindResource(paused ? "IconPlay" : "IconPause");
        PausePageLabel.Text = paused ? "Resume" : "Pause";

        AutomationProperties.SetName(PausePageBtn, PausePageLabel.Text);
        PausePageBtn.ToolTip = paused
            ? "Resume the combined recording"
            : "Pause the combined recording — the paused time is left out of the video";

        // The fullscreen bar mirrors the same state: in fullscreen it is the
        // only one of the two the user can actually see.
        FsRecordIcon.Text = RecordPageIcon.Text;
        FsRecordIcon.Foreground = RecordPageIcon.Foreground;
        FsRecordBtn.ToolTip = active
            ? "Stop the combined recording (Ctrl+Shift+R)"
            : "Record every mirrored device into one video (Ctrl+Shift+R)";

        FsPauseBtn.Visibility = PausePageBtn.Visibility;
        FsPauseIcon.Text = PausePageIcon.Text;
        FsPauseBtn.ToolTip = paused ? "Resume the combined recording" : "Pause the combined recording";

        FsRecordTimer.Visibility = RecordPageTimer.Visibility;
        FsRecordTimer.Foreground = RecordPageTimer.Foreground;
        FsRecordTimer.Text = RecordPageTimer.Text;

        // Starting or stopping a recording changes what the voice button does
        // — arm/disarm before one, mute/unmute during it.
        UpdateVoiceChrome();
    }

    private static string Format(TimeSpan t)
        => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");

    private void OnPageRecTick(object? sender, EventArgs e)
    {
        var recorder = _pageRecorder;
        if (recorder is null) return;

        // Shows encoded length, so it holds still while paused.
        RecordPageTimer.Text = Format(recorder.RecordedDuration);
        FsRecordTimer.Text = RecordPageTimer.Text;
        if (recorder.IsPaused) return;

        // Only the origin can follow the layout: the encoder's frame size is
        // fixed for the life of the file.
        if (TryMeasureCapture(CaptureTarget(), out var crop))
            recorder.UpdateCropOrigin(crop.X, crop.Y);
    }

    private void OnRenameLastPageRecording(object sender, RoutedEventArgs e)
    {
        var path = _lastPageRecording;
        if (path is null || !File.Exists(path))
        {
            SetStatus("No combined recording to rename yet.", StatusLevel.Warn);
            RenameLastPageRecordingMenu.IsEnabled = false;
            return;
        }

        var dir = Path.GetDirectoryName(path)!;
        var ext = Path.GetExtension(path);
        var dlg = new RenameRecordingDialog(Path.GetFileNameWithoutExtension(path), 1)
        {
            Owner = this,
        };
        if (dlg.ShowDialog() != true) return;

        var target = Path.Combine(dir, dlg.NewBaseName + ext);
        if (string.Equals(target, path, StringComparison.OrdinalIgnoreCase)) return;

        try
        {
            if (File.Exists(target))
                throw new IOException($"Target already exists: {Path.GetFileName(target)}");

            File.Move(path, target);
            _lastPageRecording = target;
            NotifyFileSaved("Renamed to " + Path.GetFileName(target), target);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Rename failed:\n\n" + ex.Message,
                "MirrorHub", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnOpenPageRecordingsFolder(object sender, RoutedEventArgs e)
        => RevealInExplorer(_lastPageRecording ?? App.MainVm.BuildPageRecordingPath());

    /// <summary>The element whose pixels go into a whole-grid recording.</summary>
    private FrameworkElement CaptureTarget()
    {
        if (_fullscreenTile is not null) return FullscreenHost;
        return App.MainVm.Settings.Ui.ViewMode == ViewMode.Grid
            ? MirrorScroll
            : (FrameworkElement)MirrorTabs;
    }

    /// <summary>
    /// Measures <paramref name="target"/> in physical pixels relative to the
    /// window's captured surface. Both corners go through PointToScreen so the
    /// result is already DPI-correct on scaled displays.
    /// </summary>
    private bool TryMeasureCapture(FrameworkElement target, out (int X, int Y, int Width, int Height) crop)
    {
        crop = default;
        if (target.ActualWidth < 1 || target.ActualHeight < 1) return false;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return false;

        // Prefer the DWM visible bounds: that is the origin of the captured
        // frames. GetWindowRect would include the invisible resize border and
        // offset the crop by ~8 px.
        if (!Dwm.TryGetVisibleBounds(hwnd, out var wr)
            && !User32.GetWindowRect(hwnd, out wr)) return false;

        try
        {
            var topLeft = target.PointToScreen(new System.Windows.Point(0, 0));
            var bottomRight = target.PointToScreen(
                new System.Windows.Point(target.ActualWidth, target.ActualHeight));

            var w = (int)Math.Round(bottomRight.X - topLeft.X);
            var h = (int)Math.Round(bottomRight.Y - topLeft.Y);
            if (w < 64 || h < 64) return false;

            crop = ((int)Math.Round(topLeft.X) - wr.Left,
                    (int)Math.Round(topLeft.Y) - wr.Top,
                    w, h);
            return true;
        }
        catch
        {
            // PointToScreen throws while the window has no presentation source.
            return false;
        }
    }

    private void StartMirrorFor(AndroidDevice? d)
    {
        if (!App.MainVm.ScrcpyAvailable)
        {
            SetStatus("scrcpy.exe not found — run setup-scrcpy.ps1",
                StatusLevel.Error);
            return;
        }
        if (d is null)
        {
            SetStatus("Select a device first", StatusLevel.Warn);
            return;
        }
        if (d.State != DeviceState.Online)
        {
            SetStatus($"{d.Serial} is {d.State}", StatusLevel.Warn);
            return;
        }
        if (_tiles.ContainsKey(d.Serial)) return;

        var tile = new MirrorTile(d.Serial, App.MainVm.DisplayNameFor(d));
        tile.CloseRequested += OnTileCloseRequested;
        tile.RetryRequested += OnTileRetryRequested;
        tile.FullscreenToggleRequested += ToggleFullscreen;
        tile.TileReorderRequested += ReorderTiles;
        _tiles[d.Serial] = tile;
        _stage.Add(d.Serial);
        AddTileToActiveContainer(d, tile);
        RelayoutGrid();
        UpdateChrome();

        try
        {
            var proc = App.MainVm.StartMirror(d.Serial);
            tile.Attach(proc);
            SetStatus(StatusLabels.Mirroring(_tiles.Count));

            // Watch this start: a scrcpy that never delivers video is restarted
            // once instead of leaving the tile blank.
            _ = MonitorMirrorStartupAsync(d.Serial, proc);
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, StatusLevel.Error);
            RemoveTile(d.Serial);
        }
    }

    /// <summary>
    /// A failed tile asked to try again.
    ///
    /// The tile stays where it is and keeps its place in the grid; only the
    /// process is replaced. Tearing the tile down and building a new one would
    /// reorder the grid under the user at the exact moment they are trying to
    /// recover one device.
    /// </summary>
    private void OnTileRetryRequested(MirrorTile tile)
    {
        var device = App.MainVm.Devices.FirstOrDefault(d => d.Serial == tile.Serial);

        if (device is null)
        {
            SetStatus($"{App.MainVm.DisplayNameFor(tile.Serial)} is no longer connected.",
                      StatusLevel.Warn);
            return;
        }

        try
        {
            var proc = App.MainVm.StartMirror(device.Serial);
            tile.Attach(proc);
            SetStatus($"Restarting {App.MainVm.DisplayNameFor(device)}…");
            _ = MonitorMirrorStartupAsync(device.Serial, proc);
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, StatusLevel.Error);
        }
    }

    /// <summary>
    /// A tile asked to go away. A user closing a tile that is still recording
    /// gets one chance to change their mind; scrcpy exiting on its own does not
    /// warrant a prompt (the recording is finalised either way).
    /// </summary>
    private void OnTileCloseRequested(MirrorTile tile, TileCloseReason reason)
    {
        // Every close is the user's now; see TileCloseReason.
        if (tile.IsRecording
            && !ConfirmStopRecordings(new[] { App.MainVm.DisplayNameFor(tile.Serial) }))
            return;

        RemoveTile(tile.Serial);
    }

    /// <summary>
    /// Asks before ending live recordings. Returning false means the caller
    /// must leave the tiles alone.
    /// </summary>
    private bool ConfirmStopRecordings(IReadOnlyList<string> deviceNames)
    {
        if (deviceNames.Count == 0) return true;

        var subject = deviceNames.Count == 1
            ? $"{deviceNames[0]} is still recording."
            : $"{deviceNames.Count} devices are still recording:\n  " +
              string.Join("\n  ", deviceNames);

        return MessageBox.Show(this,
            $"{subject}\n\nStop and save the recording?",
            "MirrorHub", MessageBoxButton.OKCancel, MessageBoxImage.Warning)
            == MessageBoxResult.OK;
    }

    private void RemoveTile(string serial)
    {
        if (!_tiles.Remove(serial, out var tile)) return;
        // A later manual start is a fresh attempt and gets its own auto-retry.
        _stallRetried.Remove(serial);
        if (ReferenceEquals(tile, _fullscreenTile)) ExitFullscreen();

        // The headless recorder is a separate scrcpy process from the mirror,
        // so tearing the tile down does not stop it. Without this it kept
        // writing an MP4 that the user could no longer see, time or name.
        var recordingTask = tile.IsRecording ? FinishTileRecordingAsync(tile, serial) : null;

        // Where focus should land once this tile is gone.
        //
        // WPF's answer is nowhere: close a tile from the keyboard and the
        // focus ring simply disappears, so the next Tab starts again from the
        // top of the window and a screen reader announces nothing. Worked out
        // before the tile is detached, because afterwards its position is not
        // recoverable.
        var hadFocus = tile.IsKeyboardFocusWithin;
        var removedAt = MirrorGrid.Items.IndexOf(tile);

        tile.Detach();
        RemoveTileFromContainers(tile);
        App.MainVm.StopMirror(serial);

        // Focus does not evaporate with the device that had it; StageLayout
        // moves it to the neighbour, and ends focus mode only when there is
        // nothing left to focus.
        var wasFocusMode = _stage.IsFocusMode;
        _stage.Remove(serial);
        if (wasFocusMode) ApplyStage();

        RelayoutGrid();
        UpdateChrome();

        RecoverFocusAfterTile(hadFocus, removedAt);

        // A recording still finishing writes the closing status itself, so
        // don't overwrite it with the tile count.
        if (recordingTask is null)
            SetStatus(_tiles.Count == 0 ? "Ready" : StatusLabels.Mirroring(_tiles.Count));
    }

    /// <summary>
    /// Finalises the recording a removed tile owned, and reports where it
    /// landed — the tile that would normally have shown that is already gone.
    /// </summary>
    private async Task FinishTileRecordingAsync(MirrorTile tile, string serial)
    {
        var name = App.MainVm.DisplayNameFor(serial);
        SetStatus($"Finishing recording for {name}…");

        IReadOnlyList<string> files;
        try
        {
            files = await tile.FinishRecordingAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Finalising recording for {Serial} on tile close", serial);
            SetStatus($"Recording for {name} may be incomplete: {ex.Message}",
                StatusLevel.Error);
            return;
        }

        if (files.Count == 0)
        {
            SetStatus(_tiles.Count == 0 ? "Ready" : StatusLabels.Mirroring(_tiles.Count));
            return;
        }

        var extra = files.Count > 1 ? $" (+{files.Count - 1} more {(files.Count == 2 ? "segment" : "segments")})" : "";
        SetStatus($"Saved recording for {name}: {Path.GetFileName(files[0])}{extra}");
    }

    // ---- View mode plumbing ----

    private void AddTileToActiveContainer(AndroidDevice d, MirrorTile tile)
    {
        var order = App.MainVm.Settings.Ui.TileOrder;
        var preferredIndex = order.IndexOf(d.Serial);

        if (App.MainVm.Settings.Ui.ViewMode == ViewMode.Tabs)
        {
            var item = new TabItem
            {
                Header = App.MainVm.DisplayNameFor(d),
                Content = tile,
                Tag = tile.Serial,
            };
            var idx = ResolveInsertIndex(preferredIndex, order,
                i => (MirrorTabs.Items[i] as TabItem)?.Content is MirrorTile mt ? mt.Serial : null,
                MirrorTabs.Items.Count);
            MirrorTabs.Items.Insert(idx, item);
            MirrorTabs.SelectedItem = item;
        }
        else
        {
            var idx = ResolveInsertIndex(preferredIndex, order,
                i => MirrorGrid.Items[i] is MirrorTile mt ? mt.Serial : null,
                MirrorGrid.Items.Count);
            MirrorGrid.Items.Insert(idx, tile);
        }
    }

    /// <summary>
    /// Given a preferred index in the persisted <paramref name="order"/> list,
    /// return the actual insert position — i.e. the number of currently-open
    /// tiles whose serial appears before ours in the persisted order.
    /// </summary>
    private static int ResolveInsertIndex(int preferredIndex, List<string> order,
        Func<int, string?> serialAt, int total)
    {
        if (preferredIndex < 0) return total; // no preference → append
        var pos = 0;
        for (var i = 0; i < total; i++)
        {
            var s = serialAt(i);
            if (s is null) continue;
            var otherIdx = order.IndexOf(s);
            if (otherIdx >= 0 && otherIdx < preferredIndex) pos = i + 1;
        }
        return pos;
    }

    /// <summary>
    /// Puts focus somewhere sensible after a tile is removed.
    ///
    /// Only when the tile actually had it: stealing focus because a background
    /// device dropped off would yank the caret out of whatever the user was
    /// typing, which is a worse bug than the one being fixed.
    /// </summary>
    private void RecoverFocusAfterTile(bool hadFocus, int removedAt)
    {
        if (!FocusRecovery.ShouldRecover(hadFocus)) return;

        var next = FocusRecovery.After(removedAt, MirrorGrid.Items.Count);

        if (next != FocusRecovery.Container
            && MirrorGrid.Items[next] is UIElement neighbour
            && neighbour.Focus())
            return;

        // Nothing left on the stage. The device list is where the user goes to
        // start another, so it is the honest place to land.
        DeviceList.Focus();
    }

    private void RemoveTileFromContainers(MirrorTile tile)
    {
        if (ReferenceEquals(FullscreenHost.Child, tile))
        {
            FullscreenHost.Child = null;
            FullscreenHost.Visibility = Visibility.Collapsed;
        }
        MirrorGrid.Items.Remove(tile);
        for (var i = MirrorTabs.Items.Count - 1; i >= 0; i--)
        {
            if (MirrorTabs.Items[i] is TabItem ti && ReferenceEquals(ti.Content, tile))
                MirrorTabs.Items.RemoveAt(i);
        }
    }

    private void OnViewModeChanged(object sender, RoutedEventArgs e)
    {
        if (!_viewInitDone) return;
        var mode = ViewTabsRadio.IsChecked == true ? ViewMode.Tabs : ViewMode.Grid;
        var s = App.MainVm.Settings;
        if (s.Ui.ViewMode == mode) return;
        s.Ui.ViewMode = mode;
        App.MainVm.SaveSettings(s);
        ApplyViewMode();
    }

    private void OnColumnsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_viewInitDone) return;
        if (ColumnsBox.SelectedItem is not ComboBoxItem cbi) return;
        var cols = int.TryParse(cbi.Tag?.ToString(), out var v) ? v : 0;
        var s = App.MainVm.Settings;
        if (s.Ui.GridColumns == cols) return;
        s.Ui.GridColumns = cols;
        App.MainVm.SaveSettings(s);
        RelayoutGrid();
    }

    private void SelectColumnsPreference(int cols)
    {
        for (var i = 0; i < ColumnsBox.Items.Count; i++)
        {
            if (ColumnsBox.Items[i] is ComboBoxItem cbi
                && int.TryParse(cbi.Tag?.ToString(), out var v)
                && v == cols)
            {
                ColumnsBox.SelectedIndex = i;
                return;
            }
        }
        ColumnsBox.SelectedIndex = 0;
    }

    /// <summary>
    /// Reflects the current view mode: flips the containers, migrates any
    /// tiles that are currently mounted, and shows/hides the columns picker.
    /// </summary>
    private void ApplyViewMode()
    {
        var mode = App.MainVm.Settings.Ui.ViewMode;
        var isGrid = mode == ViewMode.Grid;

        // Empty state is only for zero tiles — visibility handled in UpdateChrome
        if (_tiles.Count > 0)
        {
            MirrorScroll.Visibility = isGrid ? Visibility.Visible : Visibility.Collapsed;
            MirrorTabs.Visibility   = isGrid ? Visibility.Collapsed : Visibility.Visible;
        }

        ColumnsPickerPanel.Visibility = isGrid ? Visibility.Visible : Visibility.Collapsed;

        // Move any existing tiles across.
        if (isGrid)
        {
            for (var i = MirrorTabs.Items.Count - 1; i >= 0; i--)
            {
                if (MirrorTabs.Items[i] is TabItem ti && ti.Content is MirrorTile tile)
                {
                    ti.Content = null;
                    MirrorTabs.Items.RemoveAt(i);
                    MirrorGrid.Items.Add(tile);
                }
            }
            RelayoutGrid();
        }
        else
        {
            for (var i = MirrorGrid.Items.Count - 1; i >= 0; i--)
            {
                if (MirrorGrid.Items[i] is MirrorTile tile)
                {
                    MirrorGrid.Items.RemoveAt(i);
                    MirrorTabs.Items.Insert(0, new TabItem
                    {
                        // The tile's own header, not the raw serial: switching
                        // Grid → Tabs used to throw away every device alias.
                        Header = tile.Title,
                        Content = tile,
                        Tag = tile.Serial,
                    });
                }
            }
            if (MirrorTabs.Items.Count > 0) MirrorTabs.SelectedIndex = 0;
        }
    }

    /// <summary>
    /// How serious a status message is. An explicit level rather than the
    /// colour brush it used to take: severity was previously inferred by
    /// reference-comparing the brush against FindResource("StatusDangerFg"), which only
    /// worked while every caller resolved it inline, and would have started
    /// silently mis-classifying the moment one cached a brush across a theme
    /// switch.
    /// </summary>
    private enum StatusLevel { Info, Warn, Error }

    private void SetStatus(string text, StatusLevel level = StatusLevel.Info)
    {
        StatusText.Text = text;
        StatusText.Foreground = (Brush)FindResource(level switch
        {
            StatusLevel.Error => "Danger",
            StatusLevel.Warn => "Warn",
            _ => "Fg2",
        });

        // A new message means whatever file the last one pointed at is no
        // longer what the line is about.
        HideRevealButton();

        // Anything said in red or amber is worth keeping: the next routine
        // message ("Mirroring 3 device(s)") would otherwise wipe it out before
        // the user had a chance to read it.
        if (level != StatusLevel.Info) RecordIssue(text, level);
    }

    // ----- Recent issues -----

    private readonly ObservableCollection<IssueEntry> _issues = new();

    /// <summary>How many issues to keep. Older ones are dropped.</summary>
    private const int MaxIssues = 50;

    private void RecordIssue(string message, StatusLevel level)
    {
        // The status line repeats itself while a device retries; collapsing
        // consecutive duplicates keeps the list readable.
        if (_issues.Count > 0 && _issues[0].Message == message) return;

        // The level is stored, not a resolved brush: entries outlive a theme
        // switch, and a dark-palette amber against the light popup measures
        // 1.9:1 — unreadable. The template picks the colour at render time.
        _issues.Insert(0, new IssueEntry(
            DateTime.Now.ToString("HH:mm:ss"),
            message,
            level == StatusLevel.Error ? "Error" : "Warn"));

        while (_issues.Count > MaxIssues) _issues.RemoveAt(_issues.Count - 1);

        IssueChipText.Text = StatusLabels.Issues(_issues.Count);
        IssueChip.Visibility = Visibility.Visible;
    }

    /// <summary>A mirrored device as the status-rail popover lists it.</summary>
    private sealed record MirroringRow(string Serial, string Title, string Subtitle);

    /// <summary>
    /// Opens the mirroring popover.
    ///
    /// The count used to be a label. It is the obvious place to ask "stop that
    /// one", and in fullscreen — where the sidebar and the toolbar are hidden —
    /// it is very nearly the only place left to ask it.
    /// </summary>
    private void OnMirrorChipClick(object sender, MouseButtonEventArgs e)
    {
        if (_tiles.Count == 0) return;

        MirroringList.ItemsSource = _tiles
            .OrderBy(kv => App.MainVm.DisplayNameFor(kv.Key), StringComparer.CurrentCultureIgnoreCase)
            .Select(kv => new MirroringRow(
                kv.Key,
                App.MainVm.DisplayNameFor(kv.Key),
                kv.Value.IsRecording ? kv.Key + " · recording" : kv.Key))
            .ToList();

        // The scope is in the label, before the click.
        StopAllFromChip.Content = StatusLabels.StopAll(_tiles.Count);

        MirrorPopup.IsOpen = true;
    }

    private void OnStopOneFromChip(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string serial) return;
        if (!_tiles.TryGetValue(serial, out var tile)) return;

        // Through the same path as the tile's own close button, so a recording
        // still gets its confirmation.
        OnTileCloseRequested(tile, TileCloseReason.UserRequested);

        if (_tiles.Count == 0) MirrorPopup.IsOpen = false;
        else OnMirrorChipClick(sender, null!);
    }

    private void OnStopAllFromChip(object sender, RoutedEventArgs e)
    {
        MirrorPopup.IsOpen = false;
        OnStopAllClick(sender, e);
    }

    // ----- Rail (app scope) -----

    private void OnRailWorkspace(object sender, RoutedEventArgs e)
    {
        // Already here. Selecting the current destination is a no-op rather
        // than a reload, but it still has to feel like a press.
        RailWorkspace.IsSelected = true;
        RailRecordings.IsSelected = false;
    }

    private void OnRailRecordings(object sender, RoutedEventArgs e)
    {
        // Recordings becomes a real destination in T29. Until then the rail
        // opens the existing gallery, so the entry point moves to where it
        // belongs without the capability changing underneath anyone.
        OnRecordingsGalleryClick(sender, e);
    }

    private void OnRailSettings(object sender, RoutedEventArgs e) => OnSettingsClick(sender, e);

    private void OnRailHelp(object sender, RoutedEventArgs e) => ShowWelcomeWizard();


    private void OnIssueChipClick(object sender, MouseButtonEventArgs e)
    {
        IssueList.ItemsSource = _issues;
        IssuePopup.IsOpen = !IssuePopup.IsOpen;
    }

    private void OnClearIssuesClick(object sender, RoutedEventArgs e)
    {
        _issues.Clear();
        IssueChip.Visibility = Visibility.Collapsed;
        IssuePopup.IsOpen = false;
    }

    // ----- "Show in folder" -----

    /// <summary>
    /// Reports a file MirrorHub just wrote, offering to reveal it instead of
    /// opening an Explorer window unprompted. Four devices screenshotted at
    /// once used to mean four windows taking focus off the mirrors.
    /// </summary>
    public void NotifyFileSaved(string message, string path)
    {
        SetStatus(message);
        RevealFileBtn.Tag = path;
        RevealFileBtn.Visibility = Visibility.Visible;

        // Both, deliberately. The toast is a receipt and it expires; the status
        // rail keeps the action, so missing a four-second window does not mean
        // hunting through a file manager for the thing you just made.
        ShowToast(new Toast(
            ToastKind.Success,
            message,
            System.IO.Path.GetFileName(path),
            "Show in folder",
            () => RevealInExplorer(path))
        {
            // Four devices screenshotted at once is one event, not four
            // notifications shoving each other off the screen.
            CoalesceKey = "file:" + System.IO.Path.GetDirectoryName(path),
            CountedTitleFormat = "{0} files saved",
        });
    }

    /// <summary>Reports a failure that was previously swallowed in silence.</summary>
    public void NotifyFailure(string message)
    {
        SetStatus(message, StatusLevel.Error);

        // Sticky: an error is the notification a user most needs to read and
        // most easily misses. It is in the issue log too, timestamped.
        ShowToast(new Toast(ToastKind.Error, message));
    }

    /// <summary>Posts a notification. Safe to call from any thread.</summary>
    public void ShowToast(Toast toast) => Toasts.Show(toast);

    private void HideRevealButton()
    {
        RevealFileBtn.Visibility = Visibility.Collapsed;
        RevealFileBtn.Tag = null;
    }

    private void OnRevealFileClick(object sender, RoutedEventArgs e)
    {
        if (RevealFileBtn.Tag is not string path) return;
        RevealInExplorer(path);
    }

    /// <summary>Selects a file in Explorer, or opens its folder if it is gone.</summary>
    internal static void RevealInExplorer(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
                {
                    UseShellExecute = true,
                });
                return;
            }

            var dir = Path.GetDirectoryName(path);
            if (dir is null) return;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not reveal {Path}", path);
        }
    }

    private void UpdateChrome()
    {
        var all = App.MainVm.Devices;
        var unauthorized = all.Count(d => d.State == DeviceState.Unauthorized);

        DeviceCountText.Text = StatusLabels.DeviceChip(all.Count, unauthorized);
        System.Windows.Automation.AutomationProperties.SetName(
            DeviceCountChip, StatusLabels.Devices(all.Count));
        DeviceCountChip.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // The filter earns its place only once the list is long enough to need
        // it. Below that it is a box asking to be ignored.
        var filtering = !string.IsNullOrWhiteSpace(FilterBox.Text);
        FilterRow.Visibility = all.Count >= 6 || filtering
            ? Visibility.Visible
            : Visibility.Collapsed;

        var shown = _deviceView?.Cast<object>().Count() ?? all.Count;
        var nothingToShow = shown == 0;

        FleetEmptyState.Visibility = nothingToShow ? Visibility.Visible : Visibility.Collapsed;
        DeviceList.Visibility = nothingToShow ? Visibility.Collapsed : Visibility.Visible;

        if (nothingToShow)
        {
            // Two different empty states. "Nothing matched" and "nothing is
            // plugged in" call for different next steps.
            if (filtering)
            {
                FleetEmptyTitle.Text = $"No devices match \"{FilterBox.Text.Trim()}\"";
                FleetEmptyBody.Text = "Clear the filter to see every device again.";
                FleetEmptyAction.Content = "Clear filter";
            }
            else
            {
                FleetEmptyTitle.Text = "No devices found";
                FleetEmptyBody.Text =
                    "Plug in an Android device with USB debugging enabled, or connect one over Wi-Fi.";
                FleetEmptyAction.Content = "Refresh";
            }
        }
        UpdateSelectionBar();
        ActiveCountText.Text = StatusLabels.Active(_tiles.Count);

        // Status-bar mirror chip: only visible when at least one mirror is running
        if (_tiles.Count > 0)
        {
            MirrorChipText.Text = StatusLabels.Mirroring(_tiles.Count);
            MirrorChip.Visibility = Visibility.Visible;
        }
        else
        {
            MirrorChip.Visibility = Visibility.Collapsed;
            MirrorPopup.IsOpen = false;
        }


        var hasTiles = _tiles.Count > 0;
        var isGrid = App.MainVm.Settings.Ui.ViewMode == ViewMode.Grid;
        var fs = _fullscreenTile is not null;
        SetViewVisibility(EmptyState,   !hasTiles);
        SetViewVisibility(MirrorScroll,  hasTiles && isGrid && !fs);
        SetViewVisibility(MirrorTabs,    hasTiles && !isGrid && !fs);
    }

    /// <summary>Toggle visibility with a subtle opacity crossfade on show.</summary>
    private static void SetViewVisibility(System.Windows.UIElement element, bool visible)
    {
        if (visible)
        {
            if (element.Visibility == Visibility.Visible) return;
            element.Opacity = 0;
            element.Visibility = Visibility.Visible;

            // Through Motion: with animations off this must still end at
            // opacity 1, or switching view would reveal an invisible view.
            Motion.Animate(element, System.Windows.UIElement.OpacityProperty, 0, 1,
                Motion.Fast,
                new System.Windows.Media.Animation.CubicEase
                {
                    EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut,
                });
        }
        else
        {
            element.BeginAnimation(System.Windows.UIElement.OpacityProperty, null);
            element.Opacity = 1;
            element.Visibility = Visibility.Collapsed;
        }
    }


    private void RelayoutGrid()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            var panel = FindItemsPanel(MirrorGrid);
            if (panel is null) return;

            var pref = App.MainVm.Settings.Ui.GridColumns;
            // The user's preference still wins, but the cap applies to both.
            // Six tiles across 880px is 140px each, which is a thumbnail of a
            // phone rather than a view of one.
            var wanted = pref > 0
                ? Math.Max(1, Math.Min(pref, Math.Max(1, _tiles.Count)))
                : ComputeColumns(_tiles.Count, MirrorScroll.ActualWidth);

            panel.Columns = Math.Min(wanted, Breakpoints.Columns(_layout, _tiles.Count));
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Pick a column count so each tile keeps a usable width. Below this the
    /// tile switches to its compact toolbar (see MirrorTile.NavRowMinWidth),
    /// which is a fallback rather than something auto-layout should aim for.
    /// </summary>
    private static int ComputeColumns(int tileCount, double availableWidth)
    {
        if (tileCount <= 1) return 1;

        const double MinTile = 320;
        var byWidth = Math.Max(1, (int)Math.Floor(availableWidth / MinTile));
        var byCount = tileCount switch
        {
            <= 2 => 2,
            <= 4 => 2,
            <= 9 => 3,
            _    => 4,
        };
        return Math.Max(1, Math.Min(byWidth, byCount));
    }

    private static UniformGrid? FindItemsPanel(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UniformGrid ug) return ug;
            var found = FindItemsPanel(child);
            if (found is not null) return found;
        }
        return null;
    }
}