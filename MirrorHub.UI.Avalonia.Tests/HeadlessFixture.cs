using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// Boots Avalonia without a display so real controls can be built, laid out
/// and driven in a test.
/// </summary>
/// <remarks>
/// <para>
/// The interactions worth covering here are the ones that cannot be checked on
/// a build machine, and in one case not by hand at all: which tile a gesture
/// expands when several are on screen only goes wrong with more than one
/// device attached.
/// </para>
/// <para>
/// A bare <see cref="Application"/> rather than MirrorHub's own — the real one
/// resolves adb, probes FFmpeg on startup, none of
/// which a control test should touch.
/// </para>
/// </remarks>
public sealed class HeadlessFixture : IDisposable
{
    private readonly Thread _uiThread;
    private readonly CancellationTokenSource _shutdown = new();

    public HeadlessFixture()
    {
        var ready = new ManualResetEventSlim();

        // Avalonia's dispatcher belongs to the thread that set it up, so the
        // whole framework lives on one thread for the fixture's lifetime and
        // work is posted to it.
        _uiThread = new Thread(() =>
        {
            AppBuilder.Configure<Application>()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true })
                .SetupWithoutStarting();

            // The same theme the app uses. Without one, every templated control
            // is an empty box: a themeless ItemsControl reports its four items
            // and produces no children at all, because there is no template to
            // build them from. Anything that inspects what a list actually drew
            // silently passes against nothing.
            Application.Current!.Styles.Add(new FluentTheme());
            Application.Current.RequestedThemeVariant = ThemeVariant.Dark;

            ready.Set();
            Dispatcher.UIThread.MainLoop(_shutdown.Token);
        })
        {
            IsBackground = true,
            Name = "avalonia-headless",
        };

        // Windows-only, and only a hint: the headless platform has no COM to
        // apartment-bind to. Set where it is supported, skipped elsewhere so
        // this compiles for the macOS and Linux CI legs.
        if (OperatingSystem.IsWindows()) _uiThread.SetApartmentState(ApartmentState.STA);

        _uiThread.Start();

        Assert.True(ready.Wait(TimeSpan.FromSeconds(30)), "Avalonia headless setup timed out");
    }

    /// <summary>Runs <paramref name="action"/> on the UI thread and rethrows anything it throws.</summary>
    public void OnUi(Action action)
    {
        Exception? captured = null;

        Dispatcher.UIThread.Invoke(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
        });

        if (captured is not null)
            throw new InvalidOperationException($"{captured.GetType().Name}: {captured.Message}", captured);
    }

    public void Dispose() => _shutdown.Cancel();
}

[CollectionDefinition(Name)]
public sealed class HeadlessCollection : ICollectionFixture<HeadlessFixture>
{
    public const string Name = "avalonia-headless";
}
