using MirrorHub.Core.Adb;

namespace MirrorHub.Core.Models;

/// <summary>How a first-run check came out.</summary>
public enum SetupStatus
{
    /// <summary>Nothing to do.</summary>
    Ok,

    /// <summary>Works, but something is worth knowing.</summary>
    Warning,

    /// <summary>Mirroring will not work until this is dealt with.</summary>
    Problem,
}

/// <param name="Remedy">What to do about it, or null when there is nothing to do.</param>
public sealed record SetupCheck(string Title, SetupStatus Status, string Detail, string? Remedy = null);

/// <summary>What the first-run check needs to know about this machine.</summary>
/// <param name="ServerJarPath">The bundled scrcpy-server, or null if it is missing.</param>
/// <param name="DecoderProblem">Why FFmpeg could not be prepared, or null.</param>
/// <param name="AdbWorks">Whether adb could be run at all.</param>
/// <param name="Devices">What adb reported, if anything.</param>
/// <param name="Platform">"win" / "mac" / "linux".</param>
/// <param name="CanRecordCombined">
/// Whether several mirrors can be composed into one video. Needs an H.264
/// encoder, which the compact FFmpeg bundled with scrcpy does not have.
/// </param>
/// <param name="CanInspectRecordings">
/// Whether a finished recording can be read back for its duration and a
/// thumbnail. Needs an MP4 demuxer, which that bundle also does not have.
/// </param>
public sealed record SetupFacts(
    string? ServerJarPath,
    string? DecoderProblem,
    bool AdbWorks,
    IReadOnlyList<AndroidDevice> Devices,
    string Platform,
    bool CanRecordCombined = true,
    bool CanInspectRecordings = true);

/// <summary>
/// The first-run check: what is wrong before the user finds out the hard way.
/// </summary>
/// <remarks>
/// Built from facts handed in rather than gathered here, so every combination
/// can be tested — including the ones that need a Linux box with no udev rules
/// and a phone plugged in, which is exactly the situation this exists for and
/// the one hardest to sit in front of.
/// </remarks>
public static class SetupReport
{
    public static IReadOnlyList<SetupCheck> Build(SetupFacts facts)
    {
        var checks = new List<SetupCheck>(4)
        {
            MirroringEngine(facts),
            Decoder(facts),
            Adb(facts),
        };

        var devices = Devices(facts);
        if (devices is not null) checks.Add(devices);

        var recording = Recording(facts);
        if (recording is not null) checks.Add(recording);

        return checks;
    }

    /// <summary>Whether anything at all can be mirrored right now.</summary>
    public static bool IsReady(IReadOnlyList<SetupCheck> checks)
        => checks.All(c => c.Status != SetupStatus.Problem);

    private static SetupCheck MirroringEngine(SetupFacts facts)
        => facts.ServerJarPath is null
            ? new SetupCheck(
                "Mirroring engine",
                SetupStatus.Problem,
                "scrcpy-server is missing from the application's resources.",
                "Run setup-scrcpy.ps1 to download it, then restart MirrorHub.")
            : new SetupCheck("Mirroring engine", SetupStatus.Ok, "scrcpy-server is present.");

    private static SetupCheck Decoder(SetupFacts facts)
        => facts.DecoderProblem is { } problem
            ? new SetupCheck(
                "Video decoder",
                SetupStatus.Problem,
                problem,
                "The FFmpeg libraries ship alongside scrcpy. Run setup-scrcpy.ps1 to restore them.")
            : new SetupCheck("Video decoder", SetupStatus.Ok, "FFmpeg is ready.");

    private static SetupCheck Adb(SetupFacts facts)
        => facts.AdbWorks
            ? new SetupCheck("Android Debug Bridge", SetupStatus.Ok, "adb is working.")
            : new SetupCheck(
                "Android Debug Bridge",
                SetupStatus.Problem,
                "adb could not be started.",
                facts.Platform == "linux"
                    ? "Install it with your package manager, for example:\n\nsudo apt install android-tools-adb"
                    : "adb ships with MirrorHub. Run setup-scrcpy.ps1 to restore it.");

    /// <summary>
    /// Which parts of recording this build can do, when some of it cannot.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nothing when everything works, because a row confirming that every
    /// feature is present is a row nobody needs to read. It appears only when
    /// something is missing, which is the case worth a sentence.
    /// </para>
    /// <para>
    /// A warning rather than a problem, and with an explanation rather than a
    /// remedy: this is a property of the build, not of the machine, so there
    /// is no command that would change it. Saying it here beats a button that
    /// is present everywhere and silently produces nothing on some builds.
    /// </para>
    /// <para>
    /// Silent when the decoder is broken. Everything is unavailable then, and
    /// repeating that underneath the real fault buries it.
    /// </para>
    /// </remarks>
    private static SetupCheck? Recording(SetupFacts facts)
    {
        if (facts.DecoderProblem is not null) return null;
        if (facts.CanRecordCombined && facts.CanInspectRecordings) return null;

        var unavailable = new List<string>(2);
        if (!facts.CanRecordCombined) unavailable.Add("combining several devices into one video");
        if (!facts.CanInspectRecordings) unavailable.Add("durations and thumbnails in the gallery");

        return new SetupCheck(
            "Recording",
            SetupStatus.Warning,
            $"Recording each device works. Not available in this build: {Join(unavailable)}.",
            "This build ships the compact FFmpeg that comes with scrcpy, which decodes "
            + "but does not encode. Recording one device at a time is unaffected — it "
            + "stores the device's own video without re-encoding it.");
    }

    /// <summary>"a", "a and b" — never "a, b".</summary>
    private static string Join(IReadOnlyList<string> parts)
        => parts.Count == 1 ? parts[0] : string.Join(", and ", parts);

    /// <summary>
    /// What adb can see, and why a visible device might still be unusable.
    /// </summary>
    /// <remarks>
    /// No devices is not a problem — plenty of people open the app before
    /// plugging anything in. A device that is visible and refusing to work is,
    /// and it is the case worth explaining: on Linux the cause is a udev rule,
    /// and the phone will never prompt for anything.
    /// </remarks>
    private static SetupCheck? Devices(SetupFacts facts)
    {
        if (!facts.AdbWorks) return null;

        var blocked = facts.Devices
            .FirstOrDefault(d => DeviceAccessHelp.NeedsAttention(d.State));

        if (blocked is not null)
        {
            return new SetupCheck(
                "Devices",
                SetupStatus.Warning,
                DeviceAccessHelp.Describe(blocked.State) ?? $"{blocked.Serial} is not ready.",
                DeviceAccessHelp.Remedy(blocked.State, facts.Platform));
        }

        var online = facts.Devices.Count(d => d.State == DeviceState.Online);

        if (online > 0)
            return new SetupCheck("Devices", SetupStatus.Ok, $"{StatusLabels.Devices(online)} ready to mirror.");

        return new SetupCheck(
            "Devices",
            SetupStatus.Ok,
            "No devices yet.",
            facts.Platform == "linux"
                ? "Plug one in over USB with debugging enabled, or connect over Wi-Fi. "
                  + "If a USB device appears but will not connect, MirrorHub will say what to do."
                : "Plug one in over USB with debugging enabled, or connect over Wi-Fi.");
    }
}
