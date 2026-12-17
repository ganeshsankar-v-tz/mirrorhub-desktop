using MirrorHub.Core.Settings;

namespace MirrorHub.App;

/// <summary>
/// The Wi-Fi addresses this computer has connected to before.
///
/// Pairing is remembered by adb, but the *address* was not remembered by
/// anything: reconnecting to a device you had already paired meant finding its
/// IP again — on the phone, in Wireless debugging — and typing it back in.
/// The one fact the application was in the best position to know was the one
/// it made the user look up.
/// </summary>
public static class RecentConnections
{
    /// <summary>
    /// How many to keep.
    ///
    /// Short on purpose. A recents list long enough to need scanning is a list
    /// people stop scanning, and an address used months ago is more likely to
    /// have been reassigned by DHCP than to still be right.
    /// </summary>
    public const int Limit = 8;

    /// <summary>
    /// Records a successful connection, newest first.
    ///
    /// Only successes. Remembering an address that failed would offer it back
    /// with the same confidence as one that worked, and the most common reason
    /// for failure is a typo.
    /// </summary>
    public static List<RecentConnection> Remember(
        IEnumerable<RecentConnection> existing,
        string hostPort,
        string? name,
        DateTime now)
    {
        var list = existing
            .Where(r => !string.Equals(r.HostPort, hostPort, StringComparison.OrdinalIgnoreCase))
            .ToList();

        list.Insert(0, new RecentConnection
        {
            HostPort = hostPort,
            // A name already known is kept when this connection does not carry
            // one, because an address that once had a name does not stop
            // deserving it just because adb is slower than the dialog.
            Name = string.IsNullOrWhiteSpace(name)
                ? existing.FirstOrDefault(r =>
                      string.Equals(r.HostPort, hostPort, StringComparison.OrdinalIgnoreCase))?.Name
                : name,
            LastUsed = now,
        });

        return list.Take(Limit).ToList();
    }

    public static List<RecentConnection> Forget(
        IEnumerable<RecentConnection> existing, string hostPort) =>
        existing
            .Where(r => !string.Equals(r.HostPort, hostPort, StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>
    /// "Pixel 8 · 192.168.1.42:5555", or just the address.
    ///
    /// The address is always shown even when a name is known: two phones on a
    /// desk can have the same model name, and the address is the thing that
    /// actually identifies which one this is.
    /// </summary>
    public static string Describe(RecentConnection r) =>
        string.IsNullOrWhiteSpace(r.Name) ? r.HostPort : $"{r.Name} · {r.HostPort}";

    /// <summary>
    /// "just now", "2 hours ago", "3 days ago".
    ///
    /// Relative rather than a timestamp, because the question a recents list
    /// answers is "is this still likely to be right", and an address from
    /// three weeks ago probably is not.
    /// </summary>
    public static string LastUsedText(RecentConnection r, DateTime now)
    {
        var age = now - r.LastUsed;

        if (age < TimeSpan.FromMinutes(2)) return "just now";
        if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes} minutes ago";
        if (age < TimeSpan.FromHours(2)) return "an hour ago";
        if (age < TimeSpan.FromDays(1)) return $"{(int)age.TotalHours} hours ago";
        if (age < TimeSpan.FromDays(2)) return "yesterday";

        return $"{(int)age.TotalDays} days ago";
    }
}
