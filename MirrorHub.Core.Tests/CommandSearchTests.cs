using MirrorHub.Core.Input;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// Finding a command by typing part of its name.
/// </summary>
public class CommandSearchTests
{
    private static IReadOnlyList<string> Ids(string? query, string platform = "win")
        => CommandSearch.Find(query, platform).Select(m => m.Id).ToList();

    // --- The list ------------------------------------------------------------

    [Fact]
    public void AnEmptyQueryOffersEverything()
    {
        // A palette opens showing what there is, not an empty box.
        Assert.Equal(AppShortcuts.For("win").Count, Ids(null).Count);
        Assert.Equal(AppShortcuts.For("win").Count, Ids("").Count);
    }

    [Fact]
    public void TheListComesFromTheCatalogue()
    {
        // Not written out here, so it cannot quietly stop listing commands as
        // they are added — the failure every hand-maintained palette has.
        Assert.Equal(AppShortcuts.For("win").Select(s => s.Id), Ids(null));
    }

    [Fact]
    public void CommandsTheShellDoesNotOfferAreLeftOut()
    {
        // A palette listing something that does nothing when chosen is worse
        // than one that is shorter.
        var offered = new HashSet<string> { AppShortcuts.StopAll, AppShortcuts.OpenSettings };

        var found = CommandSearch.Find(null, "win", offered).Select(m => m.Id).ToList();

        Assert.Equal(2, found.Count);
        Assert.DoesNotContain(AppShortcuts.MirrorAllOnline, found);
    }

    [Fact]
    public void EachMatchCarriesItsGesture()
    {
        var match = CommandSearch.Find(null, "mac").Single(m => m.Id == AppShortcuts.OpenSettings);

        Assert.Equal("⌘,", match.Gesture);

        // And a command with no accelerator says so rather than inventing one.
        Assert.Null(CommandSearch.Find(null, "win").Single(m => m.Id == AppShortcuts.Workspaces).Gesture);
    }

    // --- Ranking -------------------------------------------------------------

    [Fact]
    public void AMatchAtTheStartBeatsOneInTheMiddle()
    {
        Assert.True(CommandSearch.Score("Record every device", "rec")
                  > CommandSearch.Score("Stop recording", "rec"));
    }

    [Fact]
    public void AMatchAtTheStartOfAWordBeatsOneInsideOne()
    {
        Assert.True(CommandSearch.Score("Stop every mirror", "mir")
                  > CommandSearch.Score("Something admiring", "mir"));
    }

    [Fact]
    public void NoMatchScoresNothing()
    {
        Assert.Equal(0, CommandSearch.Score("Fullscreen", "zzz"));
    }

    [Fact]
    public void MatchingIsCaseInsensitive()
    {
        Assert.True(CommandSearch.Score("Fullscreen", "FULL") > 0);
        Assert.True(CommandSearch.Score("Fullscreen", "full") > 0);
    }

    [Fact]
    public void TypingTheStartOfACommandPutsItFirst()
    {
        // The whole point: "set" should offer Settings, not bury it.
        var found = CommandSearch.Find("Settings", "win");

        Assert.NotEmpty(found);
        Assert.StartsWith("Settings", found[0].Description);
    }

    [Fact]
    public void OnlyMatchingCommandsComeBack()
    {
        var found = Ids("wi-fi");

        Assert.NotEmpty(found);
        Assert.All(
            CommandSearch.Find("wi-fi", "win"),
            m => Assert.Contains("Wi-Fi", m.Description, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AQueryMatchingNothingReturnsNothing()
    {
        // Not the full list, which would make the palette useless the moment a
        // typo is made.
        Assert.Empty(Ids("nothing-like-this-at-all"));
    }

    [Fact]
    public void SurroundingSpaceIsIgnored()
    {
        Assert.NotEmpty(Ids("  fullscreen  "));
    }

    [Fact]
    public void TiesKeepTheCataloguesOrder()
    {
        // Which groups a section together rather than scattering it.
        var found = CommandSearch.Find("…", "win").Select(m => m.Id).ToList();
        var catalogue = AppShortcuts.For("win").Select(s => s.Id).ToList();

        var positions = found.Select(id => catalogue.IndexOf(id)).ToList();

        Assert.Equal(positions.OrderBy(p => p), positions);
    }

    // --- Moving through the list ---------------------------------------------

    [Fact]
    public void TheSelectionWrapsAtBothEnds()
    {
        // A palette is a short list reached by holding a key; sticking at the
        // end is not what any palette a user has met does.
        Assert.Equal(0, CommandSearch.Move(2, +1, 3));
        Assert.Equal(2, CommandSearch.Move(0, -1, 3));
    }

    [Fact]
    public void TheSelectionMovesOneAtATime()
    {
        Assert.Equal(1, CommandSearch.Move(0, +1, 3));
        Assert.Equal(0, CommandSearch.Move(1, -1, 3));
    }

    [Fact]
    public void MovingThroughAnEmptyListIsSafe()
    {
        Assert.Equal(0, CommandSearch.Move(0, +1, 0));
        Assert.Equal(0, CommandSearch.Move(5, -1, 0));
    }

    [Theory]
    [InlineData("win")]
    [InlineData("mac")]
    [InlineData("linux")]
    public void EveryCommandIsFindableByItsOwnName(string platform)
    {
        // The palette's contract: if it is in the catalogue, typing its name
        // finds it. A command nobody can reach is a command nobody has.
        foreach (var shortcut in AppShortcuts.For(platform))
        {
            var found = CommandSearch.Find(shortcut.Description, platform);

            Assert.Contains(found, m => m.Id == shortcut.Id);
        }
    }
}
