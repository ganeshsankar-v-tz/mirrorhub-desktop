namespace MirrorHub.Core.Input;

/// <summary>A device button reachable from the keyboard.</summary>
/// <param name="Key">
/// The name of an <c>Avalonia.Input.Key</c> member, as in
/// <see cref="Shortcut.Key"/> — a string so this stays free of the UI
/// framework and can be tested on a build machine.
/// </param>
/// <param name="Keycode">
/// The Android keycode. Numeric, because that is what the control socket takes
/// and what the tile already sends; a parallel set of string names would be a
/// second spelling of the same thing to keep in step.
/// </param>
public readonly record struct DeviceKey(string Key, int Keycode, string Label);

/// <summary>
/// The device buttons, on the keyboard.
/// </summary>
/// <remarks>
/// <para>
/// Home, Back, Recents, Power and the volume keys, sent to whichever mirror
/// has the stage — reachable without moving the mouse off the device being
/// driven, which is the whole argument for having them on the keyboard at all.
/// </para>
/// <para>
/// On <c>Ctrl+Alt</c> so that nothing bare-alphabetic is taken away from the
/// phone. A mirror is a text field as often as it is a screen, and a shortcut
/// that swallows "h" while someone is typing into a device is worse than no
/// shortcut.
/// </para>
/// <para>
/// The WPF build registers these with the OS, because a tile there hosts a
/// window owned by scrcpy and ordinary key handling stops firing the moment
/// someone clicks a phone. This shell draws the frames itself, so the keyboard
/// never leaves the application and no registration is needed — the same
/// difference that made <c>GlobalShortcuts</c> unnecessary to port.
/// </para>
/// </remarks>
public static class DeviceKeys
{
    /// <summary>
    /// The buttons the tile's toolbar offers, in the order it offers them.
    /// </summary>
    /// <remarks>
    /// The same set and the same keycodes as the WPF build, so a user moving
    /// between the two does not have to relearn anything.
    /// </remarks>
    public static readonly IReadOnlyList<DeviceKey> All =
    [
        new("H", 3, "Home"),
        new("B", 4, "Back"),
        new("R", 187, "Recent apps"),
        new("P", 26, "Power / Lock"),
        new("Up", 24, "Volume up"),
        new("Down", 25, "Volume down"),
    ];

    /// <summary>The modifier every device key carries.</summary>
    public const Accel Modifiers = Accel.Primary | Accel.Alt;

    /// <summary>
    /// The device key for a chord, or null when it is not one of them.
    /// </summary>
    /// <param name="key">An <c>Avalonia.Input.Key</c> member name.</param>
    public static DeviceKey? Match(string key, bool primary, bool alt, bool shift = false)
    {
        // Shift is not part of the gesture, so Ctrl+Alt+Shift+H is not Home.
        // Letting extra modifiers through means a chord bound elsewhere fires
        // this as well.
        if (!primary || !alt || shift) return null;

        foreach (var candidate in All)
            if (string.Equals(candidate.Key, key, StringComparison.OrdinalIgnoreCase))
                return candidate;

        return null;
    }

    /// <summary>
    /// These as cheat-sheet rows, so the list a user reads is the list that
    /// fires.
    /// </summary>
    public static IEnumerable<(string Gesture, string Description)> CheatSheet(string? platform = null)
        => All.Select(k => (
            ShortcutText.For(new Shortcut(k.Label, k.Label, ShortcutSection.View, k.Key, Modifiers), platform)!,
            $"{k.Label} on the focused device"));
}
