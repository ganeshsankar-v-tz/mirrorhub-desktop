namespace MirrorHub.Core.Models;

/// <summary>
/// Narrowing a device list by what the user typed.
/// </summary>
/// <remarks>
/// <para>
/// A bench of twenty is a scrolling list, and scrolling to find the phone you
/// are already holding is the thing that wears people down. This is the rule
/// for which devices a query keeps.
/// </para>
/// <para>
/// Every field a person might know the device by is searched: the alias they
/// gave it, the model the manufacturer gave it, and the serial adb reports.
/// Someone reading a label on the back of a handset is looking at a serial;
/// someone thinking about "the old Samsung" is not.
/// </para>
/// </remarks>
public static class DeviceFilter
{
    /// <summary>
    /// Whether <paramref name="query"/> matches a device.
    /// </summary>
    /// <param name="alias">
    /// The name the user gave it, if any. Searched first because it is the
    /// name they chose.
    /// </param>
    /// <remarks>
    /// Substring rather than prefix, and case-insensitive. A serial is a long
    /// opaque string and the memorable part is rarely at the front — people
    /// type the last four characters off a label.
    /// </remarks>
    public static bool Matches(string? query, string serial, string? model = null, string? alias = null)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;

        var needle = query.Trim();

        return Contains(alias, needle)
            || Contains(model, needle)
            || Contains(serial, needle);
    }

    /// <summary>
    /// The devices a query keeps, in their original order.
    /// </summary>
    /// <param name="describe">
    /// Given a serial, the alias and model to search alongside it. Injected
    /// because where a device's name comes from is the shell's business —
    /// settings, an override, or nothing at all.
    /// </param>
    /// <remarks>
    /// Order is preserved rather than ranked by how well each matched.
    /// Filtering a list people have learned the shape of should remove rows,
    /// not rearrange the ones that remain.
    /// </remarks>
    public static IReadOnlyList<T> Apply<T>(
        IEnumerable<T> devices,
        string? query,
        Func<T, (string Serial, string? Model, string? Alias)> describe)
    {
        if (string.IsNullOrWhiteSpace(query)) return devices.ToList();

        return devices
            .Where(device =>
            {
                var (serial, model, alias) = describe(device);
                return Matches(query, serial, model, alias);
            })
            .ToList();
    }

    /// <summary>
    /// What to say when a filter has hidden everything.
    /// </summary>
    /// <remarks>
    /// An empty list under a search box is ambiguous: it reads equally as "no
    /// devices are connected" and "your search matched nothing", and those
    /// need opposite reactions. Naming the query settles it.
    /// </remarks>
    public static string DescribeEmpty(string? query, int totalDevices)
    {
        if (string.IsNullOrWhiteSpace(query))
            return "No devices. Plug one in, or connect over Wi-Fi.";

        return totalDevices == 0
            ? "No devices. Plug one in, or connect over Wi-Fi."
            : $"No device matches “{query.Trim()}”. {StatusLabels.Devices(totalDevices)} connected.";
    }

    private static bool Contains(string? haystack, string needle)
        => haystack is not null
           && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);
}
