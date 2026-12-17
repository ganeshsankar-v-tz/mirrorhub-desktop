using MirrorHub.App;
using MirrorHub.Core.Settings;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// The theme picker has to offer every theme the application can actually be
/// in.
///
/// Nordic and Cyberpunk shipped as <see cref="AppTheme"/> values with complete
/// palette files and a working branch in <c>App.ApplyTheme</c>, but with no
/// entry in the Settings combo — reachable only by hand-editing the settings
/// file. Nothing failed, nothing warned, and the feature was simply invisible.
/// Adding a sixth palette should not be able to repeat that.
///
/// T26 replaced the combo with preview cards generated from
/// <see cref="Palettes.All"/>, so these now check that list rather than
/// scraping the markup — which also means they keep working the next time the
/// control changes.
/// </summary>
public class ThemePickerTests
{
    /// <summary>
    /// The themes the picker offers.
    ///
    /// Read from <see cref="Palettes.All"/> rather than scraped out of the
    /// XAML. T26 replaced the combo with preview cards built from that list,
    /// and the guard is stronger for it: scraping asked whether a particular
    /// control happened to contain the right items, while this asks whether
    /// the thing the picker is *generated from* is complete.
    /// </summary>
    private static List<AppTheme> Offered() =>
        Palettes.All.Select(c => c.Theme).ToList();

    [Fact]
    public void ThePickerOffersEveryTheme()
    {
        var missing = Enum.GetValues<AppTheme>()
            .Except(Offered())
            .OrderBy(t => t.ToString())
            .ToList();

        Assert.True(missing.Count == 0,
            "AppTheme values with no entry in the Settings picker, so a user " +
            $"cannot choose them: {string.Join(", ", missing)}");
    }

    [Fact]
    public void ThePickerOffersEachThemeOnce()
    {
        var offered = Offered();

        Assert.Equal(offered.Count, offered.Distinct().Count());
    }

    [Fact]
    public void EveryPickerEntryHasADistinctLabel()
    {
        var labels = Palettes.All.Select(c => c.Name).ToList();

        Assert.Equal(labels.Count, labels.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.DoesNotContain(labels, string.IsNullOrWhiteSpace);
    }

    /// <summary>
    /// Every selectable theme resolves to a palette file that exists. A picker
    /// entry pointing at a missing dictionary throws on selection, which is the
    /// first time anyone would find out.
    /// </summary>
    [Fact]
    public void EverySelectableThemeHasAPaletteOnDisk()
    {
        var resources = Path.Combine(TestPaths.RepoRoot(), "MirrorHub.App", "Resources");

        foreach (var theme in Enum.GetValues<AppTheme>())
        {
            // System is a resolver, not a palette: it lands on Light or Dark.
            if (theme == AppTheme.System) continue;

            var file = Path.Combine(resources, $"Palette.{theme}.xaml");
            Assert.True(File.Exists(file),
                $"AppTheme.{theme} is selectable but {Path.GetFileName(file)} does not exist");
        }
    }
}
