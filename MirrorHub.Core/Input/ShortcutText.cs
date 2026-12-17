using System.Text;

namespace MirrorHub.Core.Input;

/// <summary>
/// How a chord is written down for the person who has to press it.
/// </summary>
/// <remarks>
/// <para>
/// Two conventions, and they disagree about everything. Windows and Linux
/// spell modifiers out and join them with plus signs: <c>Ctrl+Shift+A</c>.
/// macOS uses symbols, no separators, and a fixed order regardless of how the
/// chord was declared — ⌃ ⌥ ⇧ ⌘, always. A Mac menu reading "Cmd+Shift+A" is
/// immediately foreign, and one reading "⇧⌘A" in the wrong order is subtly
/// so.
/// </para>
/// <para>
/// Derived from the binding rather than written beside it. The WPF build
/// learned this the hard way: a hand-maintained list drifted until the
/// recordings button advertised the gesture that starts a recording.
/// </para>
/// </remarks>
public static class ShortcutText
{
    public const string Command = "⌘";  // ⌘
    public const string Shift   = "⇧";  // ⇧
    public const string Option  = "⌥";  // ⌥
    public const string Control = "⌃";  // ⌃

    /// <summary>
    /// The chord as text, or null when the command has no accelerator.
    /// </summary>
    public static string? For(Shortcut shortcut, string? platform = null)
    {
        if (shortcut.Key is null) return null;

        platform ??= Access.PlatformIdentity.Platform;

        return platform == "mac"
            ? Mac(shortcut.Key, shortcut.Modifiers)
            : Windows(shortcut.Key, shortcut.Modifiers);
    }

    /// <summary>
    /// ⌃⌥⇧⌘ then the key, in Apple's order and with no separators.
    /// </summary>
    private static string Mac(string key, Accel modifiers)
    {
        var text = new StringBuilder();

        if (modifiers.HasFlag(Accel.Control)) text.Append(Control);
        if (modifiers.HasFlag(Accel.Alt)) text.Append(Option);
        if (modifiers.HasFlag(Accel.Shift)) text.Append(Shift);
        if (modifiers.HasFlag(Accel.Primary)) text.Append(Command);

        return text.Append(KeyName(key)).ToString();
    }

    private static string Windows(string key, Accel modifiers)
    {
        var parts = new List<string>(4);

        // Ctrl first, matching how every Windows menu writes it, and how the
        // WPF build already does.
        if (modifiers.HasFlag(Accel.Primary) || modifiers.HasFlag(Accel.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(Accel.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(Accel.Shift)) parts.Add("Shift");

        parts.Add(KeyName(key));
        return string.Join("+", parts);
    }

    /// <summary>
    /// The key as a person would recognise it, rather than as the enum spells
    /// it — nobody has an OemComma on their keyboard.
    /// </summary>
    public static string KeyName(string key) => key switch
    {
        "OemComma" => ",",
        "OemPeriod" => ".",
        "OemQuestion" => "/",
        "OemPlus" => "=",
        "OemMinus" => "-",
        _ => key,
    };

    /// <summary>
    /// The whole catalogue as a list a person can read, for the shortcuts page
    /// in Settings.
    /// </summary>
    /// <remarks>
    /// Commands with no accelerator are left out: a shortcut list is read to
    /// find out what to press, and rows saying nothing to press are noise.
    /// </remarks>
    public static IReadOnlyList<(string Gesture, string Description)> CheatSheet(string? platform = null)
        => AppShortcuts.For(platform)
            .Where(s => s.HasAccelerator)
            .Select(s => (Gesture: For(s, platform)!, s.Description))
            // Derived from the same list that fires them, so the sheet cannot
            // advertise a device key that does something else — the drift the
            // WPF build found in its tooltips.
            .Concat(DeviceKeys.CheatSheet(platform))
            .Concat(AppShortcuts.WindowLevel)
            .ToList();
}
