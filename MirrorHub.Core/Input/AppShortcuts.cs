namespace MirrorHub.Core.Input;

/// <summary>
/// The modifiers a shortcut can carry.
/// </summary>
/// <remarks>
/// <see cref="Primary"/> rather than Ctrl, because it is a different key on
/// each platform: Command on macOS, Control everywhere else. Spelling it Ctrl
/// and swapping it at the last moment is how a macOS build ends up telling
/// people to press Ctrl+, for preferences.
/// </remarks>
[Flags]
public enum Accel
{
    None = 0,

    /// <summary>Command on macOS, Control on Windows and Linux.</summary>
    Primary = 1,

    Shift = 2,
    Alt = 4,

    /// <summary>
    /// The literal Control key, distinct from <see cref="Primary"/>. Only
    /// needed on macOS, where a handful of standard chords use both — ⌃⌘F for
    /// fullscreen being the one that matters here.
    /// </summary>
    Control = 8,
}

/// <summary>Where a command belongs in a menu.</summary>
public enum ShortcutSection
{
    Devices,
    Mirrors,
    View,
    Tools,
    Help,
}

/// <summary>
/// One command: what it is called, where it lives, and what key runs it.
/// </summary>
/// <param name="Key">
/// The name of an <c>Avalonia.Input.Key</c> member, or null for a command that
/// has a menu item but no accelerator. A string rather than the enum so this
/// stays free of the UI framework and can be tested on a build machine.
/// </param>
public sealed record Shortcut(
    string Id,
    string Description,
    ShortcutSection Section,
    string? Key = null,
    Accel Modifiers = Accel.None)
{
    public bool HasAccelerator => Key is not null;
}

/// <summary>
/// Every command the shell offers from the keyboard or a menu.
/// </summary>
/// <remarks>
/// <para>
/// Resolved per platform rather than translated at the point of use. Most
/// chords differ only in <see cref="Accel.Primary"/>, but not all of them do:
/// fullscreen is F11 on Windows and Linux and ⌃⌘F on macOS, and refresh is F5
/// against ⌘R. A rule that only swapped the modifier would produce ⌘F11,
/// which no Mac user would ever press.
/// </para>
/// <para>
/// Commands that exist in both shells keep the gesture the WPF build already
/// taught people. The ones that are new to the Avalonia shell get a menu item
/// and no accelerator, so nothing anybody has learned moves.
/// </para>
/// </remarks>
public static class AppShortcuts
{
    public const string RefreshDevices = nameof(RefreshDevices);
    public const string ConnectWifi = nameof(ConnectWifi);
    public const string PairWifi = nameof(PairWifi);
    public const string DeviceSettings = nameof(DeviceSettings);
    public const string FilterDevices = nameof(FilterDevices);

    public const string MirrorSelected = nameof(MirrorSelected);
    public const string MirrorAllOnline = nameof(MirrorAllOnline);
    public const string StopAll = nameof(StopAll);
    public const string BroadcastText = nameof(BroadcastText);

    public const string RecordCombined = nameof(RecordCombined);

    public const string ShowGrid = nameof(ShowGrid);
    public const string ShowTabs = nameof(ShowTabs);
    public const string ToggleFocus = nameof(ToggleFocus);
    public const string ToggleFullscreen = nameof(ToggleFullscreen);

    public const string OpenGallery = nameof(OpenGallery);
    public const string Workspaces = nameof(Workspaces);
    public const string OpenSettings = nameof(OpenSettings);

    public const string CommandPalette = nameof(CommandPalette);

    public const string ShowWelcome = nameof(ShowWelcome);

