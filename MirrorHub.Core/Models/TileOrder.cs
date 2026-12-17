namespace MirrorHub.Core.Models;

/// <summary>
/// The order tiles appear in, and how dragging one changes it.
/// </summary>
/// <remarks>
/// <para>
/// A bench of phones has a physical arrangement, and the grid is worth
/// matching to it — otherwise every glance costs a moment working out which
/// tile is which. adb returns devices in its own order, which changes as
/// things are plugged and unplugged, so the arrangement has to be remembered
/// separately.
/// </para>
/// <para>
/// The saved order is a preference, not a contract: it names devices that may
/// not be present, and devices may be present that it does not name. Both are
/// ordinary, so neither is an error.
/// </para>
/// </remarks>
public static class TileOrder
{
    /// <summary>
    /// Arranges <paramref name="serials"/> by a remembered order.
    /// </summary>
    /// <remarks>
    /// Anything the saved order does not mention keeps its original relative
    /// position, after the ones it does. A device plugged in for the first time
    /// should appear at the end rather than somewhere arbitrary.
    /// </remarks>
    public static IReadOnlyList<string> Arrange(
        IEnumerable<string> serials,
        IReadOnlyList<string>? savedOrder)
    {
        var present = serials.ToList();

        if (savedOrder is null || savedOrder.Count == 0) return present;

        var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < savedOrder.Count; i++) rank.TryAdd(savedOrder[i], i);

        // OrderBy is stable, so unranked devices keep the order they arrived in
        // rather than being shuffled among themselves.
        return present
            .OrderBy(serial => rank.TryGetValue(serial, out var i) ? i : int.MaxValue)
            .ToList();
    }

    /// <summary>
    /// Where a tile dropped onto another should land.
    /// </summary>
    /// <param name="serials">The current order.</param>
    /// <param name="dragged">The tile being moved.</param>
    /// <param name="target">The tile it was dropped on.</param>
    /// <returns>
    /// The new order, or the original when the move would change nothing.
    /// </returns>
    /// <remarks>
    /// The dragged tile takes the target's place, which is what dropping
    /// something onto something else looks like it should do. Removing before
    /// inserting matters: with the tile still in the list, an index taken
    /// beforehand is off by one for every move to the right.
    /// </remarks>
    public static IReadOnlyList<string> Move(
        IReadOnlyList<string> serials,
        string dragged,
        string target)
    {
        if (string.Equals(dragged, target, StringComparison.OrdinalIgnoreCase)) return serials;

        var list = serials.ToList();

        var from = list.FindIndex(s => string.Equals(s, dragged, StringComparison.OrdinalIgnoreCase));
        var to = list.FindIndex(s => string.Equals(s, target, StringComparison.OrdinalIgnoreCase));

        if (from < 0 || to < 0) return serials;

        list.RemoveAt(from);

        // Recomputed after the removal rather than adjusted by hand.
        var insertAt = list.FindIndex(s => string.Equals(s, target, StringComparison.OrdinalIgnoreCase));
        if (insertAt < 0) insertAt = list.Count;

        // Dropping onto a tile to the right means taking its place, so the
        // insert goes after it; to the left, before it.
        if (from < to) insertAt++;

        list.Insert(Math.Clamp(insertAt, 0, list.Count), dragged);
        return list;
    }

    /// <summary>
    /// The order to remember, given what is on screen now.
    /// </summary>
    /// <remarks>
    /// Devices that are not present keep their remembered places rather than
    /// being dropped. Unplugging a phone for an afternoon should not lose where
    /// it sat on the bench.
    /// </remarks>
    public static IReadOnlyList<string> Remember(
        IReadOnlyList<string> visible,
        IReadOnlyList<string>? previous)
    {
        if (previous is null || previous.Count == 0) return visible.ToList();

        var onScreen = visible.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // The absent ones, in their old order, after the current arrangement.
        return visible
            .Concat(previous.Where(s => !onScreen.Contains(s)))
            .ToList();
    }
}
