using IOPath = System.IO.Path;

namespace MirrorHub.Core.Models;

/// <summary>One file a rename will move.</summary>
public readonly record struct RecordingMove(string From, string To);

/// <summary>Why a rename cannot go ahead, or null if it can.</summary>
public sealed record RenamePlan(IReadOnlyList<RecordingMove> Moves, string? Problem)
{
    public bool CanApply => Problem is null && Moves.Count > 0;
}

/// <summary>
/// Renaming a recording that is stored as several files.
/// </summary>
/// <remarks>
/// The whole point is that the moves are worked out and checked before any of
/// them happen. Renaming two of three segments and then hitting a collision
/// leaves one recording split across two names, which is worse than not
/// renaming it — and the user has no way to tell what the halves were called.
/// </remarks>
public static class RecordingRename
{
    /// <summary>
    /// Plans the rename of every segment of a recording.
    /// </summary>
    /// <param name="segmentPaths">Every file in the recording, in any order.</param>
    /// <param name="newBaseName">The new name, without a part suffix or extension.</param>
    /// <param name="exists">
    /// Whether a path is already taken. Injectable so the collision rules are
    /// testable without touching a disk.
    /// </param>
    public static RenamePlan Plan(
        IReadOnlyList<string> segmentPaths,
        string newBaseName,
        Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;

        if (segmentPaths.Count == 0)
            return new RenamePlan(Array.Empty<RecordingMove>(), "There is nothing to rename.");

        var cleaned = RecordingPaths.Sanitize(newBaseName ?? string.Empty);

        if (string.IsNullOrWhiteSpace(newBaseName))
            return new RenamePlan(Array.Empty<RecordingMove>(), "Enter a name.");

        var moves = new List<RecordingMove>(segmentPaths.Count);

        foreach (var from in segmentPaths)
        {
            var directory = IOPath.GetDirectoryName(from) ?? string.Empty;
            var (_, part) = RecordingSegments.Identify(IOPath.GetFileName(from));

            // Part 1 keeps the plain name; the rest keep their suffix, so the
            // renamed recording is still recognisable as one recording.
            var stem = part <= 1 ? cleaned : $"{cleaned}_part{part}";
            var to = IOPath.Combine(directory, stem + IOPath.GetExtension(from));

            moves.Add(new RecordingMove(from, to));
        }

        // Nothing to do rather than an error: the user typed the name it
        // already had.
        if (moves.All(m => string.Equals(m.From, m.To, StringComparison.OrdinalIgnoreCase)))
            return new RenamePlan(Array.Empty<RecordingMove>(), null);

        foreach (var move in moves)
        {
            // A file may legitimately be moving onto its own path when only
            // some segments change, so only a *different* file counts as a
            // collision.
            if (string.Equals(move.From, move.To, StringComparison.OrdinalIgnoreCase)) continue;

            if (exists(move.To))
                return new RenamePlan(
                    Array.Empty<RecordingMove>(),
                    $"A recording named {IOPath.GetFileName(move.To)} already exists.");
        }

        return new RenamePlan(moves, null);
    }
}