    /// <summary>
    /// The catalogue for <paramref name="platform"/> — "win", "mac" or
    /// "linux".
    /// </summary>
    public static IReadOnlyList<Shortcut> For(string? platform = null)
    {
        platform ??= Access.PlatformIdentity.Platform;
        var mac = platform == "mac";

        return new[]
        {
            // --- Devices ---------------------------------------------------
            new Shortcut(
                RefreshDevices, "Refresh the device list", ShortcutSection.Devices,
                // The WPF build binds both F5 and Ctrl+R. macOS keyboards
                // treat the function row as media keys by default, so ⌘R is
                // the one that actually reaches the app there.
                mac ? "R" : "F5", mac ? Accel.Primary : Accel.None),

            new Shortcut(
                ConnectWifi, "Connect over Wi-Fi…", ShortcutSection.Devices,
                "K", Accel.Primary | Accel.Shift),

            new Shortcut(
                PairWifi, "Pair over Wi-Fi…", ShortcutSection.Devices,
                "P", Accel.Primary | Accel.Shift),

            new Shortcut(
                DeviceSettings, "Settings for the selected device…", ShortcutSection.Devices),

            new Shortcut(
                FilterDevices, "Filter the device list", ShortcutSection.Devices,
                "F", Accel.Primary),

            // --- Mirrors ---------------------------------------------------
            new Shortcut(
                MirrorSelected, "Mirror the selected device", ShortcutSection.Mirrors),

            new Shortcut(
                MirrorAllOnline, "Mirror every online device", ShortcutSection.Mirrors,
                "A", Accel.Primary | Accel.Shift),

            new Shortcut(
                StopAll, "Stop every mirror", ShortcutSection.Mirrors,
                "S", Accel.Primary | Accel.Shift),

            new Shortcut(
                BroadcastText, "Broadcast text to every mirror…", ShortcutSection.Mirrors,
                "B", Accel.Primary),

            new Shortcut(
                RecordCombined, "Record every device to one video", ShortcutSection.Mirrors,
                "R", Accel.Primary | Accel.Shift),

            // --- View ------------------------------------------------------
            new Shortcut(ShowGrid, "Grid", ShortcutSection.View),
            new Shortcut(ShowTabs, "Tabs", ShortcutSection.View),

            // Deliberately not the same thing as fullscreen. Fullscreen hides
            // every piece of chrome and is for watching one device; focus
            // keeps the rail and the toolbar and is for working on one while
            // the others stay visible. The two compose.
            new Shortcut(
                ToggleFocus, "Focus one device, with the rest in a filmstrip", ShortcutSection.View,
                "Return", Accel.Primary),

            new Shortcut(
                ToggleFullscreen, "Fullscreen — hide the rail, toolbar and status bar", ShortcutSection.View,
                // ⌃⌘F is the macOS standard and F11 is not; on Windows and
                // Linux it is the other way round.
                mac ? "F" : "F11",
                mac ? Accel.Primary | Accel.Control : Accel.None),

            // --- Tools -----------------------------------------------------
            new Shortcut(
                OpenGallery, "Recordings…", ShortcutSection.Tools,
                "G", Accel.Primary | Accel.Shift),

            new Shortcut(Workspaces, "Workspaces…", ShortcutSection.Tools),

            // Ctrl+K is the near-universal binding for this, which is why the
            // WPF build took it and moved Connect over Wi-Fi to Ctrl+Shift+K.
            // Both shells agreeing matters more here than anywhere: a palette
            // is the thing people reach for when they have forgotten a key.
            new Shortcut(
                CommandPalette, "Run a command by name", ShortcutSection.Tools,
                "K", Accel.Primary),

            new Shortcut(
                OpenSettings, mac ? "Preferences…" : "Settings…", ShortcutSection.Tools,
                "OemComma", Accel.Primary),

            // --- Help ------------------------------------------------------
            new Shortcut(
                ShowWelcome, "Welcome to MirrorHub…", ShortcutSection.Help,
                // No accelerator on macOS: the function row is a media row
                // unless the user has changed a system setting, so F1 is a
                // shortcut most Mac users cannot press.
                mac ? null : "F1"),

        };
    }

    /// <summary>
    /// Bindings the window owns directly, which have no command behind them
    /// and so cannot be derived from the catalogue. Listed so that a user can
    /// still be told they exist.
    /// </summary>
    public static readonly (string Gesture, string Description)[] WindowLevel =
    {
        ("Esc", "Close a dialog, or leave the expanded view"),
        ("Tab", "Move between the device list and the mirrors"),
    };
}
