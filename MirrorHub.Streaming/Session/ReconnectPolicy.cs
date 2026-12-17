namespace MirrorHub.Streaming.Session;

/// <summary>
/// How hard to try when a session drops on its own.
/// </summary>
/// <remarks>
/// Backoff rather than a fixed interval because the two common causes want
/// opposite things. A transient adb hiccup clears in well under a second and
/// wants an immediate retry; a phone that has been unplugged will not come back
/// until someone plugs it in, and hammering <c>adb push</c> at it every 500 ms
/// for the rest of the afternoon — times six devices — is how the adb server
/// ends up wedged.
/// </remarks>
public sealed record ReconnectPolicy
{
    /// <summary>Attempts before giving up. Zero disables reconnect entirely.</summary>
    public int MaxAttempts { get; init; } = 5;

    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(30);
    public double BackoffFactor { get; init; } = 2.0;

    /// <summary>Never reconnect; a dropped session stays dropped.</summary>
    public static ReconnectPolicy None { get; } = new() { MaxAttempts = 0 };

    public static ReconnectPolicy Default { get; } = new();

    /// <summary>
    /// Delay before <paramref name="attempt"/>, counting from 1.
    /// </summary>
    public TimeSpan DelayFor(int attempt)
    {
        if (attempt <= 1) return InitialDelay;

        // Computed in ticks as a double: multiplying a TimeSpan repeatedly
        // overflows well before MaxDelay would have clamped it.
        var ticks = InitialDelay.Ticks * Math.Pow(BackoffFactor, attempt - 1);
        if (double.IsNaN(ticks) || ticks >= MaxDelay.Ticks) return MaxDelay;

        return TimeSpan.FromTicks((long)ticks);
    }
}
