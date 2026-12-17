using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// Every resource key a view asks for must actually exist.
///
/// BAML compilation does not resolve <c>DynamicResource</c>, so a typo like
/// <c>{DynamicResource ActionPrimaryTex}</c> builds cleanly with zero warnings
/// and produces an invisible control — or nothing at all — the first time that
/// view is shown. Renaming a brush, or migrating a usage from one role to
/// another, is exactly when that happens.
/// </summary>
public class ResourceReferenceTests
{
    private static readonly XNamespace X =
        "http://schemas.microsoft.com/winfx/2006/xaml";


    private static string AppDir() => Path.Combine(TestPaths.RepoRoot(), "MirrorHub.App");

    private static HashSet<string> KeysIn(string path) =>
        XDocument.Load(path)
            .Descendants()
            .Select(e => (string?)e.Attribute(X + "Key"))
            .Where(k => k is not null)
            .Select(k => k!)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Every .xaml under MirrorHub.App except the palettes.</summary>
    private static IEnumerable<string> Views() =>
        Directory.EnumerateFiles(AppDir(), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !Path.GetFileName(f).StartsWith("Palette.", StringComparison.Ordinal));

    [Fact]
    public void EveryDynamicResourceInEveryViewResolves()
    {
        var resources = Path.Combine(AppDir(), "Resources");

        // Theme.xaml holds the styles, icon glyphs and metrics; the palette
        // holds the colours. Parity across palettes is covered separately, so
        // checking against one of them is enough here.
        var available = KeysIn(Path.Combine(resources, "Theme.xaml"));
        available.UnionWith(KeysIn(Path.Combine(resources, "Palette.Dark.xaml")));

        Assert.True(available.Count > 100,
            $"Only found {available.Count} resource keys — did the layout of Resources/ change?");

        var pattern = new Regex(@"\{DynamicResource\s+([^}]+)\}", RegexOptions.Compiled);
        var dangling = new List<string>();

        foreach (var view in Views().Where(f => !Path.GetFileName(f).Equals("Theme.xaml", StringComparison.Ordinal)))
        {
            // A view may define its own resources; those are legitimate targets.
            var local = KeysIn(view);
            var text = File.ReadAllText(view);

            foreach (Match m in pattern.Matches(text))
            {
                var key = m.Groups[1].Value.Trim();
                if (!available.Contains(key) && !local.Contains(key))
                    dangling.Add($"  {Path.GetFileName(view)}: {{DynamicResource {key}}}");
            }
        }

        Assert.True(dangling.Count == 0,
            $"{dangling.Count} reference(s) to keys that do not exist:\n" +
            string.Join("\n", dangling.Distinct().OrderBy(s => s)));
    }

    /// <summary>
    /// Colours belong in a palette, not hardcoded in a view. A literal that
    /// happens to look right in the dark theme is invisible in the light one —
    /// which is how the floating fullscreen bar ended up with near-black text
    /// on a near-black background.
    ///
    /// White is allowed only where it sits on a mirrored device screen, which
    /// is near-black in every theme regardless of the user's choice.
    /// </summary>
    [Fact]
    public void ViewsDoNotHardcodeThemeColours()
    {
        // Over video, and verified as such by ContrastTests.
        string[] overVideo = { "MirrorTile.xaml" };

        // Narrow, reasoned exceptions. Deliberately (file, literal) pairs
        // rather than whole-file skips, so a second hardcoded colour in the
        // same file still fails.
        (string File, string Literal, string Why)[] allowed =
        {
            ("PairWifiDialog.xaml", "Background=\"White\"",
             "the QR plate must stay white in every theme or the code will not scan"),
        };

        var literal = new Regex(
            @"(?:Foreground|Background|BorderBrush|Fill|Stroke)=""(#[0-9A-Fa-f]{6,8}|White|Black)""",
            RegexOptions.Compiled);

        var offenders = new List<string>();

        foreach (var view in Views())
        {
            var name = Path.GetFileName(view);
            if (overVideo.Contains(name)) continue;

            foreach (Match m in literal.Matches(File.ReadAllText(view)))
            {
                if (allowed.Any(a => a.File == name && a.Literal == m.Value)) continue;
                offenders.Add($"  {name}: {m.Value}");
            }
        }

        Assert.True(offenders.Count == 0,
            $"{offenders.Count} hardcoded colour(s) outside a palette:\n" +
            string.Join("\n", offenders.Distinct().OrderBy(s => s)));
    }
}
