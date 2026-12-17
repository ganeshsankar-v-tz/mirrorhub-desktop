namespace MirrorHub.Core.Models;

/// <summary>
/// What a device is doing, as the interface needs to describe it.
///
/// Wider than <see cref="DeviceState"/>, which only knows what adb reports.
/// A device that adb calls Online may be idle, starting, mirroring, recording
/// or wedged, and those are different things to a person looking at a bench of
/// phones.
/// </summary>
public enum DeviceStatus
{
    /// <summary>Discovery is running and this device has not resolved yet.</summary>
    Detecting,

    /// <summary>adb can talk to it. Idle.</summary>
    Connected,

    /// <summary>scrcpy has been launched; no window yet.</summary>
    Starting,

    /// <summary>Live on the stage.</summary>
    Mirroring,

    /// <summary>Mirroring, and writing a file.</summary>
    Recording,

    /// <summary>Recording, held.</summary>
    Paused,

    /// <summary>Started, but no frames have arrived. A real state, not a long Starting.</summary>
    Stalled,

    /// <summary>Present, but this computer has not been authorised on the phone.</summary>
    Unauthorized,

    /// <summary>Present, but this computer is not permitted to talk to it.</summary>
    NoPermissions,

    /// <summary>Listed by adb but unusable.</summary>
    Offline,

    /// <summary>The mirror could not start, or exited unexpectedly.</summary>
    Failed,

    /// <summary>Was here, now gone.</summary>
    Disconnected,
}

/// <summary>How urgent a status is, which drives which status colour it takes.</summary>
public enum StatusSeverity { Neutral, Info, Success, Warning, Danger }

/// <summary>
/// The shape drawn for a status.
///
/// This is the cue that survives greyscale, a monochrome printout, and forced
/// colours — the colour and the word are the other two. Several statuses share
/// a shape where they are genuinely the same kind of thing (Recording is
/// Mirroring that is also writing a file); the word separates those.
/// </summary>
public enum StatusShape
{
    /// <summary>Filled disc. Present and idle.</summary>
    Dot,

    /// <summary>Disc inside a ring. Live.</summary>
    RingedDot,

    /// <summary>Two bars. Held.</summary>
    Pause,

    /// <summary>Hollow ring. Unusable.</summary>
    Ring,

    /// <summary>Triangle with an exclamation. Needs the user to do something.</summary>
    Warning,

    /// <summary>Half-filled disc. Partly working.</summary>
    Half,

    /// <summary>Three dots. Something is in flight.</summary>
    Progress,

    /// <summary>Cross. It failed.</summary>
    Cross,
}

public static class DeviceStatusInfo
{
    /// <summary>
    /// The word shown beside the shape. Never omitted: a coloured dot on its
    /// own is the thing this whole type exists to stop.
    /// </summary>
    public static string Word(this DeviceStatus status) => status switch
    {
        DeviceStatus.Detecting => "Detecting…",
        DeviceStatus.Connected => "Connected",
        DeviceStatus.Starting => "Starting mirror…",
        DeviceStatus.Mirroring => "Mirroring",
        DeviceStatus.Recording => "Recording",
        DeviceStatus.Paused => "Paused",
        DeviceStatus.Stalled => "No video yet",
        DeviceStatus.Unauthorized => "Unauthorized",
        DeviceStatus.Offline => "Offline",
        DeviceStatus.Failed => "Mirror failed",
        DeviceStatus.Disconnected => "Disconnected",
        _ => status.ToString(),
    };

    public static StatusSeverity Severity(this DeviceStatus status) => status switch
    {
        DeviceStatus.Detecting => StatusSeverity.Info,
        DeviceStatus.Connected => StatusSeverity.Success,
        DeviceStatus.Starting => StatusSeverity.Info,
        DeviceStatus.Mirroring => StatusSeverity.Success,
        DeviceStatus.Recording => StatusSeverity.Danger,
        DeviceStatus.Paused => StatusSeverity.Warning,
        DeviceStatus.Stalled => StatusSeverity.Warning,
        DeviceStatus.Unauthorized => StatusSeverity.Warning,
        DeviceStatus.Offline => StatusSeverity.Danger,
        DeviceStatus.Failed => StatusSeverity.Danger,
        DeviceStatus.Disconnected => StatusSeverity.Neutral,
        _ => StatusSeverity.Neutral,
    };

    public static StatusShape Shape(this DeviceStatus status) => status switch
    {
        DeviceStatus.Detecting => StatusShape.Progress,
        DeviceStatus.Connected => StatusShape.Dot,
        DeviceStatus.Starting => StatusShape.Progress,
        DeviceStatus.Mirroring => StatusShape.RingedDot,
        DeviceStatus.Recording => StatusShape.RingedDot,
        DeviceStatus.Paused => StatusShape.Pause,
        DeviceStatus.Stalled => StatusShape.Half,
        DeviceStatus.Unauthorized => StatusShape.Warning,
        DeviceStatus.Offline => StatusShape.Ring,
        DeviceStatus.Failed => StatusShape.Cross,
        DeviceStatus.Disconnected => StatusShape.Ring,
        _ => StatusShape.Ring,
    };

    /// <summary>
    /// What adb alone can tell us. Session states — starting, mirroring,
    /// recording — are layered on by whoever owns the session.
    /// </summary>
    public static DeviceStatus From(DeviceState state) => state switch
    {
        DeviceState.Online => DeviceStatus.Connected,
        DeviceState.Unauthorized => DeviceStatus.Unauthorized,
        DeviceState.Offline => DeviceStatus.Offline,
        _ => DeviceStatus.Detecting,
    };

    /// <summary>
    /// The full sentence a screen reader reads, and the tooltip a pointer user
    /// gets. Says what to do where there is something to do, because a status
    /// nobody can act on is just an obstacle.
    /// </summary>
    public static string Explain(this DeviceStatus status) => status switch
    {
        DeviceStatus.Unauthorized =>
            "Unauthorized — this computer hasn't been authorised on the phone. " +
            "Unlock it and tap Allow.",
        DeviceStatus.Offline =>
            "Offline — adb can see the device but cannot talk to it.",
        DeviceStatus.Stalled =>
            "No video yet — the device connected but hasn't sent a frame.",
        DeviceStatus.Failed =>
            "Mirror failed — scrcpy exited before the stream started.",
        DeviceStatus.Disconnected =>
            "Disconnected — the device is no longer attached.",
        _ => status.Word(),
    };
}
