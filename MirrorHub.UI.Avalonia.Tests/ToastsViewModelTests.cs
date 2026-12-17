using Avalonia.Media;
using MirrorHub.Core.Notifications;
using MirrorHub.Core.Settings;
using MirrorHub.UI.Avalonia.Themes;
using MirrorHub.UI.Avalonia.Converters;
using MirrorHub.UI.Avalonia.ViewModels;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// Toasts as the shell uses them.
/// </summary>
/// <remarks>
/// The stack's own rules — coalescing, what is sticky, what gets pushed out
/// first — are tested in Core, shared with the WPF build. What is left here is
/// the wiring: that the shorthand produces the right kind, that dismissing
/// works, and that the visual encoding does not rest on colour alone.
/// </remarks>
[Collection(HeadlessCollection.Name)]
public class ToastsViewModelTests
{
    private readonly HeadlessFixture _ui;

    public ToastsViewModelTests(HeadlessFixture ui) => _ui = ui;

    /// <summary>
    /// Runs on the headless UI thread, with the clock started.
    /// </summary>
    /// <remarks>
    /// The clock is what needs a UI thread — a DispatcherTimer binds the
    /// dispatcher to whatever thread creates it. Everything else about a toast
    /// works without one, which is why <see cref="ToastsViewModel.Start"/> is
    /// separate from the constructor.
    /// </remarks>
    private void OnUi(Action<ToastsViewModel> test) => _ui.OnUi(() =>
    {
        using var toasts = new ToastsViewModel();
        toasts.Start();
        test(toasts);
    });

    [Fact]
    public void NothingIsShownUntilSomethingHappens()
    {
        OnUi(toasts =>
        {
            Assert.Empty(toasts.Visible);
            Assert.False(toasts.HasAny);
        });
    }

    [Fact]
    public void EachShorthandProducesItsOwnKind()
    {
        OnUi(toasts =>
        {
            toasts.Success("a");
            toasts.Warning("b");
            toasts.Error("c");

            Assert.Equal(
                [ToastKind.Success, ToastKind.Warning, ToastKind.Error],
                toasts.Visible.Select(t => t.Kind));
        });
    }

    [Fact]
    public void AnErrorDoesNotTimeOut()
    {
        // The one notification a user most needs to read is the one they are
        // most likely to miss.
        OnUi(toasts =>
        {
            var entry = toasts.Show(new Toast(ToastKind.Error, "It failed"));

            Assert.Null(entry.ExpiresAt);
        });
    }

    [Fact]
    public void AnOrdinaryToastDoesTimeOut()
    {
        OnUi(toasts => Assert.NotNull(toasts.Show(new Toast(ToastKind.Success, "Saved")).ExpiresAt));
    }

    [Fact]
    public void RepeatsFoldIntoOneWithACount()
    {
        // Six devices dropping at once is one toast saying six, not six
        // shoving each other off the screen.
        OnUi(toasts =>
        {
            for (var i = 0; i < 4; i++)
            {
                toasts.Show(new Toast(ToastKind.Warning, $"Device {i} disconnected")
                {
                    CoalesceKey = "device-disconnected",
                    CountedTitleFormat = "{0} devices disconnected",
                });
            }

            var entry = Assert.Single(toasts.Visible);
            Assert.Equal(4, entry.Count);
            Assert.Equal("4 devices disconnected", entry.Title);
        });
    }

    [Fact]
    public void DismissingRemovesJustThatOne()
    {
        OnUi(toasts =>
        {
            toasts.Success("a");
            var second = toasts.Show(new Toast(ToastKind.Success, "b"));

            toasts.DismissCommand.Execute(second);

            Assert.Equal("a", Assert.Single(toasts.Visible).Title);
        });
    }

    [Fact]
    public void DismissAllClearsEvenTheStickyOnes()
    {
        OnUi(toasts =>
        {
            toasts.Error("stays until dismissed");
            toasts.DismissAllCommand.Execute(null);

            Assert.Empty(toasts.Visible);
            Assert.False(toasts.HasAny);
        });
    }

    [Fact]
    public void PausingHoldsTheCountdownAndResumingRestartsIt()
    {
        // A notification that vanishes while being read is the complaint
        // toasts always attract.
        OnUi(toasts =>
        {
            var entry = toasts.Show(new Toast(ToastKind.Success, "Saved"));

            toasts.Pause(entry);
            Assert.True(entry.IsPaused);
            Assert.Null(entry.ExpiresAt);

            toasts.Resume(entry);
            Assert.False(entry.IsPaused);
            Assert.NotNull(entry.ExpiresAt);
        });
    }

    [Fact]
    public void OnlyThreeAreShownAtOnce()
    {
        OnUi(toasts =>
        {
            for (var i = 0; i < 6; i++) toasts.Show(new Toast(ToastKind.Info, $"n{i}"));

            Assert.Equal(3, toasts.Visible.Count);
            Assert.Equal(3, toasts.Hidden);
        });
    }

    [Fact]
    public void AStickyErrorIsNotTheOnePushedOut()
    {
        // The stack drops the oldest transient before it drops something the
        // user has to read.
        OnUi(toasts =>
        {
            toasts.Error("read me");
            for (var i = 0; i < 5; i++) toasts.Show(new Toast(ToastKind.Info, $"n{i}"));

            Assert.Contains(toasts.Visible, t => t.Title == "read me");
        });
    }

    // --- The visual encoding ------------------------------------------------

    [Fact]
    public void ColourIsNeverTheOnlySignal()
    {
        // Every kind has a distinct glyph as well, so telling an error from a
        // success does not depend on seeing red against green. No UI thread
        // needed: a glyph is a string.
        var glyphs = new ToastKindToGlyphConverter();

        var byKind = Enum.GetValues<ToastKind>()
            .Select(k => (string)glyphs.Convert(k, typeof(string), null, null!))
            .ToList();

        Assert.Equal(byKind.Count, byKind.Distinct().Count());
    }

    [Fact]
    public void EveryKindHasItsOwnColour()
    {
        // On the UI thread, because the colours now come from the palette
        // rather than from literals — and against a named theme, so this does
        // not depend on whichever one another test applied last.
        _ui.OnUi(() =>
        {
            ThemeManager.Apply(AppTheme.Dark);

            var brushes = new ToastKindToBrushConverter();

            var colours = Enum.GetValues<ToastKind>()
                .Select(k => brushes.Convert(k, typeof(object), null, null!).ToString())
                .ToList();

            Assert.Equal(colours.Count, colours.Distinct().Count());

            // And none of them fell back to the "token not found" grey.
            Assert.DoesNotContain(Brushes.Gray.ToString(), colours);
        });
    }

    [Fact]
    public void TheCountBadgeIsAbsentUntilThereIsMoreThanOne()
    {
        // "×1" on every toast would be noise.
        var badge = new ToastCountToBadgeConverter();

        Assert.Null(badge.Convert(1, typeof(string), null, null!));
        Assert.Equal("×4", badge.Convert(4, typeof(string), null, null!));
    }
}
