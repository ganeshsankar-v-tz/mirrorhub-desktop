using System.Reflection;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// Where the repository is, for the tests that read the real XAML and token
/// files rather than a fixture.
///
/// The obvious approach — walk up from <c>AppContext.BaseDirectory</c> until a
/// solution file appears — breaks the moment the output path moves, which it
/// does under <c>-p:BaseOutputPath</c> and on some CI layouts. MSBuild knows
/// the answer at compile time, so it bakes it in; the walk stays as a fallback
/// for anyone building without the property.
/// </summary>
public static class TestPaths
{
    private static readonly Lazy<string> Root = new(Resolve);

    public static string RepoRoot() => Root.Value;

    public static string AppDir() => Path.Combine(RepoRoot(), "MirrorHub.App");

    /// <summary>
    /// Every project holding user-facing text, for the source checks that
    /// enforce how it is written.
    /// </summary>
    /// <remarks>
    /// The Avalonia shell is in here too. A standard that only applies to the
    /// build being retired stops being a standard the moment work moves.
    /// </remarks>
    public static IEnumerable<string> UiSourceDirs()
    {
        yield return AppDir();

        var avalonia = Path.Combine(RepoRoot(), "MirrorHub.UI.Avalonia");
        if (Directory.Exists(avalonia)) yield return avalonia;
    }

    public static string Resources(string file) =>
        Path.Combine(AppDir(), "Resources", file);

    public static string View(string file) =>
        Path.Combine(AppDir(), "Views", file);

    private static string Resolve()
    {
        var baked = typeof(TestPaths).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "RepoRoot")?.Value;

        if (!string.IsNullOrWhiteSpace(baked) &&
            File.Exists(Path.Combine(baked!, "MirrorHub.sln")))
        {
            return Path.GetFullPath(baked!);
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MirrorHub.sln")))
            dir = dir.Parent;

        Assert.True(dir is not null,
            "Could not locate MirrorHub.sln. The RepoRoot assembly metadata is " +
            "missing and the output directory is not inside the repository.");

        return dir!.FullName;
    }
}
