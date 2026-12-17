using System.Windows.Input;

namespace MirrorHub.App;

/// <summary>A command that must keep working while a mirror has the keyboard.</summary>
/// <param name="CommandName">Field name on <see cref="AppCommands"/>.</param>
/// <param name="Why">Why it cannot wait until the user clicks away.</param>
public readonly record struct GlobalShortcut(string CommandName, string Why);

/// <summary>A device key sent to the focused mirror.</summary>
/// <param name="Key">The gesture's key, always with Ctrl+Alt.</param>
/// <param name="Keycode">
/// The Android keycode. Numeric, because that is what `adb shell input
/// keyevent` takes and what the tile already sends — a parallel set of string
/// names would be a second spelling of the same thing to keep in step.
/// </param>
/// <param name="Label">What it does, for the status line and the log.</param>
public readonly record struct DeviceKey(Key Key, int Keycode, string Label);

/// <summary>
/// The gestures that survive a focused mirror, and the device keys.
///
/// A tile hosts a window owned by scrcpy, so the moment someone clicks a phone
/// every keystroke goes to that process and WPF's InputBindings stop firing.
/// Anything a user might want *while driving a device* therefore has to be
/// registered with the OS, or it is dead in exactly the state it is most
/// needed in.
///
/// The list names commands rather than repeating their gestures. That was the
/// bug waiting to happen in the previous version: <c>Ctrl+Shift+A</c> was
/// declared on <c>MirrorAllOnline</c> and written out again at the
/// registration site, so moving it in one place would have left the other
/// silently registering the old key — the same drift T21 found in the
/// tooltips, one layer down.
/// </summary>
public static class GlobalShortcuts
{
    /// <summary>
    /// Deliberately not everything.
    ///
    /// Registration is system-wide while MirrorHub is active, so each entry is
    /// a key taken away from the device, and the phone needs most of them.
    /// Each one says why it has earned that.
    /// </summary>
    public static readonly IReadOnlyList<GlobalShortcut> All = new[]
    {
        new GlobalShortcut(nameof(AppCommands.ToggleFullscreen),
            "The way out of fullscreen has to work from inside fullscreen."),

        new GlobalShortcut(nameof(AppCommands.CommandPalette),
            "The palette is the fallback for every command not registered here."),

        new GlobalShortcut(nameof(AppCommands.ToggleFocus),
            "Switching which device has the stage is a thing you do while using one."),

        new GlobalShortcut(nameof(AppCommands.MirrorAllOnline),
            "Fleet-wide, and wanted mid-session."),

        new GlobalShortcut(nameof(AppCommands.StopAll),
            "The panic button. Dead-while-mirroring was the original defect."),

        new GlobalShortcut(nameof(AppCommands.RecordPage),
            "Starting and stopping a recording is done while watching the thing being recorded."),

        new GlobalShortcut(nameof(AppCommands.BroadcastText),
            "Typing into every device at once, from inside one of them."),

    };

    /// <summary>
    /// Device keys, on Ctrl+Alt so nothing bare-alphabetic is taken from the
    /// phone.
    ///
    /// These are the buttons the tile's control pill offers, reachable without
    /// moving the mouse off the device you are driving — which is the whole
    /// argument for having them on the keyboard at all.
    /// </summary>
    public static readonly IReadOnlyList<DeviceKey> DeviceKeys = new[]
    {
        new DeviceKey(Key.H, 3,   "Home"),
        new DeviceKey(Key.B, 4,   "Back"),
        new DeviceKey(Key.R, 187, "Recent apps"),
        new DeviceKey(Key.P, 26,  "Power / Lock"),
        new DeviceKey(Key.Up, 24, "Volume up"),
        new DeviceKey(Key.Down, 25, "Volume down"),
    };

    /// <summary>The modifier every device key carries.</summary>
    public const ModifierKeys DeviceKeyModifiers = ModifierKeys.Control | ModifierKeys.Alt;

    /// <summary>The command behind an entry, or null if the name is wrong.</summary>
    public static RoutedUICommand? CommandOf(GlobalShortcut shortcut) =>
        typeof(AppCommands).GetField(shortcut.CommandName)?.GetValue(null) as RoutedUICommand;

    /// <summary>
    /// The first gesture of an entry's command — what actually gets registered.
    /// Read off the command so it cannot disagree with it.
    /// </summary>
    public static KeyGesture? GestureOf(GlobalShortcut shortcut)
    {
        var command = CommandOf(shortcut);
        if (command is null) return null;

        foreach (var gesture in command.InputGestures)
            if (gesture is KeyGesture key) return key;

        return null;
    }
}
