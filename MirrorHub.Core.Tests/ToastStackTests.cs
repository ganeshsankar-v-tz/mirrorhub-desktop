using MirrorHub.Core.Notifications;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// The rules the toast stack follows, tested without drawing anything.
///
/// Time is passed in rather than read from the clock, so "eight seconds later"
/// is a value and not a sleep.
/// </summary>
public class ToastStackTests
{
    private static readonly DateTimeOffset T0 =
        new(2026, 9, 21, 12, 0, 0, TimeSpan.Zero);

    private static Toast Saved(string? detail = null) =>
        new(ToastKind.Success, "Screenshot saved", detail)
        {
            CoalesceKey = "screenshot",
            CountedTitleFormat = "{0} screenshots saved",
        };

    /* ------------------------------------------------------------ dwell -- */

    [Theory]
    [InlineData(ToastKind.Success, 4)]
    [InlineData(ToastKind.Info, 4)]
    [InlineData(ToastKind.Warning, 8)]
    public void TransientsExpireAfterTheirDwell(ToastKind kind, int seconds)
    {
        var toast = new Toast(kind, "Something happened");
        Assert.Equal(TimeSpan.FromSeconds(seconds), toast.Dwell);
    }

    [Fact]
    public void AnActionBuysMoreTime()
    {
        // Reading a notification and then deciding whether to act on it takes
        // longer than reading it.
        var plain = new Toast(ToastKind.Success, "Recording saved");
        var withAction = plain with { ActionLabel = "Show in folder" };

        Assert.Equal(TimeSpan.FromSeconds(4), plain.Dwell);
        Assert.Equal(TimeSpan.FromSeconds(8), withAction.Dwell);
    }

    [Theory]
    [InlineData(ToastKind.Error)]
    [InlineData(ToastKind.Progress)]
    public void ErrorsAndProgressNeverExpireOnTheirOwn(ToastKind kind)
    {
        // The notification a user most needs to read is the one they are most
        // likely to miss.
        var toast = new Toast(kind, "Couldn't install app.apk");
        Assert.Null(toast.Dwell);
        Assert.True(toast.IsSticky);
    }

    [Fact]
    public void PruneRemovesOnlyWhatHasActuallyExpired()
    {
        var stack = new ToastStack();
        stack.Show(new Toast(ToastKind.Success, "Four seconds"), T0);
        stack.Show(new Toast(ToastKind.Warning, "Eight seconds"), T0);
        stack.Show(new Toast(ToastKind.Error, "Sticky"), T0);

        Assert.Empty(stack.Prune(T0.AddSeconds(3)));
        Assert.Equal(3, stack.Visible.Count);

        Assert.Single(stack.Prune(T0.AddSeconds(5)));
        Assert.Equal(2, stack.Visible.Count);

        Assert.Single(stack.Prune(T0.AddSeconds(9)));
        Assert.Single(stack.Visible);

        // And the error is still there an hour later.
        Assert.Empty(stack.Prune(T0.AddHours(1)));
        Assert.Single(stack.Visible);
    }

    /* -------------------------------------------------------- coalescing -- */

    [Fact]
    public void RepeatsCoalesceInsteadOfQueueing()
    {
        var stack = new ToastStack();

        stack.Show(Saved("Pixel 8 Pro"), T0);
        stack.Show(Saved("Galaxy S23"), T0.AddMilliseconds(400));
        stack.Show(Saved("Redmi Note 12"), T0.AddMilliseconds(900));
        stack.Show(Saved("Pixel 6a"), T0.AddMilliseconds(1200));

        var only = Assert.Single(stack.Visible);
        Assert.Equal(4, only.Count);
        Assert.Equal("4 screenshots saved", only.Title);
    }

    [Fact]
    public void ACoalescedToastKeepsTheNewestDetail()
    {
        var stack = new ToastStack();
        stack.Show(Saved("Pixel 8 Pro"), T0);
        stack.Show(Saved("Galaxy S23"), T0.AddSeconds(1));

        Assert.Equal("Galaxy S23", stack.Visible[0].Detail);
    }

    [Fact]
    public void ARepeatResetsTheDwell()
    {
        var stack = new ToastStack();
        stack.Show(Saved(), T0);

        // Three seconds in, one second from expiry, another arrives.
        stack.Show(Saved(), T0.AddSeconds(3));

        // The original deadline passes and it is still there.
        Assert.Empty(stack.Prune(T0.AddSeconds(4.5)));
        Assert.Single(stack.Visible);

        // It goes four seconds after the repeat, not after the first.
        Assert.Single(stack.Prune(T0.AddSeconds(7.5)));
    }

