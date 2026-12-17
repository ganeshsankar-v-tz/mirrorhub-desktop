namespace MirrorHub.App;

/// <summary>One thing the palette can run.</summary>
/// <param name="Title">What it does, in the words the interface already uses.</param>
/// <param name="Scope">Which zone owns it: App, Fleet, Workspace, Device.</param>
/// <param name="Gesture">Its keycap, or empty. Read off the command, never written beside it.</param>
/// <param name="Enabled">
/// False when the command cannot run right now. Disabled entries are still
/// listed: a palette that hides what it cannot do teaches people the feature
/// does not exist, instead of that it is not available yet.
/// </param>
public readonly record struct PaletteEntry(
    string Title,
    string Scope,
    string Gesture,
    bool Enabled);

/// <summary>
/// How the palette decides what you meant.
///
/// A palette is only as good as its ranking. Substring matching alone puts
/// "Stop all mirrors" above "Start mirroring" for the query "st", and after
/// that people stop trusting the first row and read the whole list — at which
/// point the palette is slower than the menu it replaced.
///
/// Pure, and therefore testable without a window, which matters here: this
/// machine cannot render one.
/// </summary>
public static class PaletteSearch
{
    /// <summary>
    /// Ranked matches for a query. An empty query returns everything in its
    /// original order, which is the order the zones appear on screen.
    /// </summary>
    public static IReadOnlyList<PaletteEntry> Rank(
        IEnumerable<PaletteEntry> entries, string? query)
    {
        var all = entries.ToList();

        if (string.IsNullOrWhiteSpace(query)) return all;

        var q = query.Trim();

        return all
            .Select(e => (entry: e, score: Score(e, q)))
            .Where(x => x.score > 0)
            // Descending score, then the original order, so equally good
            // matches do not shuffle between keystrokes. A list that reorders
            // under the cursor is how people press the wrong thing.
            .OrderByDescending(x => x.score)
            .ThenBy(x => all.IndexOf(x.entry))
            .Select(x => x.entry)
            .ToList();
    }

    /// <summary>
    /// 0 means no match. Higher is a better match.
    ///
    /// The tiers, in order: the title starts with the query, a word in the
    /// title starts with it, the title contains it, or its initials spell it
    /// ("sao" for "Stop all online"). Initials rank last because they are the
    /// loosest and would otherwise drown the literal matches.
    /// </summary>
    public static int Score(PaletteEntry entry, string query)
    {
        var title = entry.Title;
        var q = query.Trim();

        if (q.Length == 0) return 1;

        if (title.StartsWith(q, StringComparison.OrdinalIgnoreCase)) return 100;

        if (WordStarts(title, q)) return 80;

        if (title.Contains(q, StringComparison.OrdinalIgnoreCase)) return 60;

        if (InitialsMatch(title, q)) return 40;

        // The scope is searchable too, so "device" finds everything a device
        // can do without knowing what any of it is called.
        if (entry.Scope.StartsWith(q, StringComparison.OrdinalIgnoreCase)) return 20;

        return 0;
    }

    /// <summary>True when any word in the title begins with the query.</summary>
    private static bool WordStarts(string title, string q)
    {
        foreach (var word in title.Split(' ', '-', '—', '(', ')', ',', '.'))
            if (word.StartsWith(q, StringComparison.OrdinalIgnoreCase)) return true;

        return false;
    }

    /// <summary>
    /// "sao" matches "Stop all online". Only the first letters, in order, and
    /// only when the query is short enough to plausibly be an abbreviation —
    /// otherwise a long query starts matching things it has nothing to do with.
    /// </summary>
    private static bool InitialsMatch(string title, string q)
    {
        if (q.Length < 2 || q.Length > 5) return false;
        if (q.Contains(' ')) return false;

        var initials = string.Concat(
            title.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                 .Where(w => char.IsLetterOrDigit(w[0]))
                 .Select(w => w[0]));

        return initials.StartsWith(q, StringComparison.OrdinalIgnoreCase);
    }
}
