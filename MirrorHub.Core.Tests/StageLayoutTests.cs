using MirrorHub.Core.Models;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// The stage's placement rules, decided without a window.
///
/// Focus mode and fullscreen both reparent tiles, and they compose. Getting
/// that wrong does not produce a wrong colour, it produces a tile parented to
/// two containers or to none — and the machine this was written on cannot
/// start a mirror at all, so none of it could be checked by looking.
/// </summary>
public class StageLayoutTests
{
    private static StageLayout Three()
    {
        var s = new StageLayout();
        s.Add("a");
        s.Add("b");
        s.Add("c");
        return s;
    }

    [Fact]
    public void WithoutFocusEveryTileIsInTheGrid()
    {
        var s = Three();

        Assert.False(s.IsFocusMode);
        Assert.All(s.Order, x => Assert.Equal(StageSlot.Grid, s.SlotOf(x)));
    }

    [Fact]
    public void FocusPutsOneOnTheStageAndTheRestInTheFilmstrip()
    {
        var s = Three();
        s.ToggleFocus("b");

        Assert.Equal(StageSlot.Stage, s.SlotOf("b"));
        Assert.Equal(StageSlot.Filmstrip, s.SlotOf("a"));
        Assert.Equal(StageSlot.Filmstrip, s.SlotOf("c"));
    }

    [Fact]
    public void FocusingTheFocusedTileLeavesFocusMode()
    {
        var s = Three();
        s.ToggleFocus("b");
        s.ToggleFocus("b");

        Assert.False(s.IsFocusMode);
        Assert.Equal(StageSlot.Grid, s.SlotOf("b"));
    }

    /// <summary>
    /// The composition rule. Leaving fullscreen returns to whatever was
    /// underneath it — which, if the user was in focus mode, is focus mode.
    /// Dropping them back to the grid would discard a choice they made.
    /// </summary>
    [Fact]
    public void FullscreenComposesWithFocusRatherThanReplacingIt()
    {
        var s = Three();
        s.ToggleFocus("b");
        s.ToggleFullscreen("b");

        Assert.Equal(StageSlot.Fullscreen, s.SlotOf("b"));
        Assert.True(s.IsFocusMode);

        s.ExitFullscreen();

        Assert.Equal(StageSlot.Stage, s.SlotOf("b"));
        Assert.Equal(StageSlot.Filmstrip, s.SlotOf("a"));
    }

    /// <summary>
    /// While one tile fills the window there is no filmstrip on screen, so
    /// nothing can be in it. Reporting Filmstrip here would have MainWindow
    /// parent tiles into a container that is collapsed.
    /// </summary>
    [Fact]
    public void NothingIsInTheFilmstripWhileATileIsFullscreen()
    {
        var s = Three();
        s.ToggleFocus("b");
        s.ToggleFullscreen("b");

        Assert.Equal(StageSlot.Grid, s.SlotOf("a"));
        Assert.Equal(StageSlot.Grid, s.SlotOf("c"));
    }

    /// <summary>
    /// The awkward one: the focused device goes away. Focus moves along rather
    /// than evaporating, because dropping the user back to a grid they did not
    /// ask for, mid-task, is worse than picking the neighbour for them.
    /// </summary>
    [Fact]
    public void LosingTheFocusedDeviceMovesFocusAlongInsteadOfEndingIt()
    {
        var s = Three();
        s.ToggleFocus("b");
        s.Remove("b");

        Assert.True(s.IsFocusMode);
        Assert.Equal("c", s.Focused);
    }

    [Fact]
    public void LosingTheLastTileEndsFocusMode()
    {
        var s = new StageLayout();
        s.Add("only");
        s.ToggleFocus("only");
        s.Remove("only");

        Assert.False(s.IsFocusMode);
        Assert.Null(s.Focused);
    }

    /// <summary>Removing the last tile in the order focuses the one before it.</summary>
    [Fact]
    public void LosingTheLastInOrderFocusesItsPredecessor()
    {
        var s = Three();
        s.ToggleFocus("c");
        s.Remove("c");

        Assert.Equal("b", s.Focused);
    }

    [Fact]
    public void LosingAnUnfocusedTileLeavesFocusAlone()
    {
        var s = Three();
        s.ToggleFocus("b");
        s.Remove("a");

        Assert.Equal("b", s.Focused);
        Assert.Equal(new[] { "b", "c" }, s.Order);
    }

    [Fact]
    public void AFullscreenTileGoingAwayLeavesFullscreen()
    {
        var s = Three();
        s.ToggleFullscreen("a");
        s.Remove("a");

        Assert.Null(s.Fullscreen);
    }

    [Theory]
    [InlineData(1, "c")]
    [InlineData(-1, "a")]
    public void FocusStepsAlongTheOrder(int step, string expected)
    {
        var s = Three();
        s.ToggleFocus("b");
        s.FocusNext(step);

        Assert.Equal(expected, s.Focused);
    }

    /// <summary>
    /// Stepping wraps. Walking off the end of a three-device fleet and finding
    /// nothing focused would be a dead end at exactly the moment the user is
    /// moving quickly.
    /// </summary>
    [Fact]
    public void SteppingWrapsAtBothEnds()
    {
        var s = Three();

        s.ToggleFocus("c");
        s.FocusNext(1);
        Assert.Equal("a", s.Focused);

        s.FocusNext(-1);
        Assert.Equal("c", s.Focused);
    }

    [Fact]
    public void SteppingDoesNothingOutsideFocusMode()
    {
        var s = Three();
        s.FocusNext(1);

        Assert.Null(s.Focused);
    }

    /// <summary>
    /// A device that is not on the stage cannot be focused or expanded. The
    /// sidebar can name a device that has no tile, and following that through
    /// would leave the stage pointing at nothing.
    /// </summary>
    [Fact]
    public void ADeviceWithNoTileCannotBeFocusedOrExpanded()
    {
        var s = Three();

        s.ToggleFocus("nope");
        s.ToggleFullscreen("nope");

        Assert.Null(s.Focused);
        Assert.Null(s.Fullscreen);
    }

    [Fact]
    public void AddingTheSameDeviceTwiceDoesNotDuplicateIt()
    {
        var s = new StageLayout();
        s.Add("a");
        s.Add("a");

        Assert.Equal(new[] { "a" }, s.Order);
    }

    /// <summary>
    /// A hand-made arrangement survives a trip through focus mode.
    ///
    /// The grid is reordered by moving items in the visual container, and this
    /// list is what rebuilds that container on the way out of focus mode. If
    /// the two drift, focusing and unfocusing silently undoes the user's work,
    /// which is the kind of bug people blame on themselves.
    /// </summary>
    [Fact]
    public void DraggingOneTileOntoAnotherChangesTheOrder()
    {
        var s = Three();
        s.Move("c", "a");

        Assert.Equal(new[] { "c", "a", "b" }, s.Order);
    }

    [Fact]
    public void MovingADeviceThatIsNotThereChangesNothing()
    {
        var s = Three();
        s.Move("nope", "a");
        s.Move("a", "nope");

        Assert.Equal(new[] { "a", "b", "c" }, s.Order);
    }

    /// <summary>Reordering does not disturb who is focused.</summary>
    [Fact]
    public void ReorderingKeepsTheFocus()
    {
        var s = Three();
        s.ToggleFocus("b");
        s.Move("c", "a");

        Assert.Equal("b", s.Focused);
        Assert.Equal(StageSlot.Stage, s.SlotOf("b"));
    }
}

