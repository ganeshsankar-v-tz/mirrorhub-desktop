using MirrorHub.Core.Settings;

namespace MirrorHub.Core.Models;

/// <summary>
/// Where recordings go and what they are called.
/// </summary>
/// <remarks>
/// Shared so the two shells write into the same folder under the same naming
/// scheme. The gallery groups by name, so a shell that names files differently
/// would list its own recordings as unrelated to everyone else's — and a
/// configured output folder honoured by one build and ignored by the other is
/// the kind of difference nobody reports, they just lose files.
/// </remarks>
public static class RecordingPaths
{
    /// <summary>
    /// The configured output folder, or Videos/MirrorHub when none is set.
    /// </summary>
    public static string Folder(RecordingSettings settings)
        => string.IsNullOrWhiteSpace(settings.OutputFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "MirrorHub")
            : settings.OutputFolder;

    /// <summary>
    /// The file a new per-device recording starts at.
    /// </summary>
    /// <param name="displayName">
    /// The device's name if it has one, else its serial. Sanitised, because a
    /// model name can contain a slash and a serial can contain a colon — both
    /// of which end a path early rather than failing outright.
    /// </param>
    public static string ForDevice(RecordingSettings settings, string displayName, DateTime? now = null)
        => Path.Combine(
            Folder(settings),
            Sanitize($"{displayName}_{(now ?? DateTime.Now):yyyyMMdd_HHmmss}") + ".mp4");

    /// <summary>
    /// The file a whole-grid recording starts at. Same folder, so the gallery
    /// lists them alongside the per-device ones.
    /// </summary>
    public static string ForAllDevices(RecordingSettings settings, DateTime? now = null)
        => Path.Combine(
            Folder(settings),
            Sanitize($"AllDevices_{(now ?? DateTime.Now):yyyyMMdd_HHmmss}") + ".mp4");

    /// <summary>
    /// Characters a recording's name may not contain, on any platform we ship
    /// to.
    /// </summary>
    /// <remarks>
    /// Deliberately a fixed set rather than <see cref="Path.GetInvalidFileNameChars"/>,
    /// which differs per platform: on macOS and Linux it is only <c>/</c> and
    /// NUL, so a Wi-Fi serial like <c>192.168.1.5:5555</c> would keep its colon
    /// and produce a file that is perfectly legal there and unopenable the
    /// moment it is copied to Windows, put in a zip, or written to a shared
    /// drive. Recordings get moved between machines, so the name has to be
    /// valid everywhere rather than merely here.
    /// </remarks>
    private const char Backslash = (char)92;

    private static readonly char[] Reserved =
        { '<', '>', ':', '"', '/', Backslash, '|', '?', '*' };

    /// <summary>
    /// Replaces what a file name cannot hold.
    /// </summary>
    /// <remarks>
    /// Underscores rather than removal, so two devices whose names differ only
    /// in punctuation do not collapse onto the same file and overwrite each
    /// other.
    /// </remarks>
    public static string Sanitize(string name)
    {
        var cleaned = new string(name
            .Select(c => Reserved.Contains(c) || char.IsControl(c) ? '_' : c)
            .ToArray())
            .Trim();

        // Trailing dots and spaces are legal on Unix and silently stripped by
        // Windows, which turns "name ." and "name" into the same file.
        cleaned = cleaned.TrimEnd('.', ' ');

        return cleaned.Length == 0 ? "recording" : cleaned;
    }
}
