using System.Windows.Input;
using MirrorHub.App;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// Registering a hotkey takes that key away from the phone.
///
/// These gestures are claimed system-wide while MirrorHub is active, so every
/// one of them is a key the device can no longer receive. That makes the list
/// a design decision with a cost, not a convenience, and these tests are about
/// keeping the cost visible and the list honest.
/// </summary>
public class GlobalShortcutTests
{
    [Fact]
    public void EveryGlobalShortcutNamesARealCommand()
    {
        foreach (var s in GlobalShortcuts.All)
            Assert.True(GlobalShortcuts.CommandOf(s) is not null,
                $"{s.CommandName} is not a command on AppCommands.");
    }

    /// <summary>
    /// The gesture is read off the command rather than written beside it.
    /// An entry whose command has no gesture registers nothing and fails
    /// silently — the user presses what the cheat sheet says and nothing
    /// happens.
    /// </summary>
    [Fact]
    public void EveryGlobalShortcutHasAGestureToRegister()
    {
        foreach (var s in GlobalShortcuts.All)
            Assert.True(GlobalShortcuts.GestureOf(s) is not null,
                $"{s.CommandName} is registered globally but has no KeyGesture.");
    }

    /// <summary>
    /// Nothing bare-alphabetic. Claiming "R" system-wide would stop the letter
    /// R reaching the phone, which is the one thing a mirroring application
    /// must never do.
    ///
    /// HotkeyManager throws on this at registration; this catches it at build
    /// time instead of on the first launch that happens to hit that line.
    /// </summary>
    [Fact]
    public void NoGlobalShortcutStealsAPlainKeyFromTheDevice()
    {
        foreach (var s in GlobalShortcuts.All)
        {
            var gesture = GlobalShortcuts.GestureOf(s)!;

            var isTypeable = gesture.Key is >= Key.A and <= Key.Z
                             or >= Key.D0 and <= Key.D9
                             or Key.Space or Key.Enter or Key.Tab or Key.Back;

            Assert.True(gesture.Modifiers != ModifierKeys.None || !isTypeable,
                $"{s.CommandName} claims bare {gesture.Key}, which the device needs.");
        }
    }

    /// <summary>Two entries on one gesture means one of them silently never fires.</summary>
    [Fact]
    public void NoTwoGlobalShortcutsShareAGesture()
    {
        var seen = new Dictionary<string, string>();

        foreach (var s in GlobalShortcuts.All)
        {
            var g = GlobalShortcuts.GestureOf(s)!;
            var key = $"{g.Modifiers}+{g.Key}";

            Assert.False(seen.ContainsKey(key),
                $"{s.CommandName} and {seen.GetValueOrDefault(key)} both claim {key}.");

            seen[key] = s.CommandName;
        }
    }

    /// <summary>
    /// Every entry says why it earns a system-wide key. A list that grows
    /// without reasons grows until the device has no keyboard left.
    /// </summary>
    [Fact]
    public void EveryGlobalShortcutJustifiesItself()
    {
        foreach (var s in GlobalShortcuts.All)
            Assert.True(s.Why.Length > 20,
                $"{s.CommandName} does not say why it needs to survive a focused mirror.");
    }

    // ----- Device keys -----

    /// <summary>
    /// The device-key family is Ctrl+Alt, uniformly. A family with exceptions
    /// is not a family, it is six shortcuts to memorise separately.
    /// </summary>
    [Fact]
    public void DeviceKeysAreOneFamily()
    {
        Assert.Equal(ModifierKeys.Control | ModifierKeys.Alt,
            GlobalShortcuts.DeviceKeyModifiers);

        Assert.All(GlobalShortcuts.DeviceKeys, k => Assert.True(k.Keycode > 0));
    }

