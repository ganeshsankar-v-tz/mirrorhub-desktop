using MirrorHub.Core.Access;
using MirrorHub.Core.Settings;

namespace MirrorHub.Core.Scrcpy;

public sealed class ScrcpyOptions
{
    public string? MaxSize { get; init; }      // e.g. "1280"
    public string? VideoBitRate { get; init; } // e.g. "8M"
    public string? VideoCodec { get; init; }   // h264, h265, av1
    public bool NoAudio { get; init; }
    public bool NoControl { get; init; }
    public bool StayAwake { get; init; }
    public bool TurnScreenOff { get; init; }
    public bool NoClipboardAutosync { get; init; }

    public IEnumerable<string> ToArgs()
    {
        if (!string.IsNullOrWhiteSpace(MaxSize))      { yield return "--max-size";       yield return MaxSize!; }
        if (!string.IsNullOrWhiteSpace(VideoBitRate)) { yield return "--video-bit-rate"; yield return VideoBitRate!; }
        if (!string.IsNullOrWhiteSpace(VideoCodec))   { yield return "--video-codec";    yield return VideoCodec!; }
        if (NoAudio)             yield return "--no-audio";
        if (NoControl)           yield return "--no-control";
        if (StayAwake)           yield return "--stay-awake";
        if (TurnScreenOff)       yield return "--turn-screen-off";
        if (NoClipboardAutosync) yield return "--no-clipboard-autosync";
    }

    /// <summary>
    /// The encoding half of these options, for the headless recorder.
    ///
    /// Screen-behaviour flags (stay awake, turn screen off, clipboard sync) are
    /// deliberately left out: the recorder is a *second* scrcpy session on a
    /// phone the live mirror is already driving, and repeating device-wide
    /// state changes there would have the two sessions fight over them. What
    /// does carry over is everything that decides what the file looks like —
    /// which used to be ignored entirely, so a user who set 720p/4M to keep
    /// recordings small still got native-resolution files.
    /// </summary>
    public IEnumerable<string> ToRecordingArgs()
    {
        if (!string.IsNullOrWhiteSpace(MaxSize))      { yield return "--max-size";       yield return MaxSize!; }
        if (!string.IsNullOrWhiteSpace(VideoBitRate)) { yield return "--video-bit-rate"; yield return VideoBitRate!; }
        if (!string.IsNullOrWhiteSpace(VideoCodec))   { yield return "--video-codec";    yield return VideoCodec!; }
        if (NoAudio)                                    yield return "--no-audio";
    }

    /// <summary>Convenience factory from persisted user settings.</summary>
    public static ScrcpyOptions FromSettings(MirrorHubSettings s) => FromSettings(s, serial: null);

    /// <summary>
    /// Same as <see cref="FromSettings(MirrorHubSettings)"/> but applies any
    /// per-device override registered under <paramref name="serial"/>. Empty
    /// override fields inherit the global values.
    /// </summary>
    public static ScrcpyOptions FromSettings(MirrorHubSettings s, string? serial)
    {
        DeviceOverride? ov = null;
        if (!string.IsNullOrWhiteSpace(serial))
            s.DeviceOverrides.TryGetValue(serial!, out ov);

        return new ScrcpyOptions
        {
            MaxSize             = Pick(ov?.MaxSize, s.Video.MaxSize),
            VideoBitRate        = Pick(ov?.BitRate, s.Video.BitRate),
            VideoCodec          = Pick(ov?.Codec,   s.Video.Codec),
            NoAudio             = !s.Audio.Enabled,
            StayAwake           = s.Mirroring.StayAwake,
            TurnScreenOff       = s.Mirroring.TurnScreenOff,
            NoClipboardAutosync = !s.Mirroring.ClipboardSync,
        };
    }

    private static string? Pick(string? overrideValue, string? globalValue)
        => string.IsNullOrWhiteSpace(overrideValue) ? globalValue : overrideValue;

    /// <summary>
    /// Returns a copy with a different <see cref="MaxSize"/>. Empty/whitespace
    /// clears the value (device native resolution).
    /// </summary>
    public ScrcpyOptions WithMaxSize(string? maxSize) => new()
    {
        MaxSize             = string.IsNullOrWhiteSpace(maxSize) ? null : maxSize!.Trim(),
        VideoBitRate        = VideoBitRate,
        VideoCodec          = VideoCodec,
        NoAudio             = NoAudio,
        NoControl           = NoControl,
        StayAwake           = StayAwake,
        TurnScreenOff       = TurnScreenOff,
        NoClipboardAutosync = NoClipboardAutosync,
    };

    /// <summary>
    /// Returns a copy with input control allowed or refused. scrcpy decides
    /// this at session start too, so view-only is a restart rather than a live
    /// toggle — the same trade as audio.
    /// </summary>
    public ScrcpyOptions WithControl(bool enabled) => new()
    {
        MaxSize             = MaxSize,
        VideoBitRate        = VideoBitRate,
        VideoCodec          = VideoCodec,
        NoAudio             = NoAudio,
        NoControl           = !enabled,
        StayAwake           = StayAwake,
        TurnScreenOff       = TurnScreenOff,
        NoClipboardAutosync = NoClipboardAutosync,
    };

    /// <summary>
    /// Returns a copy with audio forwarding switched on or off. scrcpy decides
    /// this when the session starts, so changing it means restarting the mirror
    /// — there is no live mute to toggle.
    /// </summary>
    public ScrcpyOptions WithAudio(bool enabled) => new()
    {
        MaxSize             = MaxSize,
        VideoBitRate        = VideoBitRate,
        VideoCodec          = VideoCodec,
        NoAudio             = !enabled,
        NoControl           = NoControl,
        StayAwake           = StayAwake,
        TurnScreenOff       = TurnScreenOff,
        NoClipboardAutosync = NoClipboardAutosync,
    };
}