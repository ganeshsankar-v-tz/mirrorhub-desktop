using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.Input;
using MirrorHub.Streaming.Frames;
using MirrorHub.Core.Input;
using MirrorHub.Core.Models;
using MirrorHub.Core.Notifications;
using MirrorHub.Core.Adb;
using MirrorHub.UI.Avalonia.Controls;
using MirrorHub.UI.Avalonia.Input;
using MirrorHub.UI.Avalonia.ViewModels;
using ICommand = System.Windows.Input.ICommand;

namespace MirrorHub.UI.Avalonia.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    /// <summary>
    /// Feeds the current size to the view model so the column count can follow
    /// the window.
    /// </summary>
    /// <remarks>
    /// Two widths, not one. The breakpoint is about the window — it decides how
    /// much the chrome folds — while the tile width depends on what is left
    /// after the device list, which is a different number. Using the window
    /// width for both would over-count columns by roughly one on every layout.
    /// </remarks>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        ReportSize();
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        ReportSize();

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        if (DataContext is MainViewModel vm)
        {
            // Built from the same map the shortcuts use, so the palette lists
            // exactly what the window can do — no more, and no less.
            vm.AttachPalette(CommandMap(vm));
            vm.Palette!.FocusRequested += () => this.FindControl<TextBox>("PaletteQueryBox")?.Focus();

            ShortcutBinder.Apply(this, CommandMap(vm));
        }

        if (!App.SettingsStore.Load().FirstRunCompleted) _ = ShowWelcomeAsync();
    }

    /// <summary>
    /// What each shortcut in the catalogue actually runs.
    /// </summary>
    /// <remarks>
    /// The catalogue names commands; this is where the names meet the window.
    /// Keeping the two apart is what lets the gestures — which differ per
    /// platform, and two of the three platforms cannot be tried from here — be
    /// tested without a window at all.
    /// </remarks>
    public Dictionary<string, ICommand> CommandMap(MainViewModel vm) => new()
    {
        [AppShortcuts.RefreshDevices] = vm.RefreshDevicesCommand,
        [AppShortcuts.ConnectWifi] = Run(() => OnConnectWifi(this, null!)),
        [AppShortcuts.PairWifi] = Run(() => OnPairWifi(this, null!)),
        [AppShortcuts.DeviceSettings] = Run(() => OnDeviceSettings(this, null!)),

        // Focus rather than a mode: the filter is a text box that is always
        // there, and the shortcut is how you reach it without the mouse.
        [AppShortcuts.FilterDevices] = Run(FocusDeviceSearch),

        [AppShortcuts.MirrorSelected] = vm.MirrorSelectedCommand,
        [AppShortcuts.MirrorAllOnline] = vm.MirrorAllCommand,
        [AppShortcuts.StopAll] = vm.StopAllCommand,
        [AppShortcuts.BroadcastText] = Run(() => OnBroadcast(this, null!)),
        [AppShortcuts.RecordCombined] = vm.ToggleCombinedRecordingCommand,

        [AppShortcuts.ShowGrid] = vm.ShowGridCommand,
        [AppShortcuts.ShowTabs] = vm.ShowTabsCommand,

        // Which device, when the gesture names none: whichever is already on
        // the stage, else the selection, else the first — so the key does
        // something rather than nothing before anything has been picked.
        [AppShortcuts.ToggleFocus] =
            Run(() => vm.ToggleFocus(vm.FocusedTile ?? vm.SelectedTile ?? vm.Tiles.FirstOrDefault())),

        [AppShortcuts.ToggleFullscreen] =
            Run(() => vm.ToggleFullscreen(
                vm.FullscreenTile ?? vm.FocusedTile ?? vm.SelectedTile ?? vm.Tiles.FirstOrDefault())),

        [AppShortcuts.OpenGallery] = Run(() => OnRecordings(this, null!)),
        [AppShortcuts.Workspaces] = Run(() => OnPresets(this, null!)),
        [AppShortcuts.OpenSettings] = Run(() => OnSettings(this, null!)),

        // The palette lists itself, which is harmless — choosing it reopens an
        // already-open palette — and leaving it out would need a special case
        // in the one place whose whole point is not having any.
        [AppShortcuts.CommandPalette] = Run(() => vm.Palette?.Open()),

        [AppShortcuts.ShowWelcome] = Run(() => _ = ShowWelcomeAsync()),
    };

    /// <summary>
    /// The keys the palette owns while it is open.
    /// </summary>
    /// <remarks>
    /// Handled on the text box rather than the window, so typing a command
    /// name still reaches the box and only the navigation keys are taken.
    /// </remarks>
    private void OnPaletteKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel { Palette: { } palette }) return;

        switch (e.Key)
        {
            case Key.Down: palette.MoveSelection(+1); break;
            case Key.Up: palette.MoveSelection(-1); break;
            case Key.Enter: palette.RunSelected(); break;
            case Key.Escape: palette.Close(); break;
            default: return;
        }

        e.Handled = true;
    }

    /// <summary>Clicking away closes it, which is what a scrim is for.</summary>
    private void OnPaletteScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainViewModel { Palette: { } palette }) palette.Close();
    }

    /// <summary>
    /// Stops a click inside the palette reaching the scrim behind it.
    /// </summary>
    /// <remarks>
    /// Without this, selecting a row closes the palette before the selection
    /// registers — the click bubbles to the scrim, which treats it as
    /// "clicked away".
    /// </remarks>
    private void OnPaletteBodyPressed(object? sender, PointerPressedEventArgs e) => e.Handled = true;

    private static ICommand Run(Action action) => new RelayCommand(action);

    /// <summary>
    /// Holds a toast's countdown while the pointer is on it.
    /// </summary>
    /// <remarks>
    /// A notification that disappears while it is being read is the complaint
    /// toasts always attract, and a pointer resting on one is the clearest
    /// signal available that it is being read.
    /// </remarks>
    private void OnToastPointerEntered(object? sender, PointerEventArgs e)
    {
        if (DataContext is MainViewModel vm && sender is Control { DataContext: ToastEntry entry })
            vm.Toasts.Pause(entry);
    }

    private void OnToastPointerExited(object? sender, PointerEventArgs e)
    {
        if (DataContext is MainViewModel vm && sender is Control { DataContext: ToastEntry entry })
            vm.Toasts.Resume(entry);
    }

    /// <summary>
    /// Puts the caret in the device filter, selecting whatever is there.
    /// </summary>
    /// <remarks>
    /// Selected, not appended. Pressing the shortcut a second time means
    /// "search for something else", and typing over the old query is what
    /// every other search box does.
    /// </remarks>
    private void FocusDeviceSearch()
    {
        var box = this.FindControl<TextBox>("DeviceSearchBox");
        if (box is null) return;

        box.Focus();
        box.SelectAll();
    }

    /// <summary>
    /// The first-run wizard, including the check of whether this computer can
    /// actually mirror anything.
    /// </summary>
    /// <remarks>
    /// On first launch rather than on the first failed attempt. Missing udev
    /// rules on Linux present as a device that is listed and silently refuses
    /// to work, and finding that out before clicking Mirror on six phones in
    /// turn is the whole point of the screen.
    /// </remarks>
    public async Task ShowWelcomeAsync()
    {
        var vm = new WelcomeViewModel(App.SettingsStore, App.ProbeSetupAsync);
        await new WelcomeDialog(vm).ShowDialog(this);
    }

    /// <summary>
    /// Identifies a tile being dragged within the window.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Its own format, so the drop handler can tell a tile being rearranged
    /// from an APK arriving from outside. Both land on the same window, and
    /// guessing from the payload would eventually guess wrong. An in-process
    /// format: a dragged tile means nothing outside this window, and
    /// publishing it to the system clipboard would offer other applications a
    /// serial number they cannot use.
    /// </para>
    /// <para>
    /// Reverse-DNS, and it has to be. <c>CreateStringApplicationFormat</c>
    /// validates the identifier and rejects <c>/</c> and <c>_</c> — this read
    /// <c>mirrorhub/tile-serial</c> and threw, and being a static field it
    /// threw from the type initialiser, so the window could not be constructed
    /// at all. Nothing caught it: the build is clean, and the reordering rules
    /// are tested in Core where no window exists.
    /// </para>
    /// </remarks>
    private static readonly DataFormat<string> TileDragFormat =
        DataFormat.CreateStringApplicationFormat("com.tamilzorous.mirrorhub.tile-serial");

    private async void OnTileHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: MirrorTileViewModel tile }) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        if (DataContext is MainViewModel vm) vm.SelectedTile = tile;
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(TileDragFormat, tile.Serial));

        await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);
    }

    /// <summary>
    /// Drag-and-drop of APKs and files onto the mirrored devices.
    /// </summary>
    /// <remarks>
    /// Handled on the window rather than per tile: a drop lands on whichever
    /// tile happens to be under the pointer, but the useful gesture is "put
    /// this on the phones I am mirroring", and aiming at a particular tile in a
    /// grid of six is fiddly. The WPF build reached the same conclusion.
    /// </remarks>
    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (TileSerialFrom(e) is not null)
        {
            e.DragEffects = DragDropEffects.Move;
            e.Handled = true;
            return;
        }

        var paths = PathsFrom(e.DataTransfer);

        e.DragEffects = FileDropHandler.Classify(paths, out _) == DropAction.None
            ? DragDropEffects.None
            : DragDropEffects.Copy;

        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;

        if (DataContext is not MainViewModel vm) return;

        // A tile being rearranged, rather than a file arriving from outside.
        if (TileSerialFrom(e) is { } dragged)
        {
            if (TileUnder(e) is { } target) vm.ReorderTiles(dragged, target.Serial);
            return;
        }

        if (App.Adb is null) return;

        var paths = PathsFrom(e.DataTransfer);
        var devices = vm.Tiles.Select(t => (t.Serial, t.Title)).ToList();

        var handler = new FileDropHandler(App.Adb);
        var result = await handler.HandleAsync(paths, devices, message => vm.StatusMessage = message);

        vm.StatusMessage = result.Message;
    }

    private static string? TileSerialFrom(DragEventArgs e)
        => e.DataTransfer?.TryGetValue(TileDragFormat);

    /// <summary>The tile under the pointer, if the drop landed on one.</summary>
    private MirrorTileViewModel? TileUnder(DragEventArgs e)
        => (e.Source as Control)?
            .GetSelfAndVisualAncestors()
            .OfType<Control>()
            .Select(c => c.DataContext)
            .OfType<MirrorTileViewModel>()
            .FirstOrDefault();

    /// <summary>
    /// Unwraps the dropped file list into local paths.
    /// </summary>
    /// <remarks>
    /// A dropped item need not be a local file — it can be a virtual item from
    /// an archive or a remote provider — so anything without a real path is
    /// dropped rather than passed to adb as a filename that does not exist.
    /// </remarks>
    private static IReadOnlyList<string> PathsFrom(IDataTransfer? data)
    {
        if (data is null) return Array.Empty<string>();

        var files = data.TryGetFiles();
        if (files is null) return Array.Empty<string>();

        return files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!)
            .ToList();
    }

    /// <summary>Wires each tile's double-click to the expand toggle.</summary>
    private void OnSurfaceAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not MirrorSurface surface) return;

        // The template is reused across grid, tabs and the expanded stage, so a
        // surface can be attached more than once. Detach first or the toggle
        // fires twice and cancels itself out.
        surface.ExpandRequested -= OnSurfaceExpandRequested;
        surface.ExpandRequested += OnSurfaceExpandRequested;
    }

    /// <summary>
    /// Expands the tile the gesture came from.
    /// </summary>
    /// <remarks>
    /// Taken from the sender rather than remembered, because every tile shares
    /// this handler — tracking "the last surface attached" would expand
    /// whichever tile was built most recently instead of the one clicked.
    /// </remarks>
    private void OnSurfaceExpandRequested(object? sender, EventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        // Focus, not fullscreen. Double-clicking a tile means "give this one
        // the stage"; it does not mean "hide the rail, the toolbar and the
        // status bar", which is what F11 is for.
        if (sender is MirrorSurface { DataContext: MirrorTileViewModel tile })
            vm.ToggleFocus(tile);
    }

    /// <summary>
    /// Clicking a filmstrip tile puts it on the stage.
    /// </summary>
    /// <remarks>
    /// Which makes the filmstrip a way to change device rather than only a
    /// reminder of what else is running.
    /// </remarks>
    private void OnFilmstripTileClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && sender is Control { DataContext: MirrorTileViewModel tile })
            vm.ToggleFocus(tile);
    }

    private void OnExpand(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && sender is Control { DataContext: MirrorTileViewModel tile })
            vm.ToggleFocus(tile);
    }

    /// <summary>
    /// Esc leaves the stage, innermost level first.
    /// </summary>
    /// <remarks>
    /// Fullscreen over focus mode returns to focus mode, not all the way to
    /// the grid — dropping two levels on one keypress throws away the
    /// arrangement the user was working in. StageLayout decides that; this
    /// only asks.
    /// </remarks>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            // Ctrl+Alt sends a device button to the mirror being driven. No OS
            // registration is needed here, unlike the WPF build: this shell
            // draws the frames itself, so the keyboard never leaves the
            // application when someone clicks a phone.
            if (vm.TrySendDeviceKey(
                    e.Key.ToString(),
                    primary: e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta),
                    alt: e.KeyModifiers.HasFlag(KeyModifiers.Alt),
                    shift: e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
            {
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape && (vm.IsFullscreen || vm.IsFocusMode))
            {
                vm.ExitStageCommand.Execute(null);
                e.Handled = true;
                return;
            }

            // Stepping along the bench without going back to the grid to pick.
            if (vm.IsFocusMode && e.KeyModifiers == KeyModifiers.None
                && e.Key is Key.Left or Key.Right)
            {
                vm.FocusNext(e.Key == Key.Right ? +1 : -1);
                e.Handled = true;
                return;
            }
        }

        base.OnKeyDown(e);
    }

    private void OnStageResized(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ReportSize();
    }

    private void ReportSize()
    {
        if (DataContext is not MainViewModel vm) return;

        var stage = this.FindControl<Panel>("StageHost");
        var contentWidth = stage is { Bounds.Width: > 0 } ? stage.Bounds.Width : Bounds.Width;

        vm.UpdateAvailableSize(Bounds.Width, contentWidth);
    }

    private async void OnConnectWifi(object? sender, RoutedEventArgs e)
    {
        if (App.Adb is null) return;

        await new ConnectWifiDialog { DataContext = new ConnectWifiViewModel(App.Adb) }
            .ShowDialog(this);
    }

    private async void OnPairWifi(object? sender, RoutedEventArgs e)
    {
        if (App.Adb is null) return;

        await new PairWifiDialog { DataContext = new PairWifiViewModel(App.Adb) }
            .ShowDialog(this);
    }

    private async void OnBroadcast(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        if (vm.Tiles.Count == 0)
        {
            vm.StatusMessage = "Mirror at least one device first.";
            return;
        }

        await new BroadcastDialog { DataContext = new BroadcastViewModel(vm.Tiles) }
            .ShowDialog(this);
    }

    private async void OnPresets(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        var presets = new PresetsViewModel(
            App.SettingsStore,
            () => vm.Tiles.Select(t => t.Serial).ToList(),
            () => vm.Devices.Where(d => d.State == DeviceState.Online).Select(d => d.Serial).ToList(),
            vm.DisplayNameFor,
            vm.ApplyWorkspaceAsync);

        await new PresetsDialog { DataContext = presets }.ShowDialog(this);
    }

    private async void OnRecordings(object? sender, RoutedEventArgs e)
    {
        await new RecordingsDialog { DataContext = new RecordingsViewModel(App.SettingsStore) }
            .ShowDialog(this);
    }

    private async void OnSettings(object? sender, RoutedEventArgs e)
    {
        await new SettingsDialog { DataContext = new SettingsViewModel(App.SettingsStore) }
            .ShowDialog(this);
    }

    private async void OnDeviceSettings(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        var device = vm.SelectedDevice;
        if (device is null)
        {
            vm.StatusMessage = "Select a device first.";
            return;
        }

        var model = string.IsNullOrWhiteSpace(device.Model) ? device.Serial : device.Model!;

        await new DeviceOverrideDialog
        {
            DataContext = new DeviceOverrideViewModel(App.SettingsStore, device.Serial, model),
        }.ShowDialog(this);
    }

    /// <summary>Starts or stops recording for the tile the button belongs to.</summary>
    private void OnRecord(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: MirrorTileViewModel tile }) return;
        if (DataContext is not MainViewModel vm) return;

        if (tile.IsRecording)
        {
            var files = tile.StopRecording();

            vm.StatusMessage = files.Count == 0
                ? "Nothing was recorded — no video arrived."
                : $"Saved {StatusLabels.Files(files.Count)} to {Path.GetDirectoryName(files[0])}";

            return;
        }

        tile.StartRecording(App.SettingsStore.Load().Recording);

        vm.StatusMessage = tile.IsRecording
            ? $"Recording {tile.Title}…"
            : $"Could not start recording {tile.Title}.";
    }

    private void OnPauseRecording(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: MirrorTileViewModel tile }) return;

        if (tile.IsRecordingPaused) tile.ResumeRecording();
        else tile.PauseRecording();
    }

    /// <summary>
    /// Saves the tile's current frame as a PNG.
    /// </summary>
    /// <remarks>
    /// Done in the view because encoding is the UI framework's job, and done
    /// from the frame we already hold rather than by asking the device — which
    /// is both instant and captures exactly what is on screen, instead of
    /// whatever the phone shows by the time an <c>adb screencap</c> runs.
    /// </remarks>
    private async void OnScreenshot(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: MirrorTileViewModel tile }) return;

        tile.ScreenshotCommand.Execute(null);

        var frame = tile.LastFrameForCapture;
        if (frame is null) return;

        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "MirrorHub");

        Directory.CreateDirectory(directory);

        var path = Path.Combine(
            directory,
            $"{Sanitize(tile.Title)}-{DateTime.Now:yyyyMMdd-HHmmss}.png");

        try
        {
            await Task.Run(() => SaveFrameAsPng(frame, path));
        }
        catch (Exception ex)
        {
            if (DataContext is MainViewModel main)
                main.StatusMessage = $"Could not save the screenshot: {ex.Message}";

            return;
        }

        if (DataContext is MainViewModel vm)
            vm.StatusMessage = $"Saved {path}";
    }

    private static void SaveFrameAsPng(DecodedFrame frame, string path)
    {
        var bitmap = new WriteableBitmap(
            new PixelSize(frame.Width, frame.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Unpremul);

        using (var locked = bitmap.Lock())
        {
            var rowBytes = Math.Min(frame.Stride, locked.RowBytes);

            for (var y = 0; y < frame.Height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(
                    frame.Data,
                    y * frame.Stride,
                    locked.Address + y * locked.RowBytes,
                    rowBytes);
            }
        }

        using (bitmap)
        using (var file = File.Create(path))
        {
            // The options type also selects the codec, so this is what makes it
            // a PNG — the obsolete overload inferred it and only took a quality
            // number, which is meaningless for a lossless format anyway.
            bitmap.Save(file, new PngBitmapEncoderOptions());
        }
    }

    /// <summary>
    /// Strips what a file name cannot contain — device models include slashes
    /// and Wi-Fi serials include colons.
    /// </summary>
    /// <remarks>
    /// The same rule recordings use, so a screenshot and a recording of the
    /// same device end up named consistently, and both are valid on every
    /// platform rather than only the one that wrote them.
    /// </remarks>
    private static string Sanitize(string name) => RecordingPaths.Sanitize(name);
}
