using System.Windows.Input;

namespace MirrorHub.App;

/// <summary>
/// Central catalogue of app-wide RoutedUICommands. Wired to Window
/// InputBindings + CommandBindings in MainWindow so keys and (later) menu
/// items point at the same handler.
/// </summary>
public static class AppCommands
{
    public static readonly RoutedUICommand RefreshDevices = new(
        "Refresh device list", nameof(RefreshDevices), typeof(AppCommands),
        new InputGestureCollection { new KeyGesture(Key.F5), new KeyGesture(Key.R, ModifierKeys.Control) });

    public static readonly RoutedUICommand FilterDevices = new(
        "Filter devices", nameof(FilterDevices), typeof(AppCommands),
        new InputGestureCollection { new KeyGesture(Key.F, ModifierKeys.Control) });

    public static readonly RoutedUICommand OpenSettings = new(
        "Open Settings", nameof(OpenSettings), typeof(AppCommands),
        new InputGestureCollection { new KeyGesture(Key.OemComma, ModifierKeys.Control) });

    public static readonly RoutedUICommand MirrorAllOnline = new(
        "Mirror all online devices", nameof(MirrorAllOnline), typeof(AppCommands),
        new InputGestureCollection { new KeyGesture(Key.A, ModifierKeys.Control | ModifierKeys.Shift) });

    public static readonly RoutedUICommand StopAll = new(
        "Stop all mirrors", nameof(StopAll), typeof(AppCommands),
        new InputGestureCollection { new KeyGesture(Key.S, ModifierKeys.Control | ModifierKeys.Shift) });

    /// <summary>
    /// Every command in the application, by name, from the keyboard.
    ///
    /// Ctrl+K is the near-universal binding for this, which is why it is worth
    /// taking: it was Connect over Wi-Fi, which is now Ctrl+Shift+K. That is a
    /// gesture being moved out from under people who had learned it, so the
    /// palette says so - see GestureMigrations.
    /// </summary>
    public static readonly RoutedUICommand CommandPalette = new(
        "Run a command by name", nameof(CommandPalette), typeof(AppCommands),
        new InputGestureCollection { new KeyGesture(Key.K, ModifierKeys.Control) });

    public static readonly RoutedUICommand ConnectWifi = new(
        "Connect over Wi-Fi…", nameof(ConnectWifi), typeof(AppCommands),
        new InputGestureCollection { new KeyGesture(Key.K, ModifierKeys.Control | ModifierKeys.Shift) });

    public static readonly RoutedUICommand PairWifi = new(
        "Pair over Wi-Fi…", nameof(PairWifi), typeof(AppCommands),
        new InputGestureCollection { new KeyGesture(Key.P, ModifierKeys.Control | ModifierKeys.Shift) });

    public static readonly RoutedUICommand ShowWelcome = new(
        "Show welcome wizard", nameof(ShowWelcome), typeof(AppCommands),
        new InputGestureCollection { new KeyGesture(Key.F1) });


    public static readonly RoutedUICommand RecordPage = new(
        "Record all devices to one video", nameof(RecordPage), typeof(AppCommands),
        new InputGestureCollection { new KeyGesture(Key.R, ModifierKeys.Control | ModifierKeys.Shift) });

    /// <summary>
    /// The gallery had no gesture of its own, but its button advertised
    /// Ctrl+Shift+R — which is Record All. Pressing it started a recording.
    /// </summary>
    public static readonly RoutedUICommand OpenGallery = new(
        "Open recording gallery", nameof(OpenGallery), typeof(AppCommands),
        new InputGestureCollection { new KeyGesture(Key.G, ModifierKeys.Control | ModifierKeys.Shift) });

    public static readonly RoutedUICommand BroadcastText = new(
        "Broadcast text to all mirrored devices", nameof(BroadcastText), typeof(AppCommands),
        new InputGestureCollection { new KeyGesture(Key.B, ModifierKeys.Control) });

    /// <summary>
    /// App-wide fullscreen: hides every widget around the mirrors (the device
    /// sidebar, toolbar, banners, status strip) rather than expanding one tile.
    /// </summary>
    /// <summary>
    /// Give one device the stage, with the rest along the foot of it.
    ///
    /// Deliberately not F11's job. Fullscreen hides every piece of chrome and
    /// is for watching one device; focus mode keeps the rail, the fleet panel
    /// and the toolbar, and is for working on one device while the others stay
    /// visible. The two compose.
    /// </summary>
    public static readonly RoutedUICommand ToggleFocus = new(
        "Focus one device, with the rest in a filmstrip", nameof(ToggleFocus), typeof(AppCommands),
        new InputGestureCollection { new KeyGesture(Key.Enter, ModifierKeys.Control) });

    public static readonly RoutedUICommand ToggleFullscreen = new(
        "Fullscreen — hide the sidebar, toolbar and status bar", nameof(ToggleFullscreen), typeof(AppCommands),
        new InputGestureCollection { new KeyGesture(Key.F11) });

    /// <summary>
    /// The shortcut list shown in Settings, derived from the commands rather
    /// than written beside them.
    ///
    /// It used to be a hand-maintained array, and it drifted: the Recording
    /// Gallery button advertised Ctrl+Shift+R, which is Record All. Pressing
    /// what the interface said started a recording. Deriving it means the
    /// documentation cannot disagree with the binding, because there is only
    /// one of them.
    /// </summary>
    public static (string Gesture, string Description)[] CheatSheet => typeof(AppCommands)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f.FieldType == typeof(RoutedUICommand))
        .Select(f => (RoutedUICommand)f.GetValue(null)!)
        .SelectMany(c => GestureText.For(c).Select(g => (Gesture: g, Description: c.Text)))
        .Concat(DeviceKeys)
        .Concat(WindowLevel)
        .ToArray();

    /// <summary>
    /// The Ctrl+Alt device-key family, derived from the same list the hotkeys
    /// are registered from. Written out here it would be a second copy to keep
    /// in step, which is the failure this whole mechanism exists to prevent.
    /// </summary>
    private static IEnumerable<(string Gesture, string Description)> DeviceKeys =>
        GlobalShortcuts.DeviceKeys.Select(k =>
            (GestureText.Format(new KeyGesture(k.Key, GlobalShortcuts.DeviceKeyModifiers)),
             $"{k.Label} (focused device)"));

    /// <summary>
    /// Bound by the window rather than by a command, so there is no gesture
    /// collection to read them off. Listed explicitly because a user still
    /// needs to know they exist.
    /// </summary>
    private static readonly (string Gesture, string Description)[] WindowLevel =
    {
        ("Esc", "Close dialog / exit fullscreen"),
        ("F6", "Move between the rail, the device list and the stage"),
    };
}
