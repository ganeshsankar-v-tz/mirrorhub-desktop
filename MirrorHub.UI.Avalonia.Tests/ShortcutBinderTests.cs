using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using MirrorHub.Core.Adb;
using MirrorHub.Core.Input;
using MirrorHub.Core.Settings;
using MirrorHub.UI.Avalonia.Input;
using MirrorHub.UI.Avalonia.ViewModels;
using MirrorHub.UI.Avalonia.Views;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// The shortcut catalogue meeting Avalonia.
/// </summary>
/// <remarks>
/// The macOS half of this cannot be tried from a Windows machine or a Linux
/// build agent, and the way it fails is not a crash — it is a menu that shows
/// the right words against a chord that does nothing, or one that runs the
/// command twice. Both are worth a test.
/// </remarks>
[Collection(HeadlessCollection.Name)]
public class ShortcutBinderTests
{
    private readonly HeadlessFixture _ui;

    public ShortcutBinderTests(HeadlessFixture ui) => _ui = ui;

    private static Dictionary<string, ICommand> AllCommands(Action<string>? onRun = null)
        => AppShortcuts.For("win").ToDictionary(
            s => s.Id,
            s => (ICommand)new RelayCommand(() => onRun?.Invoke(s.Id)));

    // --- Modifiers ----------------------------------------------------------

    [Fact]
    public void PrimaryIsCommandOnMacAndControlElsewhere()
    {
        Assert.Equal(KeyModifiers.Meta, ShortcutBinder.ToModifiers(Accel.Primary, "mac"));
        Assert.Equal(KeyModifiers.Control, ShortcutBinder.ToModifiers(Accel.Primary, "win"));
        Assert.Equal(KeyModifiers.Control, ShortcutBinder.ToModifiers(Accel.Primary, "linux"));
    }

    [Fact]
    public void ControlAndCommandAreBothPressedForTheMacFullscreenChord()
    {
        Assert.Equal(
            KeyModifiers.Meta | KeyModifiers.Control,
            ShortcutBinder.ToModifiers(Accel.Primary | Accel.Control, "mac"));
    }

    [Fact]
    public void PrimaryAndControlCollapseToOneKeyOffMac()
    {
        // They are the same key there, and a gesture asking for it twice is
        // not a gesture anyone can press.
        Assert.Equal(
            KeyModifiers.Control,
            ShortcutBinder.ToModifiers(Accel.Primary | Accel.Control, "linux"));
    }

    // --- Gestures -----------------------------------------------------------

    [Fact]
    public void TheCatalogueSpellsKeysInAWayAvaloniaUnderstands()
    {
        // The catalogue stores key names as strings to stay free of the UI
        // framework. A name that does not parse is a shortcut that silently
        // never binds.
        foreach (var platform in new[] { "win", "mac", "linux" })
        foreach (var shortcut in AppShortcuts.For(platform).Where(s => s.HasAccelerator))
        {
            Assert.True(
                ShortcutBinder.ToGesture(shortcut, platform) is not null,
                $"{shortcut.Id} on {platform} has an unparseable key: {shortcut.Key}");
        }
    }

    [Fact]
    public void ACommandWithNoAcceleratorHasNoGesture()
    {
        var workspaces = AppShortcuts.For("win").Single(s => s.Id == AppShortcuts.Workspaces);

        Assert.Null(ShortcutBinder.ToGesture(workspaces, "win"));
    }

    [Fact]
    public void PreferencesBindsToTheCommaKeyItself()
    {
        var settings = AppShortcuts.For("mac").Single(s => s.Id == AppShortcuts.OpenSettings);
        var gesture = ShortcutBinder.ToGesture(settings, "mac");

        Assert.Equal(Key.OemComma, gesture!.Key);
        Assert.Equal(KeyModifiers.Meta, gesture.KeyModifiers);
    }

    // --- Which mechanism each platform gets ---------------------------------

    [Fact]
    public void WindowsAndLinuxGetKeyBindingsAndNoMenuBar()
    {
        _ui.OnUi(() =>
        {
            var window = new Window();
            ShortcutBinder.Apply(window, AllCommands(), "linux");

            Assert.NotEmpty(window.KeyBindings);
            Assert.Null(NativeMenu.GetMenu(window));
        });
    }

