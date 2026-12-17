using System.Text.RegularExpressions;

// System.Windows.Shapes.Path is in scope in a WPF project, so the file-system
// one has to say which it means.
using IOPath = System.IO.Path;

namespace MirrorHub.Core.Models;

/// <summary>One file of a recording.</summary>
/// <param name="FileName">Its name on disk.</param>
/// <param name="Part">1 for the first segment, 2 upwards for the rest.</param>
public readonly record struct RecordingSegment(string FileName, int Part);

/// <summary>
/// Segments of one recording, in order.
///
/// Pausing a recording ends the scrcpy process and starts a new one, so a
/// paused session lands on disk as <c>name.mp4</c>, <c>name_part2.mp4</c>,
/// <c>name_part3.mp4</c>. The gallery listed those as three unrelated
/// recordings of unrelated lengths — which is a confusing way to be told that
/// you paused twice, and makes "how long was that recording" unanswerable
/// without adding three numbers up by hand.
/// </summary>
public sealed class RecordingGroup
{
    public required string BaseName { get; init; }
    public required IReadOnlyList<RecordingSegment> Segments { get; init; }

    public bool IsSplit => Segments.Count > 1;

    /// <summary>
    /// "Pixel 8" or "Pixel 8 · 3 segments".
    ///
    /// Segment count rather than a file list: the user paused twice, and the
    /// filenames are an implementation detail of how that was stored.
    /// </summary>
    public string Title =>
        IsSplit ? $"{BaseName} · {Segments.Count} segments" : BaseName;
}

/// <summary>Turns a directory listing into recordings rather than files.</summary>
public static class RecordingSegments
{
    /// <summary>
    /// Matches the suffix <c>MirrorTile.InsertPartSuffix</c> writes. Anchored
    /// at the end so a device genuinely called "part2" is not mistaken for a
    /// segment of something.
    /// </summary>
    private static readonly Regex PartSuffix =
        new(@"^(?<base>.+)_part(?<n>\d+)$", RegexOptions.Compiled);

    /// <summary>The recording a file belongs to, and which segment it is.</summary>
    public static (string BaseName, int Part) Identify(string fileName)
    {
        var stem = IOPath.GetFileNameWithoutExtension(fileName);
        var match = PartSuffix.Match(stem);

        return match.Success
            ? (match.Groups["base"].Value, int.Parse(match.Groups["n"].Value))
            : (stem, 1);
    }

    /// <summary>
    /// The path for segment <paramref name="part"/> of a recording that began
    /// at <paramref name="firstPath"/>.
    /// </summary>
    /// <remarks>
    /// The inverse of <see cref="Identify"/>, and here beside it so the two
    /// cannot drift. A recorder that names files one way while the gallery
    /// parses them another shows every pause as an unrelated recording.
    ///
    /// Part 1 is the original path: the first file carries no suffix, which is
    /// what makes an unpaused recording look like an ordinary single file.
    /// </remarks>
    public static string PartPath(string firstPath, int part)
    {
        if (part <= 1) return firstPath;

        var directory = IOPath.GetDirectoryName(firstPath);
        var stem = IOPath.GetFileNameWithoutExtension(firstPath);
        var extension = IOPath.GetExtension(firstPath);

        // Built from the base name, so asking for part 3 of an already-suffixed
        // path does not produce "name_part2_part3".
        var (baseName, _) = Identify(firstPath);
        _ = stem;

        var name = $"{baseName}_part{part}{extension}";

        return string.IsNullOrEmpty(directory) ? name : IOPath.Combine(directory, name);
    }

    /// <summary>
    /// Groups files into recordings, segments in order.
    ///
    /// Groups keep the order their first segment arrived in, so grouping does
    /// not quietly re-sort a list the caller had already sorted by date.
    /// </summary>
    public static IReadOnlyList<RecordingGroup> Group(IEnumerable<string> fileNames)
    {
        var order = new List<string>();
        var byBase = new Dictionary<string, List<RecordingSegment>>(StringComparer.OrdinalIgnoreCase);

        foreach (var fileName in fileNames)
        {
            var (baseName, part) = Identify(fileName);

            if (!byBase.TryGetValue(baseName, out var segments))
            {
                byBase[baseName] = segments = new List<RecordingSegment>();
                order.Add(baseName);
            }

            segments.Add(new RecordingSegment(fileName, part));
        }

        return order
            .Select(baseName => new RecordingGroup
            {
                BaseName = baseName,
                // By part number, not by name: "_part10" sorts before
                // "_part2" alphabetically, and a ten-segment recording is
                // exactly the one where the order matters most.
                Segments = byBase[baseName].OrderBy(s => s.Part).ToList(),
            })
            .ToList();
    }

    /// <summary>
    /// "2 files · 14.2 MB" for a split recording, or just the size.
    ///
    /// The total is the sum, because the question is how much disk one
    /// recording took, and nobody wants to add three numbers up by hand to
    /// find out.
    /// </summary>
    public static string DescribeSize(long totalBytes, int fileCount)
    {
        var size = Format(totalBytes);
        return fileCount > 1 ? $"{fileCount} files · {size}" : size;
    }

    /// <summary>
    /// How long a recording runs, in words.
    /// </summary>
    /// <param name="total">
    /// The sum across every segment, or null when the durations could not be
    /// read.
    /// </param>
    /// <param name="unreadable">
    /// How many segments could not be read. A recording paused twice has three
    /// files, and one of them being unreadable makes the total a floor rather
    /// than a fact — saying so is better than quietly under-reporting.
    /// </param>
    /// <remarks>
    /// Never a bare number of seconds. "94" says nothing; "1:34" is read at a
    /// glance, and an hour-long screen recording needs the hours field or it
    /// reads as ninety minutes of nothing.
    /// </remarks>
    public static string DescribeDuration(TimeSpan? total, int unreadable = 0)
    {
        if (total is null) return "Length unknown";

        var value = total.Value;

        // Sub-second is not zero. A recording that caught one frame should say
        // so rather than claim to be empty.
        var text = value < TimeSpan.FromSeconds(1)
            ? "under a second"
            : value.TotalHours >= 1
                ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}"
                : $"{value.Minutes}:{value.Seconds:00}";

        return unreadable > 0 ? $"{text} or more" : text;
    }

    /// <summary>
    /// The total across a recording's segments.
    /// </summary>
    /// <returns>
    /// The sum and how many were unreadable. Null when none could be read at
    /// all, which is a different thing from zero.
    /// </returns>
    /// <remarks>
    /// A paused recording is several files and its length is their sum — which
    /// is the whole reason this exists. Asking "how long was that" and being
    /// handed three numbers to add up is the complaint the grouping was
    /// written to answer.
    /// </remarks>
    public static (TimeSpan? Total, int Unreadable) SumDurations(IEnumerable<TimeSpan?> segments)
    {
        TimeSpan? total = null;
        var unreadable = 0;

        foreach (var segment in segments)
        {
            if (segment is null) { unreadable++; continue; }

            total = (total ?? TimeSpan.Zero) + segment.Value;
        }

        return (total, unreadable);
    }

    private static string Format(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024L * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} GB",
    };
}
