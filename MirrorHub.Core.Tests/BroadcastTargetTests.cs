using MirrorHub.Core.Models;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// Typing into every mirrored phone at once is the least reversible thing this
/// application does. The dialog used to do it with an invisible target set and
/// report a single summary line afterwards, so a failure told you that one
/// device had failed but not which.
/// </summary>
public class BroadcastTargetTests
{
    private static BroadcastTargets Three()
    {
        var t = new BroadcastTargets();
        t.Reconcile(new[] { ("a", "Pixel"), ("b", "Galaxy"), ("c", "OnePlus") });
        return t;
    }

    [Fact]
    public void EverythingIsSelectedByDefault()
    {
        var t = Three();

        Assert.Equal(3, t.SelectedCount);
    }

    /// <summary>
    /// A device the user deliberately excluded stays excluded when the list is
    /// rebuilt. Otherwise plugging in a fourth phone would silently re-arm the
    /// one they had just taken out of the blast radius.
    /// </summary>
    [Fact]
    public void ADeselectedDeviceStaysDeselectedAcrossARefresh()
    {
        var t = Three();
        t.Items.First(x => x.Serial == "b").IsSelected = false;

        t.Reconcile(new[] { ("a", "Pixel"), ("b", "Galaxy"), ("c", "OnePlus"), ("d", "Nokia") });

        Assert.False(t.Items.First(x => x.Serial == "b").IsSelected);
        Assert.True(t.Items.First(x => x.Serial == "d").IsSelected);
        Assert.Equal(3, t.SelectedCount);
    }

    [Fact]
    public void SelectAllAndNoneWork()
    {
        var t = Three();

        t.SetAll(false);
        Assert.Equal(0, t.SelectedCount);
        Assert.Empty(t.Selected);

        t.SetAll(true);
        Assert.Equal(3, t.SelectedCount);
    }

    /// <summary>
    /// Each device reports its own outcome, and a failure carries the reason.
    /// "1 failed" with no name is a result you cannot act on.
    /// </summary>
    [Fact]
    public void EachDeviceCarriesItsOwnResult()
    {
        var t = Three();

        t.Items[0].Outcome = SendOutcome.Succeeded;
        t.Items[1].Fail("device offline");

        Assert.Equal("Sent", t.Items[0].Detail);
        Assert.Equal("device offline", t.Items[1].Detail);
        Assert.Equal(string.Empty, t.Items[2].Detail);
    }

    [Fact]
    public void AFailureWithNoMessageStillSaysItFailed()
    {
        var t = Three();
        t.Items[0].Fail(null);

        Assert.Equal("Failed", t.Items[0].Detail);
    }

    /// <summary>
    /// Old outcomes are cleared before a new send, or a device that failed
    /// last time still looks failed while the next attempt is in flight.
    /// </summary>
    [Fact]
    public void OutcomesAreClearedBeforeASecondSend()
    {
        var t = Three();
        t.Items[0].Fail("boom");

        t.ClearOutcomes();

        Assert.All(t.Items, x => Assert.Equal(SendOutcome.None, x.Outcome));
        Assert.All(t.Items, x => Assert.Equal(string.Empty, x.Detail));
    }

    [Theory]
    [InlineData(0, "Select a device")]
    [InlineData(1, "Send to 1 device")]
    [InlineData(4, "Send to 4 devices")]
    public void TheButtonStatesItsBlastRadius(int n, string expected) =>
        Assert.Equal(expected, StatusLabels.SendTo(n));

    [Theory]
    [InlineData(1, "Home to 1 device")]
    [InlineData(3, "Home to 3 devices")]
    public void SoDoTheKeyButtons(int n, string expected) =>
        Assert.Equal(expected, StatusLabels.KeyTo("Home", n));
}
