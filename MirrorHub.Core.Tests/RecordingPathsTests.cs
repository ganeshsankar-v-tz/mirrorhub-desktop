using MirrorHub.Core.Models;
using MirrorHub.Core.Settings;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// Where recordings go and what they are called.
/// </summary>
/// <remarks>
/// Shared between the shells, because the gallery groups by name: a build that
/// named files differently would list its own recordings as unrelated to
/// everyone else's, and a configured output folder honoured by one and ignored
/// by the other loses files quietly.
/// </remarks>
public class RecordingPathsTests
{
    private static RecordingSettings Configured(string folder) => new() { OutputFolder = folder };

    [Fact]
    public void AConfiguredFolderIsUsed()
    {
        Assert.Equal("/recordings", RecordingPaths.Folder(Configured("/recordings")));
    }

    [Fact]
    public void NoFolderMeansVideosMirrorHub()
    {
        var folder = RecordingPaths.Folder(new RecordingSettings());

        Assert.EndsWith("MirrorHub", folder);
        Assert.Contains(
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            folder);
    }

    [Fact]
    public void ADeviceRecordingIsNamedForTheDeviceAndTheTime()
    {
        var path = RecordingPaths.ForDevice(
            Configured("/rec"), "Pixel 7", new DateTime(2026, 9, 25, 14, 30, 5));

        Assert.EndsWith(".mp4", path);
        Assert.Contains("Pixel 7", path);
        Assert.Contains("20260925_143005", path);
    }

    [Fact]
    public void NamesThatCannotBeFileNamesAreMadeSafe()
    {
        // A model name can contain a slash and a Wi-Fi serial a colon.
        var path = RecordingPaths.ForDevice(
            Configured("/rec"), "192.168.1.5:5555", new DateTime(2026, 1, 2, 3, 4, 5));

        var name = Path.GetFileName(path);

        Assert.DoesNotContain(':', name);
        Assert.DoesNotContain('/', name);
    }

    [Fact]
    public void TheSameNameIsProducedOnEveryPlatform()
    {
        // Not Path.GetInvalidFileNameChars(), which is only '/' and NUL on
        // macOS and Linux. A colon left in there is legal on Unix and makes the
        // file unopenable as soon as it reaches Windows, a zip or a shared
        // drive — and recordings get moved between machines.
        var name = RecordingPaths.Sanitize("a<b>c:d\"e/f|g?h*i");

        Assert.Equal("a_b_c_d_e_f_g_h_i", name);
    }

    [Fact]
    public void ABackslashIsReplacedEvenWhereItIsLegal()
    {
        // Unix treats it as an ordinary character; Windows reads it as a
        // directory separator and the path silently changes shape.
        Assert.Equal("a_b", RecordingPaths.Sanitize("a" + (char)92 + "b"));
    }

    [Fact]
    public void ATrailingDotOrSpaceIsRemoved()
    {
        // Legal on Unix, silently stripped by Windows — so "name ." and "name"
        // would be the same file on one platform and two on the other.
        Assert.Equal("name", RecordingPaths.Sanitize("name ."));
        Assert.Equal("name", RecordingPaths.Sanitize("name."));
    }

    [Fact]
    public void ControlCharactersAreReplaced()
    {
        Assert.Equal("a_b", RecordingPaths.Sanitize("ab"));
    }

    [Fact]
    public void TwoNamesDifferingOnlyInPunctuationDoNotCollide()
    {
        // Substituting rather than stripping, or "a:b" and "ab" would land on
        // the same file and overwrite each other.
        var at = new DateTime(2026, 1, 1);

        var first = RecordingPaths.ForDevice(Configured("/rec"), "a:b", at);
        var second = RecordingPaths.ForDevice(Configured("/rec"), "ab", at);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void AnEmptyNameStillProducesAFile()
    {
        var path = RecordingPaths.ForDevice(Configured("/rec"), "///", new DateTime(2026, 1, 1));

        Assert.False(string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path)));
    }

    [Fact]
    public void AWholeGridRecordingSharesTheFolder()
    {
        // So the gallery lists them together.
        var settings = Configured("/rec");

        Assert.Equal(
            Path.GetDirectoryName(RecordingPaths.ForDevice(settings, "Pixel")),
            Path.GetDirectoryName(RecordingPaths.ForAllDevices(settings)));
    }

    [Fact]
    public void TheFirstSegmentIsAnOrdinaryFileName()
    {
        // Part 1 carries no suffix, which is what makes an unpaused recording
        // look like a single file.
        var path = RecordingPaths.ForDevice(Configured("/rec"), "Pixel", new DateTime(2026, 1, 1));
        var (_, part) = RecordingSegments.Identify(path);

        Assert.Equal(1, part);
    }
}
