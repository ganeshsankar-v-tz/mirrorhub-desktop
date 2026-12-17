using MirrorHub.App;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// WPF's answer to "the focused element was removed" is nowhere.
///
/// Close a tile with the keyboard, or let a device disconnect while its row is
/// focused, and the focus ring disappears: the next Tab starts again from the
/// top of the window, and a screen reader announces nothing because nothing is
/// focused. A sighted mouse user never notices. Anyone else has lost their
/// place.
/// </summary>
public class FocusRecoveryTests
{
    /// <summary>
    /// The item that takes the removed one's place. Moving down the list is
    /// what every file manager and mail client does: you were working through
    /// these, and the next one is where you were going.
    /// </summary>
    [Fact]
    public void FocusMovesToWhateverTookThePlace()
    {
        // Removed index 1 of 4, leaving 3.
        Assert.Equal(1, FocusRecovery.After(removedIndex: 1, remaining: 3));
    }

    /// <summary>
    /// Removing the last item has nothing below it, so focus moves up rather
    /// than off the end.
    /// </summary>
    [Fact]
    public void RemovingTheLastItemFocusesTheNewLast()
    {
        Assert.Equal(2, FocusRecovery.After(removedIndex: 3, remaining: 3));
    }

    [Fact]
    public void RemovingTheFirstItemFocusesTheNewFirst()
    {
        Assert.Equal(0, FocusRecovery.After(removedIndex: 0, remaining: 3));
    }

    /// <summary>
    /// An empty list still needs somewhere to Tab from, so the container takes
    /// focus rather than nothing taking it.
    /// </summary>
    [Fact]
    public void AnEmptyListHandsFocusToItsContainer()
    {
        Assert.Equal(FocusRecovery.Container, FocusRecovery.After(0, remaining: 0));
    }

    [Fact]
    public void AnUnknownPositionFallsToTheTop()
    {
        Assert.Equal(0, FocusRecovery.After(removedIndex: -1, remaining: 5));
    }

    /// <summary>
    /// Focus is only rescued when it was actually lost. Stealing it because a
    /// background device dropped off would yank the caret out of whatever the
    /// user was typing — a worse bug than the one being fixed.
    /// </summary>
    [Fact]
    public void FocusIsOnlyRescuedWhenItWasActuallyLost()
    {
        Assert.True(FocusRecovery.ShouldRecover(removedHadFocus: true));
        Assert.False(FocusRecovery.ShouldRecover(removedHadFocus: false));
    }

    /// <summary>
    /// Walking a whole list from the bottom never lands outside it — the case
    /// an off-by-one here would produce, once, on the last removal.
    /// </summary>
    [Fact]
    public void RepeatedRemovalsStayInRange()
    {
        var count = 5;

        for (var i = count - 1; i >= 0; i--)
        {
            count--;
            var next = FocusRecovery.After(i, count);

            Assert.True(next == FocusRecovery.Container || (next >= 0 && next < count),
                $"After removing {i} of {count + 1}, focus went to {next}.");
        }
    }
}
