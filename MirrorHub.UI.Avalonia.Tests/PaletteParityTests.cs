using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;
using MirrorHub.Core.Settings;
using MirrorHub.UI.Avalonia.Themes;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// The palettes, and whether a theme switch can leave a hole.
/// </summary>
/// <remarks>
/// A key present in one palette and missing from another is the failure that
/// matters here: nothing breaks at build time, the theme switches, and one
/// control is invisible — a brush that resolves to nothing on a background it
/// used to contrast with. It is also exactly the failure a human review misses,
/// because the palette you are looking at is complete.
/// </remarks>
public class PaletteParityTests
{
    private static readonly AppTheme[] Palettes =
        [AppTheme.Dark, AppTheme.Light, AppTheme.Nordic, AppTheme.Cyberpunk];

    /// <summary>Reads a generated palette off disk, so this tests the shipped file.</summary>
    private static XDocument Load(AppTheme theme)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);

        while (dir is not null)
        {
            var path = Path.Combine(dir.FullName, "MirrorHub.UI.Avalonia", "Themes", $"Palette.{theme}.axaml");
            if (File.Exists(path)) return XDocument.Load(path);

            dir = dir.Parent;
        }

        throw new FileNotFoundException($"Palette.{theme}.axaml was not found from {AppContext.BaseDirectory}");
    }

    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static IReadOnlyList<string> KeysIn(AppTheme theme)
        => Load(theme).Root!.Elements()
            .Select(e => (string?)e.Attribute(X + "Key"))
            .Where(k => k is not null)
            .Select(k => k!)
            .ToList();

    [Fact]
    public void EveryPaletteDefinesTheSameKeys()
    {
        var reference = KeysIn(AppTheme.Dark).ToHashSet();

        Assert.NotEmpty(reference);

        foreach (var theme in Palettes.Skip(1))
        {
            var keys = KeysIn(theme).ToHashSet();

            var missing = reference.Except(keys).OrderBy(k => k).ToList();
            var extra = keys.Except(reference).OrderBy(k => k).ToList();

            Assert.True(missing.Count == 0, $"{theme} is missing: {string.Join(", ", missing)}");
            Assert.True(extra.Count == 0, $"{theme} has keys Dark does not: {string.Join(", ", extra)}");
        }
    }

    [Fact]
    public void NoPaletteDefinesAKeyTwice()
    {
        // The later wins silently, so a duplicate is a value that looks set and
        // is not.
        foreach (var theme in Palettes)
        {
            var keys = KeysIn(theme);
            var duplicated = keys.GroupBy(k => k).Where(g => g.Count() > 1).Select(g => g.Key).ToList();

            Assert.True(duplicated.Count == 0, $"{theme} defines twice: {string.Join(", ", duplicated)}");
        }
    }

    [Fact]
    public void EveryPaletteIsSubstantial()
    {
        // A truncated generator run would otherwise pass every test above by
        // being consistently empty.
        foreach (var theme in Palettes)
            Assert.True(KeysIn(theme).Count > 100, $"{theme} has only {KeysIn(theme).Count} keys");
    }

    [Fact]
    public void ThePalettesActuallyDiffer()
    {
        // Four identical palettes would satisfy parity and defeat the point.
        var values = Palettes
            .Select(t => string.Join(
                "|",
                Load(t).Root!.Elements().Where(e => e.Name.LocalName == "Color").Select(e => e.Value)))
            .ToList();

        Assert.Equal(values.Count, values.Distinct().Count());
    }

    [Fact]
    public void EveryTokenTheViewModelsNameExists()
    {
        // The colours decided in code rather than markup. A typo there is a
        // grey fallback, which is quiet.
        var keys = KeysIn(AppTheme.Dark).ToHashSet();

        foreach (var token in new[]
                 {
                     "StatusSuccessIndicator", "StatusWarningIndicator",
                     "StatusDangerIndicator", "StatusInfoIndicator", "TextTertiary",
                 })
        {
            Assert.Contains(token, keys);
        }
    }
}

/// <summary>
/// Loading and switching a palette in a running application.
/// </summary>
[Collection(HeadlessCollection.Name)]
public class ThemeManagerTests
{
    private readonly HeadlessFixture _ui;

    public ThemeManagerTests(HeadlessFixture ui) => _ui = ui;

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Nordic)]
    [InlineData(AppTheme.Cyberpunk)]
    public void EveryPaletteLoads(AppTheme theme)
    {
        // Proves the generated files are actually embedded and their URIs
        // resolve, which a parity test reading them off disk cannot.
        _ui.OnUi(() =>
        {
            Assert.True(ThemeManager.Apply(theme), $"{theme} did not load");
            Assert.Equal(theme, ThemeManager.Effective);

            Assert.True(
                Application.Current!.TryGetResource(
                    "SurfaceCanvas", Application.Current.ActualThemeVariant, out var brush));

            Assert.IsAssignableFrom<IBrush>(brush);
        });
    }

    [Fact]
    public void SwitchingChangesTheColours()
    {
        _ui.OnUi(() =>
        {
            ThemeManager.Apply(AppTheme.Dark);
            var dark = Colour("SurfaceCanvas");

            ThemeManager.Apply(AppTheme.Light);
            var light = Colour("SurfaceCanvas");

            Assert.NotEqual(dark, light);
        });
    }

    [Fact]
    public void SwitchingDoesNotAccumulateDictionaries()
    {
        // The old palette has to go, or the merged dictionaries grow by one
        // every time someone tries a theme.
        _ui.OnUi(() =>
        {
            ThemeManager.Apply(AppTheme.Dark);
            var before = Application.Current!.Resources.MergedDictionaries.Count;

            for (var i = 0; i < 4; i++)
            {
                ThemeManager.Apply(AppTheme.Light);
                ThemeManager.Apply(AppTheme.Nordic);
            }

            Assert.Equal(before, Application.Current.Resources.MergedDictionaries.Count);
        });
    }

    [Fact]
    public void SystemResolvesToARealPalette()
    {
        // Never left as System: every lookup after that would be for a file
        // called Palette.System.axaml, which does not exist.
        _ui.OnUi(() =>
        {
            Assert.True(ThemeManager.Apply(AppTheme.System));
            Assert.NotEqual(AppTheme.System, ThemeManager.Effective);
            Assert.DoesNotContain("System", ThemeManager.UriFor(AppTheme.System).ToString());
        });
    }

    [Fact]
    public void EveryChoiceHasAName()
    {
        foreach (var theme in ThemeManager.Choices)
            Assert.False(string.IsNullOrWhiteSpace(ThemeManager.NameOf(theme)));
    }

    private static Color Colour(string token)
    {
        Application.Current!.TryGetResource(token, Application.Current.ActualThemeVariant, out var value);
        return ((ISolidColorBrush)value!).Color;
    }
}