    [Fact]
    public void MacGetsAMenuBarAndNoKeyBindings()
    {
        // Both would mean both fire. Running "Mirror every online device"
        // twice is not harmless.
        _ui.OnUi(() =>
        {
            var window = new Window();
            ShortcutBinder.Apply(window, AllCommands(), "mac");

            Assert.Empty(window.KeyBindings);
            Assert.NotNull(NativeMenu.GetMenu(window));
        });
    }

    [Fact]
    public void EveryAcceleratorInTheCatalogueIsBound()
    {
        _ui.OnUi(() =>
        {
            var window = new Window();
            ShortcutBinder.Apply(window, AllCommands(), "win");

            var expected = AppShortcuts.For("win").Count(s => s.HasAccelerator);

            Assert.Equal(expected, window.KeyBindings.Count);
        });
    }

    [Fact]
    public void AKeyBindingRunsTheCommandItWasGiven()
    {
        _ui.OnUi(() =>
        {
            var ran = new List<string>();
            var window = new Window();
            ShortcutBinder.Apply(window, AllCommands(ran.Add), "win");

            var stopAll = AppShortcuts.For("win").Single(s => s.Id == AppShortcuts.StopAll);
            var gesture = ShortcutBinder.ToGesture(stopAll, "win")!;

            var binding = window.KeyBindings.Single(b => b.Gesture!.Equals(gesture));
            binding.Command!.Execute(null);

            Assert.Equal([AppShortcuts.StopAll], ran);
        });
    }

    [Fact]
    public void ACommandTheShellDoesNotOfferIsSkippedRatherThanBoundToNothing()
    {
        _ui.OnUi(() =>
        {
            var window = new Window();
            var partial = new Dictionary<string, ICommand>
            {
                [AppShortcuts.StopAll] = new RelayCommand(() => { }),
            };

            ShortcutBinder.Apply(window, partial, "win");

            Assert.Single(window.KeyBindings);
        });
    }

    // --- The menu -----------------------------------------------------------

    [Fact]
    public void TheMenuHasOneSubmenuPerSection()
    {
        _ui.OnUi(() =>
        {
            var window = new Window();
            ShortcutBinder.Apply(window, AllCommands(), "mac");

            var menu = NativeMenu.GetMenu(window)!;
            var titles = menu.Items.OfType<NativeMenuItem>().Select(i => i.Header).ToList();

            Assert.Equal(["Devices", "Mirrors", "View", "Tools", "Help"], titles);
        });
    }

    [Fact]
    public void EveryMenuItemIsNamedAndDoesSomething()
    {
        _ui.OnUi(() =>
        {
            var window = new Window();
            ShortcutBinder.Apply(window, AllCommands(), "mac");

            var items = NativeMenu.GetMenu(window)!.Items
                .OfType<NativeMenuItem>()
                .SelectMany(section => section.Menu!.Items.OfType<NativeMenuItem>())
                .ToList();

            Assert.Equal(AppShortcuts.For("mac").Count, items.Count);
            Assert.All(items, i =>
            {
                Assert.False(string.IsNullOrWhiteSpace(i.Header));
                Assert.NotNull(i.Command);
            });
        });
    }

    [Fact]
    public void AMenuItemWithoutAnAcceleratorStillAppears()
    {
        // Workspaces has no chord. It is still a thing the app can do, and a
        // menu is where you look for those.
        _ui.OnUi(() =>
        {
            var window = new Window();
            ShortcutBinder.Apply(window, AllCommands(), "mac");

            var tools = NativeMenu.GetMenu(window)!.Items
                .OfType<NativeMenuItem>()
                .Single(i => i.Header == "Tools");

            var workspaces = tools.Menu!.Items
                .OfType<NativeMenuItem>()
                .Single(i => i.Header == "Workspaces…");

            Assert.Null(workspaces.Gesture);
            Assert.NotNull(workspaces.Command);
        });
    }

