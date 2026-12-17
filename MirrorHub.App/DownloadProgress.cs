namespace MirrorHub.App;

/// <summary>
/// What a download is doing, in words.
///
/// "24.1 MB of 48.0 MB (50%)" answers how far, and not the question people
/// actually have while watching a progress bar, which is how long. A bar that
/// does not say how long is a bar people sit and watch.
/// </summary>
public static class DownloadProgress
{
    /// <summary>
    /// "24.1 MB of 48.0 MB · 2.1 MB/s · about 11 seconds left".
    ///
    /// Parts are dropped rather than guessed: an unknown total means no
    /// percentage and no estimate, and the first moments of a download have no
    /// meaningful rate at all.
    /// </summary>
    public static string Describe(long received, long total, TimeSpan elapsed)
    {
        var parts = new List<string>(3);

        parts.Add(total > 0
            ? $"{Bytes(received)} of {Bytes(total)}"
            : $"{Bytes(received)} downloaded");

        var rate = RateBytesPerSecond(received, elapsed);
        if (rate is { } bps) parts.Add($"{Bytes((long)bps)}/s");

        if (Remaining(received, total, elapsed) is { } left)
            parts.Add($"about {Duration(left)} left");

        return string.Join(" · ", parts);
    }

    /// <summary>
    /// Average rate over the whole download, not the instantaneous one.
    ///
    /// Instantaneous rate jitters by a factor of several between reads, so an
    /// estimate built on it swings between "3 seconds" and "2 minutes" while
    /// the user watches — which is worse than no estimate, because it looks
    /// like the download itself is unstable.
    ///
    /// Null for the first second, when there is not yet enough to average.
    /// </summary>
    public static double? RateBytesPerSecond(long received, TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.FromSeconds(1) || received <= 0) return null;

        return received / elapsed.TotalSeconds;
    }

    /// <summary>How much longer, or null when that cannot honestly be said.</summary>
    public static TimeSpan? Remaining(long received, long total, TimeSpan elapsed)
    {
        if (total <= 0 || received >= total) return null;

        var rate = RateBytesPerSecond(received, elapsed);
        if (rate is not { } bps || bps <= 0) return null;

        return TimeSpan.FromSeconds((total - received) / bps);
    }

    /// <summary>
    /// Rounded to something a person would say. Nobody needs "about 1 minute
    /// and 47 seconds left" for a download.
    /// </summary>
    public static string Duration(TimeSpan span)
    {
        if (span < TimeSpan.FromSeconds(5)) return "a few seconds";
        if (span < TimeSpan.FromMinutes(1)) return $"{(int)Math.Ceiling(span.TotalSeconds / 5) * 5} seconds";
        if (span < TimeSpan.FromMinutes(2)) return "a minute";
        if (span < TimeSpan.FromHours(1)) return $"{(int)Math.Ceiling(span.TotalMinutes)} minutes";

        return "over an hour";
    }

    public static string Bytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024L * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} GB",
    };
}

/// <summary>
/// What the user would lose if MirrorHub closed right now.
///
/// The installer closes the application. Nothing checked what that would
/// interrupt, so pressing "Run installer" during a recording ended it — and a
/// recording is the one thing here that cannot be reproduced by doing it
/// again.
/// </summary>
public static class WorkInProgress
{
    /// <summary>
    /// A warning naming what is running, or null when nothing is.
    ///
    /// Recordings first and named individually: a mirror can be restarted in
    /// seconds, and footage cannot be recovered at all.
    /// </summary>
    public static string? Describe(
        IReadOnlyList<string> recordingDevices, int mirrorCount)
    {
        if (recordingDevices.Count == 0 && mirrorCount == 0) return null;

        var parts = new List<string>(2);

        if (recordingDevices.Count > 0)
            parts.Add(recordingDevices.Count == 1
                ? $"{recordingDevices[0]} is still recording"
                : $"{recordingDevices.Count} devices are still recording: " +
                  string.Join(", ", recordingDevices));

        if (mirrorCount > 0)
            parts.Add(mirrorCount == 1 ? "1 mirror is open" : $"{mirrorCount} mirrors are open");

        return string.Join(", and ", parts) + ".";
    }

    /// <summary>
    /// True when the interruption is worth blocking on rather than mentioning.
    ///
    /// Losing a mirror costs seconds. Losing a recording costs whatever was
    /// being recorded, so only that gets to interrupt.
    /// </summary>
    public static bool IsUnrecoverable(IReadOnlyList<string> recordingDevices) =>
        recordingDevices.Count > 0;
}
