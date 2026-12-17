using MirrorHub.App;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// A palette is only as good as its ranking.
///
/// If the first row is not usually the right one, people start reading the
/// whole list, and a palette you have to read is slower than the menu it
/// replaced. These tests are about the first row.
/// </summary>
public class PaletteSearchTests
{
    private static PaletteEntry E(string title, string scope = "Fleet", bool enabled = true)
        => new(title, scope, "", enabled);

    private static readonly PaletteEntry[] Catalog =
    {
        E("Stop all mirrors"),
        E("Start mirroring the selected devices"),
        E("Settings", "App"),
        E("Screenshot", "Device"),
        E("Connect over Wi-Fi"),
        E("Pair a new device"),
        E("Record all into one video", "Workspace"),
    };

    private static string[] Titles(string q) =>
        PaletteSearch.Rank(Catalog, q).Select(e => e.Title).ToArray();

    [Fact]
    public void AnEmptyQueryKeepsTheOriginalOrder()
    {
        var ranked = PaletteSearch.Rank(Catalog, "");

        Assert.Equal(Catalog.Length, ranked.Count);
        Assert.Equal(Catalog[0].Title, ranked[0].Title);
    }

    /// <summary>
    /// The case substring matching gets wrong. "st" appears in both, but only
    /// one of them *starts* with it, and that is the one the user meant.
    /// </summary>
    [Fact]
    public void APrefixBeatsAMereContains()
    {
        var titles = Titles("st");

        Assert.Equal("Stop all mirrors", titles[0]);
        Assert.Contains("Start mirroring the selected devices", titles);
    }

    [Fact]
    public void AWordInTheMiddleIsFound()
    {
        // "mirrors" is the second word; nothing starts with it.
        Assert.Contains("Stop all mirrors", Titles("mirr"));
    }

    /// <summary>Initials are how people type a command they already know.</summary>
    [Fact]
    public void InitialsMatch()
    {
        Assert.Contains("Stop all mirrors", Titles("sam"));
        Assert.Contains("Connect over Wi-Fi", Titles("cow"));
    }

    /// <summary>
    /// Initials rank below literal matches, or the loosest rule in the set
    /// drowns the precise ones.
    /// </summary>
    [Fact]
    public void InitialsRankBelowRealMatches()
    {
        var titles = Titles("sam");

        Assert.Equal("Stop all mirrors", titles[0]);
    }

    /// <summary>
    /// A long query is not an abbreviation. Without this, "screenshot" would
    /// start matching things whose initials happen to begin with s-c-r.
    /// </summary>
    [Fact]
    public void ALongQueryIsNotTreatedAsInitials()
    {
        var titles = Titles("screenshot");

        Assert.Equal(new[] { "Screenshot" }, titles);
    }

    /// <summary>
    /// The scope is searchable, so "device" finds everything a device can do
    /// without knowing what any of it is called.
    /// </summary>
    [Fact]
    public void TheScopeIsSearchable()
    {
        Assert.Contains("Screenshot", Titles("Device"));
    }

    [Fact]
    public void NoMatchReturnsNothingRatherThanEverything()
    {
        Assert.Empty(Titles("zzzzz"));
    }

    /// <summary>
    /// Equally-good matches keep their original order between keystrokes. A
    /// list that reshuffles under the cursor is how people press the wrong
    /// thing on the way to pressing the right one.
    /// </summary>
    [Fact]
    public void EquallyGoodMatchesDoNotShuffle()
    {
        var entries = new[] { E("Send alpha"), E("Send beta"), E("Send gamma") };

        var once = PaletteSearch.Rank(entries, "Send").Select(e => e.Title).ToArray();
        var twice = PaletteSearch.Rank(entries, "Send").Select(e => e.Title).ToArray();

        Assert.Equal(new[] { "Send alpha", "Send beta", "Send gamma" }, once);
        Assert.Equal(once, twice);
    }

    /// <summary>
    /// A command that cannot run right now is still listed. Hiding it teaches
    /// people the feature does not exist, rather than that it is not available
    /// yet — and they stop looking for it.
    /// </summary>
    [Fact]
    public void UnavailableCommandsAreStillListed()
    {
        var entries = new[] { E("Stop all mirrors", enabled: false) };

        var ranked = PaletteSearch.Rank(entries, "stop");

        Assert.Single(ranked);
        Assert.False(ranked[0].Enabled);
    }

    [Fact]
    public void MatchingIsCaseInsensitive()
    {
        Assert.Equal(Titles("STOP"), Titles("stop"));
        Assert.NotEmpty(Titles("STOP"));
    }

    /// <summary>Surrounding whitespace is a typing artefact, not a query.</summary>
    [Fact]
    public void QueriesAreTrimmed()
    {
        Assert.Equal(Titles("stop"), Titles("  stop  "));
    }
}
