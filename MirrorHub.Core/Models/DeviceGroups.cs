using MirrorHub.Core.Settings;

namespace MirrorHub.Core.Models;

/// <summary>
/// Named sets of devices, and what may be done to them.
/// </summary>
/// <remarks>
/// <para>
/// A bench is rarely one fleet. "The Samsungs", "the tablets", "the ones on
/// the current release" — a group is a filter someone got tired of retyping,
/// and it is stored in settings rather than being a view state so that it
/// survives a restart.
/// </para>
/// <para>
/// Here rather than in a shell because it was in one, and the other silently
/// ignored it: a setting that one build writes and the other drops is worse
/// than one neither supports, because the user cannot tell which is which.
/// </para>
/// </remarks>
public static class DeviceGroups
{
    /// <summary>
    /// Creates or replaces a group.
    /// </summary>
    /// <returns>False when there was nothing to store.</returns>
    /// <remarks>
    /// An empty group is not stored. It cannot be selected, cannot be
    /// mirrored, and reads in the list as a group whose devices have all been
    /// unplugged — which is a different thing entirely and would be a lie.
    /// </remarks>
    public static bool Save(IList<DeviceGroup> groups, string? name, IEnumerable<string> serials)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return false;

        var members = serials
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (members.Count == 0) return false;

        var existing = Find(groups, trimmed);

        // Replaced rather than merged. "Save this selection as Tablets" means
        // the selection, and quietly keeping a device the user just removed
        // from it is the more surprising of the two readings.
        if (existing is not null) existing.Serials = members;
        else groups.Add(new DeviceGroup { Name = trimmed, Serials = members });

        return true;
    }

    /// <summary>Removes a group by name. Returns whether one went.</summary>
    public static bool Delete(IList<DeviceGroup> groups, string? name)
    {
        var existing = Find(groups, name);
        return existing is not null && groups.Remove(existing);
    }

    /// <summary>The group with this name, or null. Case-insensitive.</summary>
    public static DeviceGroup? Find(IList<DeviceGroup> groups, string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return null;

        return groups.FirstOrDefault(g => g.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The members of a group that are actually present.
    /// </summary>
    /// <remarks>
    /// Order follows <paramref name="present"/>, not the group, so a filtered
    /// list keeps the shape the user has learned rather than being reordered
    /// by which group they picked.
    /// </remarks>
    public static IReadOnlyList<string> MembersPresent(
        DeviceGroup? group, IEnumerable<string> present)
    {
        if (group is null) return present.ToList();

        var members = group.Serials.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return present.Where(members.Contains).ToList();
    }

    /// <summary>
    /// How a group reads in a list: its name, and how much of it is here.
    /// </summary>
    /// <remarks>
    /// The count matters more than it looks. A group of six showing one device
    /// means five are unplugged, and a user who cannot see that will conclude
    /// the group is broken rather than the bench incomplete.
    /// </remarks>
    public static string Describe(DeviceGroup group, IEnumerable<string> present)
    {
        var here = MembersPresent(group, present).Count;
        var total = group.Serials.Count;

        if (total == 0) return group.Name;

        return here == total
            ? $"{group.Name} · {StatusLabels.Devices(total)}"
            : $"{group.Name} · {here} of {total} here";
    }
}