    [Fact]
    public void TheMenuCarriesTheGestureRatherThanDrawingItIntoTheText()
    {
        // macOS right-aligns the chord itself; a header of "Fullscreen ⌃⌘F"
        // would show it twice.
        _ui.OnUi(() =>
        {
            var window = new Window();
            ShortcutBinder.Apply(window, AllCommands(), "mac");

            var view = NativeMenu.GetMenu(window)!.Items
                .OfType<NativeMenuItem>()
                .Single(i => i.Header == "View");

            var fullscreen = view.Menu!.Items
                .OfType<NativeMenuItem>()
                .Single(i => i.Header!.StartsWith("Fullscreen"));

            Assert.Equal(Key.F, fullscreen.Gesture!.Key);
            Assert.Equal(KeyModifiers.Meta | KeyModifiers.Control, fullscreen.Gesture.KeyModifiers);
            Assert.DoesNotContain("⌘", fullscreen.Header!);
        });
    }

    // --- The window actually offers what the catalogue promises -------------

    [Fact]
    public void TheMainWindowHasAnActionForEveryCommandInTheCatalogue()
    {
        // The ids are the contract between the two. A command listed with
        // nothing behind it is a menu item that does nothing on macOS, and on
        // Windows a key that quietly never binds.
        _ui.OnUi(() =>
        {
            var vm = new MainViewModel(
                new AdbService("adb"),
                new SettingsStore(Path.Combine(Path.GetTempPath(), "mirrorhub-shortcuts.json")));

            var map = new MainWindow().CommandMap(vm);

            foreach (var shortcut in AppShortcuts.For("mac"))
                Assert.True(map.ContainsKey(shortcut.Id), $"{shortcut.Id} has no action behind it");

            Assert.All(map.Values, Assert.NotNull);
        });
    }
}

/// <summary>
/// Every window in the shell can actually be built.
/// </summary>
/// <remarks>
/// Cheap, and it catches a class of failure nothing else does. A window's
/// static fields run the first time the type is touched, and a bad one takes
/// the whole type with it — <c>MainWindow</c> held a drag format built from an
/// identifier Avalonia rejects, so constructing the window threw
/// <c>TypeInitializationException</c> and the app could not open. The build was
/// clean, the reordering rules it belonged to are tested in Core where no
/// window exists, and CI was green.
/// </remarks>
[Collection(HeadlessCollection.Name)]
public class WindowConstructionTests
{
    private readonly HeadlessFixture _ui;

    public WindowConstructionTests(HeadlessFixture ui) => _ui = ui;

    public static TheoryData<Type> Windows()
    {
        var data = new TheoryData<Type>();

        foreach (var type in typeof(MainWindow).Assembly.GetTypes()
                     .Where(t => typeof(Window).IsAssignableFrom(t) && !t.IsAbstract)
                     .Where(t => t.GetConstructor(Type.EmptyTypes) is not null)
                     .OrderBy(t => t.Name))
        {
            data.Add(type);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void ItBuildsWithoutThrowing(Type window)
    {
        _ui.OnUi(() => Assert.NotNull((Window)Activator.CreateInstance(window)!));
    }

    [Fact]
    public void TheSettingsDialogListsTheShortcuts()
    {
        // The only place they are advertised on Windows and Linux, which have
        // no menu bar by design. An empty list there means the accelerators
        // exist and nothing says so.
        _ui.OnUi(() =>
        {
            var folder = Path.Combine(Path.GetTempPath(), "mirrorhub-sc-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);

            try
            {
                var vm = new SettingsViewModel(new SettingsStore(Path.Combine(folder, "settings.json")));
                var window = new SettingsDialog { DataContext = vm };

                window.Show();
                window.UpdateLayout();

                var texts = window.GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Select(t => t.Text ?? string.Empty)
                    .ToList();

                Assert.NotEmpty(vm.Shortcuts);
                Assert.All(vm.Shortcuts, row =>
                {
                    Assert.False(string.IsNullOrWhiteSpace(row.Gesture));
                    Assert.False(string.IsNullOrWhiteSpace(row.Description));
                });

                Assert.Contains(texts, t => t == "Stop every mirror");
                Assert.Contains(texts, t => t == "Esc");

                window.Close();
            }
            finally
            {
                try { Directory.Delete(folder, recursive: true); } catch { }
            }
        });
    }

    [Fact]
    public void ThereIsMoreThanOneWindowToCheck()
    {
        // A discovery bug that found nothing would make the theory above pass
        // by never running.
        Assert.True(Windows().Count > 5);
    }
}
