namespace MirrorHub.Core.Input;

/// <summary>One command as the palette offers it.</summary>
/// <param name="Gesture">Its shortcut, or null when it has none.</param>
public readonly record struct CommandMatch(Shortcut Shortcut, string? Gesture)
{
    public string Id => Shortcut.Id;
    public string Description => Shortcut.Description;
}

/// <summary>
/// Finding a command by typing part of its name.
/// </summary>
/// <remarks>
/// <para>
/// The list comes from <see cref="AppShortcuts"/> rather than being written
/// out here, so a palette cannot quietly stop listing commands as they are
/// added — which is the failure every hand-maintained palette eventually has,
/// and the same reason the shortcut cheat sheet is derived rather than typed.
/// </para>
/// <para>
/// Ranked rather than merely filtered. "set" should put Settings first, not
/// bury it under everything else containing those three letters in order.
/// </para>
/// </remarks>
public static class CommandSearch
{
    /// <summary>
    /// The commands matching <paramref name="query"/>, best first.
    /// </summary>
    /// <param name="offered">
    /// Which command ids the shell actually has. A palette listing something
    /// that does nothing when chosen is worse than one that is shorter.
    /// </param>
    public static IReadOnlyList<CommandMatch> Find(
        string? query,
        string? platform = null,
        IReadOnlySet<string>? offered = null)
    {
        var commands = AppShortcuts.For(platform)
            .Where(s => offered is null || offered.Contains(s.Id))
            .Select(s => new CommandMatch(s, ShortcutText.For(s, platform)))
            .ToList();

        if (string.IsNullOrWhiteSpace(query)) return commands;

        var needle = query.Trim();

        return commands
            .Select(c => (Command: c, Score: Score(c.Description, needle)))
            .Where(x => x.Score > 0)
            // Descending score, then the catalogue's own order for ties, which
            // groups a section together instead of scattering it alphabetically.
            .OrderByDescending(x => x.Score)
            .Select(x => x.Command)
            .ToList();
    }

    /// <summary>
    /// How well a command's name answers a query. Zero means it does not.
    /// </summary>
    /// <remarks>
    /// Three tiers, in the order a person expects. The whole query at the
    /// start of the name beats it at the start of a later word, which beats it
    /// anywhere at all — so "rec" offers "Record every device" before
    /// "Recordings…" before "Settings for the selected device…", which
    /// contains no "rec" and scores nothing.
    /// </remarks>
    internal static int Score(string description, string query)
    {
        if (description.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 3;

        foreach (var word in description.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (word.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 2;

        return description.Contains(query, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    /// <summary>
    /// Moves the selection, wrapping at both ends.
    /// </summary>
    /// <param name="delta">-1 for up, +1 for down.</param>
    /// <remarks>
    /// Wraps because a palette is a short list reached by holding a key: down
    /// from the last item should return to the first rather than stick, which
    /// is what every palette a user has met already does.
    /// </remarks>
    public static int Move(int current, int delta, int count)
    {
        if (count <= 0) return 0;

        var next = (current + delta) % count;
        return next < 0 ? next + count : next;
    }
}
