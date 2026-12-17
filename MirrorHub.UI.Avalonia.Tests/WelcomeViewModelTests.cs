using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using MirrorHub.Core.Models;
using MirrorHub.Core.Settings;
using MirrorHub.UI.Avalonia.ViewModels;
using MirrorHub.UI.Avalonia.Views;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// The first run: stepping through it, and what it does with what it finds.
/// </summary>
public class WelcomeViewModelTests : IDisposable
{
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(), "mirrorhub-welcome-" + Guid.NewGuid().ToString("N"));

    private readonly SettingsStore _store;

    public WelcomeViewModelTests()
    {
        Directory.CreateDirectory(_folder);
        _store = new SettingsStore(Path.Combine(_folder, "settings.json"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { }
    }

    private static SetupFacts Facts(bool healthy = true, params AndroidDevice[] devices)
        => new(
            ServerJarPath: healthy ? "/opt/scrcpy-server" : null,
            DecoderProblem: null,
            AdbWorks: true,
            Devices: devices,
            Platform: "linux");

    private WelcomeViewModel New(
        Func<CancellationToken, Task<SetupFacts>>? probe = null)
        => new(_store, probe ?? (_ => Task.FromResult(Facts())));

    private static AndroidDevice Device(DeviceState state)
        => new("ABC123", state, DeviceTransport.Usb, "Pixel", "pixel");

    // --- Stepping through ---------------------------------------------------

    [Fact]
    public void ItOpensOnTheFirstPage()
    {
        var vm = New();

        Assert.True(vm.IsWelcomePage);
        Assert.False(vm.CanGoBack);
        Assert.Equal("Step 1 of 3", vm.StepText);
        Assert.Equal("Next", vm.NextLabel);
    }

    [Fact]
    public void TheLastPageOffersToFinishRatherThanContinue()
    {
        var vm = New();
        vm.NextCommand.Execute(null);
        vm.NextCommand.Execute(null);

        Assert.True(vm.IsCheckPage);
        Assert.Equal("Finish", vm.NextLabel);
        Assert.True(vm.CanGoBack);
    }

    [Fact]
    public void BackDoesNotRunOffTheStart()
    {
        var vm = New();
        vm.BackCommand.Execute(null);

        Assert.Equal(0, vm.PageIndex);
        Assert.False(vm.BackCommand.CanExecute(null));
    }

    [Fact]
    public void ReachingTheCheckPageRunsTheCheckWithoutBeingAsked()
    {
        // A page of nothing with a Check button beside it is a page people
        // leave without checking.
        var ran = 0;
        var vm = New(_ => { ran++; return Task.FromResult(Facts()); });

        vm.PageIndex = 2;

        Assert.Equal(1, ran);
        Assert.NotEmpty(vm.Checks);
    }

    [Fact]
    public void GoingBackAndForwardDoesNotRunTheCheckAgain()
    {
        var ran = 0;
        var vm = New(_ => { ran++; return Task.FromResult(Facts()); });

        vm.PageIndex = 2;
        vm.PageIndex = 1;
        vm.PageIndex = 2;

        Assert.Equal(1, ran);
    }

    // --- Finishing ----------------------------------------------------------

    [Fact]
    public void FinishingRemembersNotToAskAgain()
    {
        var vm = New();
        var closed = false;
        vm.Finished += () => closed = true;

        vm.PageIndex = 2;
        vm.NextCommand.Execute(null);

        Assert.True(closed);
        Assert.True(_store.Load().FirstRunCompleted);
    }

    [Fact]
    public void UntickingTheBoxBringsTheWizardBackNextTime()
    {
        var vm = New();
        vm.DontShowAgain = false;

        vm.PageIndex = 2;
        vm.NextCommand.Execute(null);

        Assert.False(_store.Load().FirstRunCompleted);
    }

    [Fact]
    public void FinishingKeepsSettingsChangedWhileTheWizardWasOpen()
    {
        // The wizard is modeless enough to outlive a settings edit, and
        // writing back a snapshot taken at construction would silently undo it.
        var vm = New();

        var settings = _store.Load();
        settings.Recording.OutputFolder = "/somewhere/else";
        _store.Save(settings);

        vm.PageIndex = 2;
        vm.NextCommand.Execute(null);

        Assert.Equal("/somewhere/else", _store.Load().Recording.OutputFolder);
        Assert.True(_store.Load().FirstRunCompleted);
    }

    // --- What the check says ------------------------------------------------

    [Fact]
    public async Task AHealthyMachineIsReported ()
    {
        var vm = New();
        await vm.CheckAsync();

        Assert.True(vm.IsReady);
        Assert.All(vm.Checks, c => Assert.Equal("✓", c.Glyph));
        Assert.Contains("in place", vm.CheckStatus);
    }

    [Fact]
    public async Task AMissingServerIsMarkedAndExplained()
    {
        var vm = New(_ => Task.FromResult(Facts(healthy: false)));
        await vm.CheckAsync();

        Assert.False(vm.IsReady);
        var engine = Assert.Single(vm.Checks, c => c.Title == "Mirroring engine");
        Assert.Equal("✕", engine.Glyph);
        Assert.True(engine.HasRemedy);
        Assert.Contains("needs fixing", vm.CheckStatus);
    }

    [Fact]
    public async Task AUdevBlockedDeviceCarriesTheCommandThrough()
    {
        // The reason this page exists: the phone is listed, nothing works, and
        // the phone will never prompt for anything.
        var vm = New(_ => Task.FromResult(Facts(devices: Device(DeviceState.NoPermissions))));
        await vm.CheckAsync();

        var devices = Assert.Single(vm.Checks, c => c.Title == "Devices");

        Assert.Equal("!", devices.Glyph);
        Assert.Contains("android-sdk-platform-tools-common", devices.Remedy);
        Assert.True(devices.HasRemedy);
    }

    [Fact]
    public async Task AWarningStillLetsTheUserGetOn()
    {
        var vm = New(_ => Task.FromResult(Facts(devices: Device(DeviceState.Unauthorized))));
        await vm.CheckAsync();

        Assert.True(vm.IsReady);
    }

    [Fact]
    public async Task EveryCheckIsReadableWithoutSeeingTheColour()
    {
        var vm = New(_ => Task.FromResult(Facts(healthy: false, devices: Device(DeviceState.NoPermissions))));
        await vm.CheckAsync();

        foreach (var check in vm.Checks)
        {
            Assert.Contains(check.Title, check.AccessibleName);
            Assert.Contains(check.Detail, check.AccessibleName);
        }

        // And the states are told apart by words, not only by the glyph.
        Assert.Contains(vm.Checks, c => c.AccessibleName.Contains("not working"));
        Assert.Contains(vm.Checks, c => c.AccessibleName.Contains("needs attention"));
    }

    [Fact]
    public async Task ACheckThatThrowsSaysSoRatherThanLookingClean()
    {
        var vm = New(_ => throw new InvalidOperationException("adb exploded"));
        await vm.CheckAsync();

        Assert.False(vm.IsReady);
        Assert.Empty(vm.Checks);
        Assert.Contains("adb exploded", vm.CheckStatus);
        Assert.False(vm.IsChecking);
    }

    [Fact]
    public async Task CheckingAgainReplacesTheResultsRatherThanAppending()
    {
        var vm = New();
        await vm.CheckAsync();
        var first = vm.Checks.Count;

        await vm.CheckAsync();

        Assert.Equal(first, vm.Checks.Count);
    }

    [Fact]
    public async Task ASecondCheckWhileOneIsRunningIsIgnored()
    {
        var gate = new TaskCompletionSource<SetupFacts>();
        var ran = 0;
        var vm = New(_ => { ran++; return gate.Task; });

        var first = vm.CheckAsync();
        await vm.CheckAsync();          // returns immediately

        Assert.Equal(1, ran);
        Assert.True(vm.IsChecking);

        gate.SetResult(Facts());
        await first;

        Assert.False(vm.IsChecking);
    }
}

/// <summary>
/// The wizard as an actual window, built and laid out.
/// </summary>
/// <remarks>
/// A view model test says nothing about whether the XAML loads. The markup
/// here does two things that only fail at runtime — a colour arriving as a
/// string, and a per-item accessible name — and a wizard that throws on
/// construction would greet every new user with a crash.
/// </remarks>
[Collection(HeadlessCollection.Name)]
public class WelcomeDialogTests : IDisposable
{
    private readonly HeadlessFixture _ui;
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(), "mirrorhub-welcome-ui-" + Guid.NewGuid().ToString("N"));

    private readonly SettingsStore _store;

    public WelcomeDialogTests(HeadlessFixture ui)
    {
        _ui = ui;
        Directory.CreateDirectory(_folder);
        _store = new SettingsStore(Path.Combine(_folder, "settings.json"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { }
    }

    /// <summary>The colour a design token resolves to under the current theme.</summary>
    private static Color Token(string name)
    {
        Application.Current!.TryGetResource(name, Application.Current.ActualThemeVariant, out var brush);
        return ((ISolidColorBrush)brush!).Color;
    }

    private static SetupFacts Blocked() => new(
        ServerJarPath: null,
        DecoderProblem: null,
        AdbWorks: true,
        Devices: [new AndroidDevice("ABC", DeviceState.NoPermissions, DeviceTransport.Usb, "Pixel", "pixel")],
        Platform: "linux");

    /// <summary>
    /// A wizard sitting on its last page with the checks already run.
    /// </summary>
    /// <remarks>
    /// The checks are run here, off the UI thread, rather than by moving the
    /// page once the window is up. Inside a <c>Dispatcher.Invoke</c> the await
    /// inside the check posts its continuation back to the very thread the
    /// test is occupying, so it cannot complete until the test returns — and
    /// the assertions run against an empty list.
    /// </remarks>
    private async Task<WelcomeViewModel> ReadyOnCheckPageAsync()
    {
        var vm = new WelcomeViewModel(_store, _ => Task.FromResult(Blocked()));
        await vm.CheckAsync();
        vm.PageIndex = 2;
        return vm;
    }

    [Fact]
    public async Task TheWindowBuildsAndShowsTheChecks()
    {
        var vm = await ReadyOnCheckPageAsync();

        _ui.OnUi(() =>
        {
            var window = new WelcomeDialog(vm);

            window.Show();
            window.UpdateLayout();

            var texts = window.GetVisualDescendants()
                .OfType<TextBlock>()
                .Select(t => t.Text ?? string.Empty)
                .ToList();

            Assert.Contains(texts, t => t.Contains("Mirroring engine"));
            Assert.Contains(texts, t => t.Contains("Mirroring engine"));
            Assert.Contains(texts, t => t.Contains("not allowed to access"));

            window.Close();
        });
    }

    [Fact]
    public async Task TheStatusColourSurvivesTheBinding()
    {
        // The view model names a design token, not a colour, so a binding that
        // silently fails leaves every check the same grey. Asserted against
        // the palette rather than against a literal: the whole point of the
        // tokens is that the literal is free to change.
        var vm = await ReadyOnCheckPageAsync();

        _ui.OnUi(() =>
        {
            MirrorHub.UI.Avalonia.Themes.ThemeManager.Apply(MirrorHub.Core.Settings.AppTheme.Dark);

            var window = new WelcomeDialog(vm);

            window.Show();
            window.UpdateLayout();

            var glyphs = window.GetVisualDescendants()
                .OfType<TextBlock>()
                .Where(t => t.Text is "✓" or "!" or "✕")
                .ToList();

            Assert.NotEmpty(glyphs);
            Assert.All(glyphs, g => Assert.IsAssignableFrom<ISolidColorBrush>(g.Foreground));

            var colours = glyphs.Select(g => ((ISolidColorBrush)g.Foreground!).Color).ToList();

            // The missing server is the danger colour, the udev-blocked device
            // the warning one. Both present means each came from its own item
            // rather than from one default applied to all of them.
            Assert.Contains(Token("StatusDangerIndicator"), colours);
            Assert.Contains(Token("StatusWarningIndicator"), colours);

            // And nothing fell through to the "token not found" grey.
            Assert.DoesNotContain(Colors.Gray, colours);

            window.Close();
        });
    }

    [Fact]
    public async Task TheUdevCommandIsSelectableSoItCanBeCopied()
    {
        var vm = await ReadyOnCheckPageAsync();

        _ui.OnUi(() =>
        {
            var window = new WelcomeDialog(vm);

            window.Show();
            window.UpdateLayout();

            var command = window.GetVisualDescendants()
                .OfType<SelectableTextBlock>()
                .FirstOrDefault(t => t.Text?.Contains("android-sdk-platform-tools-common") == true);

            Assert.NotNull(command);
            Assert.True(command!.IsVisible);

            window.Close();
        });
    }
}
