using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using MirrorHub.Core.Input;

namespace MirrorHub.UI.Avalonia.Input;

/// <summary>
/// Turns the shared shortcut catalogue into the things Avalonia understands:
/// key bindings on Windows and Linux, a real menu bar on macOS.
/// </summary>
/// <remarks>
/// <para>
/// One or the other, never both. A macOS menu item carrying a gesture is
/// dispatched by the system menu, and a <see cref="KeyBinding"/> for the same
/// chord would match as well — running the command twice, which for "Stop
/// every mirror" is invisible and for "Mirror every online device" is not.
/// </para>
/// <para>
/// Windows and Linux get no menu bar. The window has its own toolbar and the
/// design does not have a menu in it; adding one to carry shortcuts that work
/// perfectly well as key bindings would be a visible change made for an
/// invisible reason.
/// </para>
/// </remarks>
public static class ShortcutBinder
{
    /// <summary>
    /// The modifier keys for <paramref name="platform"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="Accel.Primary"/> is Meta on macOS — which is the Command
    /// key — and Control everywhere else. When a chord asks for both Primary
    /// and Control off macOS, they collapse to the one key rather than
    /// producing an impossible gesture.
    /// </remarks>
    public static KeyModifiers ToModifiers(Accel accel, string platform)
    {
        var mac = platform == "mac";
        var modifiers = KeyModifiers.None;

        if (accel.HasFlag(Accel.Primary))
            modifiers |= mac ? KeyModifiers.Meta : KeyModifiers.Control;

        if (accel.HasFlag(Accel.Control)) modifiers |= KeyModifiers.Control;
        if (accel.HasFlag(Accel.Shift)) modifiers |= KeyModifiers.Shift;
        if (accel.HasFlag(Accel.Alt)) modifiers |= KeyModifiers.Alt;

        return modifiers;
    }

    /// <summary>
    /// The chord as Avalonia's own type, or null when the command has no
    /// accelerator on this platform.
    /// </summary>
    public static KeyGesture? ToGesture(Shortcut shortcut, string platform)
        => shortcut.Key is null || !Enum.TryParse<Key>(shortcut.Key, out var key)
            ? null
            : new KeyGesture(key, ToModifiers(shortcut.Modifiers, platform));

    /// <summary>
    /// Wires every command in the catalogue to <paramref name="window"/>.
    /// </summary>
    /// <param name="commands">
    /// The action behind each shortcut id. A command with no entry is skipped
    /// rather than bound to nothing, so a half-wired shell has dead keys
    /// rather than a menu item that throws when clicked.
    /// </param>
    public static void Apply(
        Window window,
        IReadOnlyDictionary<string, ICommand> commands,
        string? platform = null)
    {
        platform ??= MirrorHub.Core.Access.PlatformIdentity.Platform;

        var shortcuts = AppShortcuts.For(platform)
            .Where(s => commands.ContainsKey(s.Id))
            .ToList();

        if (platform == "mac")
        {
            NativeMenu.SetMenu(window, BuildMenu(shortcuts, commands, platform));
            return;
        }

        foreach (var shortcut in shortcuts)
        {
            var gesture = ToGesture(shortcut, platform);
            if (gesture is null) continue;

            window.KeyBindings.Add(new KeyBinding
            {
                Gesture = gesture,
                Command = commands[shortcut.Id],
            });
        }
    }

    /// <summary>The menu title each section appears under.</summary>
    public static string TitleOf(ShortcutSection section) => section switch
    {
        ShortcutSection.Devices => "Devices",
        ShortcutSection.Mirrors => "Mirrors",
        ShortcutSection.View => "View",
        ShortcutSection.Tools => "Tools",
        _ => "Help",
    };

    /// <summary>
    /// The menu, one submenu per section, in the catalogue's order.
    /// </summary>
    /// <remarks>
    /// The gesture goes on the item rather than being drawn into its text:
    /// macOS renders ⌘ symbols itself, right-aligned, and a header reading
    /// "Fullscreen ⌃⌘F" would end up with the chord twice.
    /// </remarks>
    public static NativeMenu BuildMenu(
        IReadOnlyList<Shortcut> shortcuts,
        IReadOnlyDictionary<string, ICommand> commands,
        string platform)
    {
        var menu = new NativeMenu();

        foreach (var section in shortcuts.Select(s => s.Section).Distinct())
        {
            var submenu = new NativeMenu();

            foreach (var shortcut in shortcuts.Where(s => s.Section == section))
            {
                submenu.Add(new NativeMenuItem
                {
                    Header = shortcut.Description,
                    Gesture = ToGesture(shortcut, platform),
                    Command = commands[shortcut.Id],
                });
            }

            menu.Add(new NativeMenuItem(TitleOf(section)) { Menu = submenu });
        }

        return menu;
    }
}
