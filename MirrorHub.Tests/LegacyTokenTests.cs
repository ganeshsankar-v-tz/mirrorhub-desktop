using System.Text.RegularExpressions;
using Xunit;

namespace MirrorHub.Tests;

public class LegacyTokenTests
{
    /// <summary>
    /// Legacy keys. <c>Fg</c> is matched with a word boundary so it does not
    /// also count <c>Fg2</c>.
    /// </summary>
    private static readonly Regex Legacy = new(
        @"\{(?:Dynamic|Static)Resource (?:Bg[0-3]|Fg2?|Muted|Accent(?:Hover|Pressed)?|BorderBrush2|Success|Warn|Danger)\}",
        RegexOptions.Compiled);

    private static IEnumerable<string> Views() =>
        Directory.EnumerateFiles(TestPaths.AppDir(), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !Path.GetFileName(f).StartsWith("Palette.", StringComparison.Ordinal)
                        && Path.GetFileName(f) != "Theme.xaml"
                        && Path.GetFileName(f) != "App.xaml");

    [Fact]
    public void AllViewsUseSemanticColours()
    {
        foreach (var view in Views())
            Assert.False(Legacy.IsMatch(File.ReadAllText(view)),
                $"Use semantic colour resources in {Path.GetFileName(view)}.");
    }
}
