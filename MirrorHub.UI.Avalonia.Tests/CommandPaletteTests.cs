using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using MirrorHub.Core.Input;
using MirrorHub.UI.Avalonia.ViewModels;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// Running a command by typing its name.
/// </summary>
/// <remarks>
/// The matching and ranking are tested in Core. What is here is the behaviour
/// a list and a selection make possible: that Enter runs what is highlighted,
/// that the highlight cannot end up on something the user never looked at, and
/// that the palette lists only what the window can actually do.
/// </remarks>
public class CommandPaletteTests
{
    private readonly List<string> _ran = new();

    private Dictionary<string, ICommand> Commands(params string[] ids)
        => ids.ToDictionary(id => id, id => (ICommand)new RelayCommand(() => _ran.Add(id)));

    private Dictionary<string, ICommand> AllCommands()
        => Commands(AppShortcuts.For("win").Select(s => s.Id).ToArray());

    private CommandPaletteViewModel New(Dictionary<string, ICommand>? commands = null)
        => new(commands ?? AllCommands(), "win");

    // --- What it lists --------------------------------------------------------

    [Fact]
    public void ItOpensListingEverything()
    {
        var palette = New();

        Assert.Equal(AppShortcuts.For("win").Count, palette.Results.Count);
        Assert.True(palette.HasResults);
    }

    [Fact]
    public void ItListsOnlyWhatTheWindowOffers()
    {
        // A palette listing something that does nothing when chosen is worse
        // than one that is shorter.
        var palette = New(Commands(AppShortcuts.StopAll, AppShortcuts.OpenSettings));

        Assert.Equal(2, palette.Results.Count);
    }

    [Fact]
    public void EachRowShowsItsShortcut()
    {
        // A palette that only runs commands teaches nothing; the key beside
        // the name is how people stop needing it.
        var palette = New();
        var stopAll = palette.Results.Single(r => r.Id == AppShortcuts.StopAll);

        Assert.Equal("Ctrl+Shift+S", stopAll.Gesture);
        Assert.True(stopAll.HasGesture);
    }

    [Fact]
    public void ACommandWithNoShortcutSaysSoRatherThanShowingBlank()
    {
        var workspaces = New().Results.Single(r => r.Id == AppShortcuts.Workspaces);

        Assert.Null(workspaces.Gesture);
        Assert.False(workspaces.HasGesture);
    }

    [Fact]
    public void TypingNarrowsTheList()
    {
        var palette = New();
        palette.Query = "wi-fi";

        Assert.NotEmpty(palette.Results);
        Assert.True(palette.Results.Count < AppShortcuts.For("win").Count);
    }

    [Fact]
    public void AQueryMatchingNothingSaysSo()
    {
        var palette = New();
        palette.Query = "nothing-like-this";

        Assert.Empty(palette.Results);
        Assert.False(palette.HasResults);
        Assert.Contains("nothing-like-this", palette.EmptyMessage);
    }

    // --- The selection --------------------------------------------------------

    [Fact]
    public void TypingReturnsTheHighlightToTheTop()
    {
        // Keeping the index would leave the highlight on whatever now happens
        // to sit there, and Enter would run a command nobody looked at.
        var palette = New();
        palette.MoveSelection(+3);
        Assert.Equal(3, palette.SelectedIndex);

        palette.Query = "wi";

        Assert.Equal(0, palette.SelectedIndex);
    }

    [Fact]
    public void TheSelectionWraps()
    {
        var palette = New(Commands(AppShortcuts.StopAll, AppShortcuts.OpenSettings));

        palette.MoveSelection(-1);
        Assert.Equal(1, palette.SelectedIndex);

        palette.MoveSelection(+1);
        Assert.Equal(0, palette.SelectedIndex);
    }

    // --- Running --------------------------------------------------------------

    [Fact]
    public void EnterRunsWhatIsHighlighted()
    {
        var palette = New();
        palette.Query = "Stop every mirror";

        Assert.True(palette.RunSelected());
        Assert.Equal([AppShortcuts.StopAll], _ran);
    }

    [Fact]
    public void ItClosesBeforeTheCommandRuns()
    {
        // Several of these open a dialog, and a palette still floating over it
        // would be on top of the thing it just opened. Read from inside the
        // command, because that is the only moment the ordering is observable.
        var openWhileRunning = true;

        var commands = new Dictionary<string, ICommand>();
        var palette = new CommandPaletteViewModel(commands, "win");

        commands[AppShortcuts.StopAll] = new RelayCommand(() => openWhileRunning = palette.IsOpen);

        // Rebuilt now the map has an entry: the palette reads it at
        // construction, which is what keeps it from listing what does not exist.
        palette = new CommandPaletteViewModel(commands, "win");
        palette.Open();

        Assert.True(palette.RunSelected());
        Assert.False(openWhileRunning);
        Assert.False(palette.IsOpen);
    }

    [Fact]
    public void RunningWithNothingToRunIsSafe()
    {
        var palette = New();
        palette.Query = "nothing-like-this";

        Assert.False(palette.RunSelected());
        Assert.Empty(_ran);
    }

    [Fact]
    public void ClickingARowRunsIt()
    {
        var palette = New();
        var row = palette.Results.Single(r => r.Id == AppShortcuts.OpenSettings);

        palette.RunCommand.Execute(row);

        Assert.Equal([AppShortcuts.OpenSettings], _ran);
    }

    // --- Opening and closing --------------------------------------------------

    [Fact]
    public void OpeningClearsTheLastSearch()
    {
        // A palette that reopens showing the last search is one you have to
        // clear before using, every time.
        var palette = New();
        palette.Query = "wi-fi";

        palette.Open();

        Assert.Null(palette.Query);
        Assert.Equal(AppShortcuts.For("win").Count, palette.Results.Count);
    }

    [Fact]
    public void OpeningAsksForTheCaret()
    {
        var palette = New();
        var focused = false;
        palette.FocusRequested += () => focused = true;

        palette.Open();

        Assert.True(palette.IsOpen);
        Assert.True(focused);
    }

    [Fact]
    public void ClosingLeavesItClosed()
    {
        var palette = New();
        palette.Open();
        palette.CloseCommand.Execute(null);

        Assert.False(palette.IsOpen);
        Assert.Empty(_ran);
    }
}