    [Fact]
    public void DeviceKeysDoNotCollideWithEachOther()
    {
        var keys = GlobalShortcuts.DeviceKeys.Select(k => k.Key).ToList();

        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    /// <summary>
    /// Ctrl+Alt+R must not collide with a global Ctrl+Alt command, or pressing
    /// it would do two things, or one unpredictable one.
    /// </summary>
    [Fact]
    public void DeviceKeysDoNotCollideWithGlobalShortcuts()
    {
        var taken = GlobalShortcuts.All
            .Select(GlobalShortcuts.GestureOf)
            .Where(g => g is not null)
            .Select(g => $"{g!.Modifiers}+{g.Key}")
            .ToHashSet();

        foreach (var k in GlobalShortcuts.DeviceKeys)
            Assert.DoesNotContain($"{GlobalShortcuts.DeviceKeyModifiers}+{k.Key}", taken);
    }

    /// <summary>
    /// The keycodes are the ones Android actually defines.
    ///
    /// A wrong number here fails silently in the worst way: adb accepts the
    /// keyevent, the phone does not recognise it, and nothing anywhere reports
    /// a problem. Pinned against the values the tile has always used.
    /// </summary>
    [Fact]
    public void DeviceKeycodesAreTheAndroidOnes()
    {
        var expected = new Dictionary<string, int>
        {
            ["Home"] = 3,
            ["Back"] = 4,
            ["Volume up"] = 24,
            ["Volume down"] = 25,
            ["Power / Lock"] = 26,
            ["Recent apps"] = 187,
        };

        foreach (var k in GlobalShortcuts.DeviceKeys)
            Assert.Equal(expected[k.Label], k.Keycode);

        Assert.Equal(expected.Count, GlobalShortcuts.DeviceKeys.Count);
    }

    /// <summary>
    /// Every declared shortcut is wired to something that runs.
    ///
    /// This is the test that was missing, and it cost eight working gestures.
    ///
    /// T22 registered each hotkey as `command.Execute(null, this)`, which
    /// looked tidier than the direct handler calls it replaced and did nothing
    /// at all: a registered hotkey arrives as WM_HOTKEY, so WPF never sees the
    /// keystroke and never routes the command. Ctrl+K had opened the palette
    /// the day before and was silently dead — and every test here passed,
    /// because they all asked about gestures rather than about what a gesture
    /// runs.
    ///
    /// A source check rather than a behavioural one, because MainWindow cannot
    /// be constructed in a test. It is crude; it is also the difference
    /// between shipping this and not.
    /// </summary>
    [Fact]
    public void EveryGlobalShortcutIsWiredToSomething()
    {
        var source = File.ReadAllText(
            Path.Combine(TestPaths.AppDir(), "Views", "MainWindow.xaml.cs"));

        var table = source[source.IndexOf("private Action? ActionFor(", StringComparison.Ordinal)..];
        table = table[..table.IndexOf("_ => null,", StringComparison.Ordinal)];

        var unwired = GlobalShortcuts.All
            .Where(s => !table.Contains($"nameof(AppCommands.{s.CommandName})", StringComparison.Ordinal))
            .Select(s => s.CommandName)
            .ToList();

        Assert.True(unwired.Count == 0,
            "Registered globally but nothing runs when pressed: " + string.Join(", ", unwired));
    }

    /// <summary>
    /// And the reverse: a wired action nobody registers a gesture for is dead
    /// code pretending to be a feature.
    /// </summary>
    [Fact]
    public void NothingIsWiredThatIsNotDeclared()
    {
        var source = File.ReadAllText(
            Path.Combine(TestPaths.AppDir(), "Views", "MainWindow.xaml.cs"));

        var table = source[source.IndexOf("private Action? ActionFor(", StringComparison.Ordinal)..];
        table = table[..table.IndexOf("_ => null,", StringComparison.Ordinal)];

        var declared = GlobalShortcuts.All.Select(s => s.CommandName).ToHashSet();

        var matches = System.Text.RegularExpressions.Regex
            .Matches(table, @"nameof\(AppCommands\.(?<name>\w+)\)")
            .Select(m => m.Groups["name"].Value)
            .Distinct();

        foreach (var name in matches)
            Assert.True(declared.Contains(name),
                $"{name} has a hotkey action but is not in GlobalShortcuts.All.");
    }
}
