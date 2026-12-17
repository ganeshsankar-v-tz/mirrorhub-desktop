using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MirrorHub.Core.Access;
using MirrorHub.Core.Input;
using MirrorHub.UI.Avalonia.Themes;
using MirrorHub.Core.Settings;
using MirrorHub.Streaming.Server;

namespace MirrorHub.UI.Avalonia.ViewModels;

/// <summary>One row of the shortcut list: what to press, and what it does.</summary>
public sealed record ShortcutRow(string Gesture, string Description);

/// <summary>A palette, and what to call it in the picker.</summary>
public sealed record ThemeChoice(AppTheme Theme, string Name);

/// <summary>
/// Global video, audio and mirroring settings.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsStore _store;
    private readonly MirrorHubSettings _settings;

    public ObservableCollection<string> Resolutions { get; } = new()
    {
        "", "480", "720", "1024", "1280", "1600", "1920", "2560",
    };

    public ObservableCollection<string> BitRates { get; } = new()
    {
        "2M", "4M", "8M", "12M", "16M", "24M",
    };

    public ObservableCollection<string> Codecs { get; } = new() { "h264", "h265", "av1" };

    /// <summary>The palettes, in the order a picker should list them.</summary>
    public IReadOnlyList<ThemeChoice> Themes { get; } =
        ThemeManager.Choices.Select(t => new ThemeChoice(t, ThemeManager.NameOf(t))).ToList();

    /// <summary>
    /// The chosen palette, applied as soon as it is picked.
    /// </summary>
    /// <remarks>
    /// Applied on selection rather than on Save, because a colour scheme is
    /// the one setting whose effect you can only judge by looking at it. Still
    /// only persisted on Save, so trying three and closing changes nothing.
    /// </remarks>
    [ObservableProperty] private ThemeChoice? _theme;

    partial void OnThemeChanged(ThemeChoice? value)
    {
        if (value is not null) ThemeManager.Apply(value.Theme);
    }

    /// <summary>
    /// The keyboard shortcuts, in this platform's own notation.
    /// </summary>
    /// <remarks>
    /// Derived from the bindings rather than written beside them, so the list
    /// cannot disagree with what the keys do. This is also the only place the
    /// shortcuts are advertised on Windows and Linux — macOS has the menu bar,
    /// and those two deliberately do not, so without this the accelerators
    /// exist and nothing tells anyone they do.
    /// </remarks>
    public IReadOnlyList<ShortcutRow> Shortcuts { get; } =
        ShortcutText.CheatSheet().Select(r => new ShortcutRow(r.Gesture, r.Description)).ToList();

    [ObservableProperty] private string _maxSize;
    [ObservableProperty] private string _bitRate;
    [ObservableProperty] private string _codec;
    [ObservableProperty] private bool _audioEnabled;
    [ObservableProperty] private bool _stayAwake;
    [ObservableProperty] private bool _turnScreenOff;
    [ObservableProperty] private bool _clipboardSync;
    [ObservableProperty] private bool _saved;

    public SettingsViewModel(SettingsStore store)
    {
        _store = store;
        _settings = store.Load();

        _maxSize = _settings.Video.MaxSize;
        _bitRate = _settings.Video.BitRate;
        _codec = _settings.Video.Codec;
        _audioEnabled = _settings.Audio.Enabled;
        _stayAwake = _settings.Mirroring.StayAwake;
        _turnScreenOff = _settings.Mirroring.TurnScreenOff;
        _clipboardSync = _settings.Mirroring.ClipboardSync;

        // Assigned after the others so the generated setter's OnThemeChanged
        // is applying the theme that is already loaded — a no-op — rather than
        // a different one mid-construction.
        _theme = Themes.FirstOrDefault(t => t.Theme == _settings.Ui.Theme) ?? Themes[0];
    }


    /// <summary>
    /// Whether this build can forward device audio at all.
    /// </summary>
    /// <remarks>
    /// The setting is still stored and still honoured by the WPF build, so it
    /// is shown rather than hidden — but it is disabled here, with a reason,
    /// because a checkbox that saves a value and changes nothing is worse than
    /// one that admits it is not wired up yet.
    /// </remarks>
    public static bool AudioSupported => ScrcpyServerDeployer.AudioForwardingSupported;

    public static bool ShowAudioNotice => !AudioSupported;

    public static string AudioNotice =>
        "Audio forwarding is not implemented in this build yet. The setting is kept and still applies to the classic Windows build.";

    /// <summary>
    /// Settings take effect on the next mirror start, not on the current one.
    /// </summary>
    /// <remarks>
    /// Resolution, bitrate and codec are all decided when the scrcpy server
    /// launches, so changing them mid-session does nothing until that session
    /// restarts. Saying so beats the user concluding the setting is broken.
    /// </remarks>
    public static string RestartNotice =>
        "Video and mirroring changes apply the next time a device starts mirroring.";

    [RelayCommand]
    private void Save()
    {
        _settings.Video.MaxSize = MaxSize?.Trim() ?? string.Empty;
        _settings.Video.BitRate = BitRate?.Trim() ?? string.Empty;
        _settings.Video.Codec = Codec?.Trim() ?? "h264";
        _settings.Audio.Enabled = AudioEnabled;
        _settings.Mirroring.StayAwake = StayAwake;
        _settings.Mirroring.TurnScreenOff = TurnScreenOff;
        _settings.Mirroring.ClipboardSync = ClipboardSync;
        if (Theme is not null) _settings.Ui.Theme = Theme.Theme;

        _store.Save(_settings);
        Saved = true;
    }
}
