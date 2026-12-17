namespace MirrorHub.Core.Settings;

public sealed class MirrorHubSettings
{
    public VideoSettings Video { get; set; } = new();
    public AudioSettings Audio { get; set; } = new();
    public RecordingSettings Recording { get; set; } = new();
    public MirroringSettings Mirroring { get; set; } = new();
    public UiSettings Ui { get; set; } = new();

    /// <summary>Set to true after the first-run welcome wizard completes.</summary>
    public bool FirstRunCompleted { get; set; }

    /// <summary>Serial → user-provided friendly name. Missing = show device.Model.</summary>
    public Dictionary<string, string> DeviceAliases { get; set; } = new();

    /// <summary>Serial → per-device video overrides. Null fields inherit from Video.</summary>
    public Dictionary<string, DeviceOverride> DeviceOverrides { get; set; } = new();

    /// <summary>Saved workspace layout presets.</summary>
    public List<WorkspacePreset> Presets { get; set; } = new();

    /// <summary>
    /// Wi-Fi addresses connected to before, newest first.
    ///
    /// adb remembers the pairing but nothing remembered the address, so
    /// reconnecting to an already-paired device meant looking its IP up on the
    /// phone again and typing it back in.
    /// </summary>
    public List<RecentConnection> RecentConnections { get; set; } = new();

    /// <summary>
    /// Named sets of devices. Distinct from a workspace preset: a preset also
    /// carries view mode and column count and is about restoring a *layout*,
    /// whereas a group is just "these phones" — the test rack, the Android 13
    /// shelf — and stays useful however you happen to be viewing them.
    /// </summary>
    public List<DeviceGroup> DeviceGroups { get; set; } = new();
}

/// <summary>One Wi-Fi address this computer has connected to.</summary>
public sealed class RecentConnection
{
    /// <summary>Normalised "host:port", as adb wants it.</summary>
    public string HostPort { get; set; } = "";

    /// <summary>The device's name when it was last seen, if it was seen.</summary>
    public string? Name { get; set; }

    public DateTime LastUsed { get; set; } = DateTime.Now;
}

/// <summary>A named set of device serials.</summary>
public sealed class DeviceGroup
{
    public string Name { get; set; } = "";
    public List<string> Serials { get; set; } = new();
}

public sealed class WorkspacePreset
{
    public string Name { get; set; } = "";
    public ViewMode ViewMode { get; set; } = ViewMode.Grid;
    public int GridColumns { get; set; } = 0;
    public List<string> DeviceSerials { get; set; } = new();
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// Per-device override of the global video settings. Any null / empty field
/// falls back to the global value at mirror-start time.
/// </summary>
public sealed class DeviceOverride
{
    public string? MaxSize { get; set; }
    public string? BitRate { get; set; }
    public string? Codec { get; set; }

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(MaxSize) &&
        string.IsNullOrWhiteSpace(BitRate) &&
        string.IsNullOrWhiteSpace(Codec);
}

public enum ViewMode { Grid, Tabs }

public sealed class UiSettings
{
    public ViewMode ViewMode { get; set; } = ViewMode.Grid;

    /// <summary>0 = auto (width-aware). Otherwise fixed 1..6.</summary>
    public int GridColumns { get; set; } = 0;

    /// <summary>
    /// User-defined tile order (device serials, most recent drag-drop first).
    /// Serials not in the list appear after those that are, in adb-detection order.
    /// </summary>
    public List<string> TileOrder { get; set; } = new();

    /// <summary>
    /// Last window placement, so MirrorHub reopens where it was left rather
    /// than at a fixed size in the middle of the primary monitor every time.
    /// Null until the first clean exit; restored only if it still lands on a
    /// monitor that exists (see MainWindow.RestoreWindowPlacement).
    /// </summary>
    public WindowPlacement? Window { get; set; }

    /// <summary>
    /// Multiplier applied to every interface text size. 1.0 is the designed
    /// size; the picker offers 1.0 / 1.15 / 1.3. Exists because the smallest
    /// labels are 11px, which is hard to read on a high-resolution display at
    /// 100% scaling, and the app had no way to make them bigger.
    ///
    /// Clamped on load — a hand-edited settings file must not be able to make
    /// the interface unusable in either direction.
    /// </summary>
    public double TextScale { get; set; } = 1.0;

    /// <summary>The stored scale, forced into a range the layout survives.</summary>
    public double SafeTextScale => Math.Clamp(TextScale, 1.0, 1.5);

    /// <summary>Which colour palette to load. Dark is the original look.</summary>
    public AppTheme Theme { get; set; } = AppTheme.Light;
}

/// <summary>
/// The colour palettes MirrorHub ships. <see cref="System"/> follows the
/// Windows app-theme preference, which is what a user who has set their whole
/// desktop to light usually expects an app to respect.
/// </summary>
public enum AppTheme
{
    Dark,
    Light,
    Nordic,
    Cyberpunk,
    System,
}

/// <summary>Saved size and position of the main window, in DIPs.</summary>
public sealed class WindowPlacement
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }

    /// <summary>
    /// Whether the window was maximised. The Left/Top/Width/Height above stay
    /// the *restored* bounds in that case, so un-maximising still works.
    /// </summary>
    public bool Maximized { get; set; }
}

public sealed class VideoSettings
{
    /// <summary>Max side of the video (px). Empty = device native.</summary>
    public string MaxSize { get; set; } = "1600";

    /// <summary>Encoder bitrate. e.g. "8M", "4M", "12M".</summary>
    public string BitRate { get; set; } = "8M";

    /// <summary>h264 | h265 | av1</summary>
    public string Codec { get; set; } = "h264";
}

public sealed class AudioSettings
{
    public bool Enabled { get; set; } = true;
}

public sealed class RecordingSettings
{
    /// <summary>Empty = %USERPROFILE%\Videos\MirrorHub.</summary>
    public string OutputFolder { get; set; } = "";

    /// <summary>
    /// Record the microphone into the combined "record all devices" video.
    ///
    /// Off by default, and deliberately so: a screen recorder that takes the
    /// room's audio without being asked is a surprise nobody should get from a
    /// default. It applies from the start of a recording, because the MP4's
    /// audio track has to exist from the first frame.
    /// </summary>
    public bool VoiceOver { get; set; }
}


public sealed class MirroringSettings
{
    /// <summary>
    /// Sync clipboard between PC and phone in both directions (scrcpy default).
    /// When false, MirrorHub passes <c>--no-clipboard-autosync</c>.
    /// </summary>
    public bool ClipboardSync { get; set; } = true;

    /// <summary>Keep the phone awake for the duration of the mirror.</summary>
    public bool StayAwake { get; set; } = true;

    /// <summary>
    /// Turn the device screen off while mirroring (privacy). Passes
    /// <c>--turn-screen-off</c> to scrcpy.
    /// </summary>
    public bool TurnScreenOff { get; set; } = false;
}