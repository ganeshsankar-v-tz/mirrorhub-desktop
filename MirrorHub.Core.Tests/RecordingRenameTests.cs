using MirrorHub.Core.Models;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// Renaming a recording stored as several files.
/// </summary>
/// <remarks>
/// The rule being protected is that nothing moves until every move is known to
/// be safe. Renaming two of three segments and then hitting a collision leaves
/// one recording split across two names, and the user has no way to tell what
/// the halves were called.
/// </remarks>
public class RecordingRenameTests
{
    private static readonly Func<string, bool> NothingExists = _ => false;

    /// <summary>
    /// A folder built the platform's own way, so the tests compare like with
    /// like on Windows and Unix alike.
    /// </summary>
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "rec");

    private static string In(string name) => Path.Combine(Folder, name);

    private static string[] ThreeSegments() =>
    [
        In("Pixel.mp4"),
        In("Pixel_part2.mp4"),
        In("Pixel_part3.mp4"),
    ];

    [Fact]
    public void EverySegmentIsRenamedTogether()
    {
        var plan = RecordingRename.Plan(ThreeSegments(), "Demo", NothingExists);

        Assert.True(plan.CanApply);
        Assert.Equal(3, plan.Moves.Count);

        Assert.Equal(In("Demo.mp4"), plan.Moves[0].To);
        Assert.Equal(In("Demo_part2.mp4"), plan.Moves[1].To);
        Assert.Equal(In("Demo_part3.mp4"), plan.Moves[2].To);
    }

    [Fact]
    public void TheRenamedRecordingIsStillOneRecording()
    {
        // The parts must keep parsing back to a single base name, or the
        // gallery lists a renamed recording as several unrelated ones.
        var plan = RecordingRename.Plan(ThreeSegments(), "Demo", NothingExists);

        foreach (var move in plan.Moves)
        {
            var (name, _) = RecordingSegments.Identify(Path.GetFileName(move.To));
            Assert.Equal("Demo", name);
        }
    }

    [Fact]
    public void ACollisionStopsTheWholeRenameRatherThanHalfOfIt()
    {
        // The third segment's new name is taken. Nothing may move.
        var taken = In("Demo_part3.mp4");

        var plan = RecordingRename.Plan(ThreeSegments(), "Demo", p => p == taken);

        Assert.False(plan.CanApply);
        Assert.Empty(plan.Moves);
        Assert.Contains("already exists", plan.Problem);
        Assert.Contains("Demo_part3.mp4", plan.Problem);
    }

    [Fact]
    public void RenamingToTheSameNameIsNothingToDoRatherThanAnError()
    {
        var plan = RecordingRename.Plan(ThreeSegments(), "Pixel", _ => true);

        Assert.Null(plan.Problem);
        Assert.Empty(plan.Moves);
        Assert.False(plan.CanApply);
    }

    [Fact]
    public void AnEmptyNameIsRefusedWithAReason()
    {
        var plan = RecordingRename.Plan(ThreeSegments(), "   ", NothingExists);

        Assert.False(plan.CanApply);
        Assert.Contains("Enter a name", plan.Problem);
    }

    [Fact]
    public void TheNewNameIsMadeSafeForAFileName()
    {
        // A user can type anything into a rename box, including a slash.
        var plan = RecordingRename.Plan([In("Pixel.mp4")], "before/after", NothingExists);

        Assert.True(plan.CanApply);
        Assert.DoesNotContain('/', Path.GetFileName(plan.Moves[0].To));
    }

    [Fact]
    public void TheExtensionIsKept()
    {
        var plan = RecordingRename.Plan([In("Pixel.mkv")], "Demo", NothingExists);

        Assert.EndsWith(".mkv", plan.Moves[0].To);
    }

    [Fact]
    public void SegmentsStayInTheirFolder()
    {
        var plan = RecordingRename.Plan([In("Pixel.mp4")], "Demo", NothingExists);

        Assert.Equal(Folder, Path.GetDirectoryName(plan.Moves[0].To));
    }

    [Fact]
    public void NothingToRenameIsSaidPlainly()
    {
        var plan = RecordingRename.Plan([], "Demo", NothingExists);

        Assert.False(plan.CanApply);
        Assert.Contains("nothing to rename", plan.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnUnsplitRecordingKeepsAPlainName()
    {
        // No suffix on a single file, or an unpaused recording would suddenly
        // look like it had been paused.
        var plan = RecordingRename.Plan([In("Pixel.mp4")], "Demo", NothingExists);

        Assert.Equal(In("Demo.mp4"), plan.Moves[0].To);
        Assert.DoesNotContain("_part", plan.Moves[0].To);
    }
}
