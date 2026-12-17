using MirrorHub.Core.Models;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// Pausing a recording ends the scrcpy process and starts a new one, so a
/// paused session lands on disk as name.mp4, name_part2.mp4, name_part3.mp4.
///
/// The gallery listed those as three unrelated recordings of unrelated
/// lengths, which is a confusing way to be told you paused twice — and makes
/// "how long was that recording" unanswerable without adding three numbers up
/// by hand.
/// </summary>
public class RecordingSegmentTests
{
    [Fact]
    public void APlainFileIsItsOwnFirstSegment()
    {
        var (name, part) = RecordingSegments.Identify("Pixel_2026-09-24.mp4");

        Assert.Equal("Pixel_2026-09-24", name);
        Assert.Equal(1, part);
    }

    [Fact]
    public void APartSuffixNamesTheRecordingItBelongsTo()
    {
        var (name, part) = RecordingSegments.Identify("Pixel_2026-09-24_part3.mp4");

        Assert.Equal("Pixel_2026-09-24", name);
        Assert.Equal(3, part);
    }

    /// <summary>
    /// Only a trailing suffix counts. A device genuinely called "part2" is not
    /// a segment of anything.
    /// </summary>
    [Theory]
    [InlineData("part2.mp4")]
    [InlineData("my_part2_device.mp4")]
    [InlineData("Pixel_partABC.mp4")]
    public void SomethingThatMerelyContainsPartIsNotASegment(string fileName)
    {
        var (_, part) = RecordingSegments.Identify(fileName);

        Assert.Equal(1, part);
    }

    [Fact]
    public void SegmentsOfOneRecordingBecomeOneGroup()
    {
        var groups = RecordingSegments.Group(new[]
        {
            "Pixel.mp4", "Pixel_part2.mp4", "Pixel_part3.mp4",
        });

        Assert.Single(groups);
        Assert.Equal(3, groups[0].Segments.Count);
        Assert.True(groups[0].IsSplit);
        Assert.Equal("Pixel · 3 segments", groups[0].Title);
    }

    [Fact]
    public void UnrelatedRecordingsStayApart()
    {
        var groups = RecordingSegments.Group(new[] { "Pixel.mp4", "Galaxy.mp4" });

        Assert.Equal(2, groups.Count);
        Assert.All(groups, g => Assert.False(g.IsSplit));
    }

    /// <summary>
    /// The one case alphabetical ordering gets wrong: "_part10" sorts before
    /// "_part2" as text, and a ten-segment recording is exactly the one where
    /// playing them in order matters most.
    /// </summary>
    [Fact]
    public void SegmentsAreOrderedByNumberNotByName()
    {
        var groups = RecordingSegments.Group(new[]
        {
            "Pixel_part10.mp4", "Pixel.mp4", "Pixel_part2.mp4",
        });

        Assert.Equal(new[] { 1, 2, 10 }, groups[0].Segments.Select(s => s.Part));
    }

    /// <summary>
    /// Grouping must not quietly re-sort a list the caller already sorted by
    /// date, so a group keeps the position of its first segment.
    /// </summary>
    [Fact]
    public void GroupsKeepTheOrderTheyArrivedIn()
    {
        var groups = RecordingSegments.Group(new[]
        {
            "Newest.mp4", "Older.mp4", "Newest_part2.mp4",
        });

        Assert.Equal(new[] { "Newest", "Older" }, groups.Select(g => g.BaseName));
    }

    [Fact]
    public void ASingleFileRecordingIsNotCalledSegmented()
    {
        var group = RecordingSegments.Group(new[] { "Pixel.mp4" })[0];

        Assert.False(group.IsSplit);
        Assert.Equal("Pixel", group.Title);
    }

    /// <summary>
    /// The size is the total, because the question is how much disk one
    /// recording took.
    /// </summary>
    [Theory]
    [InlineData(1500, 1, "1.5 KB")]
    [InlineData(15_000_000, 3, "3 files · 14.3 MB")]
    [InlineData(2_500_000_000, 1, "2.33 GB")]
    public void TheSizeCoversTheWholeRecording(long bytes, int files, string expected) =>
        Assert.Equal(expected, RecordingSegments.DescribeSize(bytes, files));

    [Fact]
    public void AnEmptyFolderGroupsToNothing() =>
        Assert.Empty(RecordingSegments.Group(Array.Empty<string>()));

    /// <summary>
    /// Renaming a split recording renumbers nothing: part 1 takes the new
    /// name, and the rest keep their suffix.
    ///
    /// This is the arithmetic the gallery does before it moves any file, and
    /// getting it wrong would leave one recording split across two names —
    /// worse than not renaming it at all.
    /// </summary>
    [Fact]
    public void RenamingASplitRecordingKeepsTheSegmentNumbering()
    {
        var files = new[] { "Old.mp4", "Old_part2.mp4", "Old_part3.mp4" };

        var renamed = files
            .Select(f =>
            {
                var (_, part) = RecordingSegments.Identify(f);
                return part <= 1 ? "New.mp4" : $"New_part{part}.mp4";
            })
            .ToArray();

        Assert.Equal(new[] { "New.mp4", "New_part2.mp4", "New_part3.mp4" }, renamed);

        // And the result still groups as one recording, which is the point.
        var groups = RecordingSegments.Group(renamed);
        Assert.Single(groups);
        Assert.Equal(3, groups[0].Segments.Count);
    }

    /// <summary>
    /// Deleting only the first file of a split recording leaves orphans that
    /// come back as a shorter recording of the same name. The gallery deletes
    /// every segment; this pins what the alternative would have looked like.
    /// </summary>
    [Fact]
    public void LeavingSegmentsBehindReappearsAsAShorterRecording()
    {
        var leftBehind = new[] { "Pixel_part2.mp4", "Pixel_part3.mp4" };

        var groups = RecordingSegments.Group(leftBehind);

        Assert.Single(groups);
        Assert.Equal("Pixel", groups[0].BaseName);
        Assert.Equal("Pixel · 2 segments", groups[0].Title);
    }
}