    [Fact]
    public void ARepeatLongAfterTheEventStartsANewToast()
    {
        var stack = new ToastStack();
        stack.Show(Saved(), T0);
        stack.Show(Saved(), T0.AddMinutes(1));

        // A screenshot a minute later is a separate act, not a repeat of the
        // first one.
        Assert.Equal(2, stack.Visible.Count);
        Assert.All(stack.Visible, e => Assert.Equal(1, e.Count));
    }

    [Fact]
    public void ToastsWithoutACoalesceKeyNeverMerge()
    {
        var stack = new ToastStack();
        stack.Show(new Toast(ToastKind.Info, "Pixel 8 Pro connected"), T0);
        stack.Show(new Toast(ToastKind.Info, "Galaxy S23 connected"), T0);

        Assert.Equal(2, stack.Visible.Count);
    }

    /* ---------------------------------------------------------- overflow -- */

    [Fact]
    public void AtMostThreeAreVisibleAndTheRestAreCounted()
    {
        var stack = new ToastStack();
        for (var i = 0; i < 5; i++)
            stack.Show(new Toast(ToastKind.Info, $"Event {i}"), T0.AddSeconds(i * 0.1));

        Assert.Equal(3, stack.Visible.Count);
        Assert.Equal(2, stack.Hidden);
    }

    [Fact]
    public void TheNewestAreTheOnesShown()
    {
        var stack = new ToastStack();
        for (var i = 0; i < 5; i++)
            stack.Show(new Toast(ToastKind.Info, $"Event {i}"), T0.AddSeconds(i * 0.1));

        Assert.Equal(new[] { "Event 2", "Event 3", "Event 4" },
                     stack.Visible.Select(e => e.Title));
    }

    [Fact]
    public void AStickyErrorIsNotPushedOffByChatter()
    {
        // The whole point of a sticky toast is that it waits to be read. A
        // burst of routine success must not evict it.
        var stack = new ToastStack();
        stack.Show(new Toast(ToastKind.Error, "Couldn't install app.apk"), T0);

        for (var i = 0; i < 5; i++)
            stack.Show(new Toast(ToastKind.Success, $"Screenshot {i}"), T0.AddSeconds(i * 0.1));

        Assert.Contains(stack.Visible, e => e.Kind == ToastKind.Error);
    }

    /* ------------------------------------------------------------ pause -- */

    [Fact]
    public void HoveringPausesTheDwell()
    {
        var stack = new ToastStack();
        var entry = stack.Show(new Toast(ToastKind.Success, "Recording saved"), T0);

        stack.Pause(entry);
        Assert.True(entry.IsPaused);
        Assert.Null(entry.ExpiresAt);

        // It survives what would have been its deadline.
        Assert.Empty(stack.Prune(T0.AddSeconds(30)));
        Assert.Single(stack.Visible);
    }

    [Fact]
    public void LeavingResumesWithTheTimeThatWasLeft()
    {
        var stack = new ToastStack();
        var entry = stack.Show(new Toast(ToastKind.Success, "Recording saved"), T0);

        stack.Pause(entry);
        var resumedAt = DateTimeOffset.UtcNow;
        stack.Resume(entry, resumedAt);

        Assert.False(entry.IsPaused);
        Assert.NotNull(entry.ExpiresAt);
        Assert.True(entry.ExpiresAt > resumedAt.AddSeconds(-1));
    }

    /* ---------------------------------------------------------- dismiss -- */

    [Fact]
    public void DismissingOneLeavesTheRest()
    {
        var stack = new ToastStack();
        var a = stack.Show(new Toast(ToastKind.Info, "A"), T0);
        stack.Show(new Toast(ToastKind.Info, "B"), T0);

        stack.Dismiss(a);

        Assert.Single(stack.Visible);
        Assert.Equal("B", stack.Visible[0].Title);
    }

    [Fact]
    public void DismissAllClearsStickyErrorsToo()
    {
        var stack = new ToastStack();
        stack.Show(new Toast(ToastKind.Error, "Boom"), T0);
        stack.Show(new Toast(ToastKind.Info, "Fine"), T0);

        stack.DismissAll();

        Assert.Empty(stack.Visible);
        Assert.Equal(0, stack.Hidden);
    }

    [Fact]
    public void AMaxOfZeroIsRejectedRatherThanSilentlyHidingEverything()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ToastStack(0));
    }
}
