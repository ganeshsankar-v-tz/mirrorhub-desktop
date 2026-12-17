using System.Reflection;
using System.Windows.Input;
using MirrorHub.App;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// A shortcut the interface advertises must be the shortcut the command has.
///
/// This has already gone wrong once in this codebase: the Recording Gallery
/// button's tooltip advertised Ctrl+Shift+R, which is Record All. Pressing what
/// the tooltip said started a recording. Nothing failed, nothing warned — the
/// tooltip was a string literal and the gesture was somewhere else entirely.
/// </summary>
public class ShortcutTests
{
    /// <summary>Every RoutedUICommand declared on <see cref="AppCommands"/>.</summary>
    public static TheoryData<string> EveryCommand()
    {
        var data = new TheoryData<string>();
        foreach (var f in Commands()) data.Add(f.Name);
        return data;
    }

    private static List<FieldInfo> Commands() =>
        typeof(AppCommands)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(RoutedUICommand))
            .ToList();

    private static RoutedUICommand Command(string name) =>
        (RoutedUICommand)typeof(AppCommands)
            .GetField(name, BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null)!;

    /// <summary>
    /// Formatted the way the application shows it. Using WPF's own
    /// GetDisplayStringForCulture here would compare "Ctrl+OemComma" against
    /// the "Ctrl+," a user actually sees, and fail for the wrong reason.
    /// </summary>
    private static IEnumerable<string> GestureTexts(RoutedUICommand command) =>
        GestureText.For(command);

    /// <summary>
    /// Gestures that are genuinely bound but do not belong to a
    /// RoutedUICommand — the window handles them directly, or HotkeyManager
    /// registers them with the OS so they survive a focused mirror.
    ///
    /// The device-key family is *derived* from the same list the hotkeys are
    /// registered from, not written out again. A second copy here would be
    /// exactly the drift these tests exist to catch, inside the test that
    /// catches it.
    /// </summary>
    private static IEnumerable<string> WindowLevel() =>
        new[] { "Esc", "F6" }.Concat(
            GlobalShortcuts.DeviceKeys.Select(k =>
                GestureText.Format(new KeyGesture(k.Key, GlobalShortcuts.DeviceKeyModifiers))));

    [Fact]
    public void EveryCommandHasAName()
    {
        foreach (var f in Commands())
        {
            var command = Command(f.Name);
            Assert.False(string.IsNullOrWhiteSpace(command.Text),
                $"{f.Name} has no Text, so menus and the palette have nothing to show.");
        }
    }

    /// <summary>
    /// The cheat sheet is a hand-written array beside the commands. Every
    /// gesture it lists must exist on a real command, or Settings is teaching
    /// people keystrokes that do something else.
    /// </summary>
    [Fact]
    public void EveryCheatSheetGestureIsReal()
    {
        var real = Commands()
            .SelectMany(f => GestureTexts(Command(f.Name)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var g in WindowLevel()) real.Add(g);

        var invented = AppCommands.CheatSheet
            .Select(e => e.Gesture)
            .Where(g => !real.Contains(g))
            .ToList();

        Assert.True(invented.Count == 0,
            "Cheat-sheet entries whose gesture is not bound to any command: " +
            string.Join(", ", invented));
    }

    /// <summary>
    /// And the other direction: a command with a gesture nobody is told about
    /// is a feature that does not exist for most users.
    /// </summary>
    [Fact]
    public void EveryBoundGestureIsDocumented()
    {
        var documented = AppCommands.CheatSheet
            .Select(e => e.Gesture)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var undocumented = new List<string>();

        foreach (var f in Commands())
            foreach (var gesture in GestureTexts(Command(f.Name)))
                if (!documented.Contains(gesture))
                    undocumented.Add($"{f.Name} ({gesture})");

        Assert.True(undocumented.Count == 0,
            "Commands with a gesture missing from the cheat sheet: " +
            string.Join(", ", undocumented));
    }

    /// <summary>
    /// Two commands sharing a gesture is a silent conflict: whichever binding
    /// WPF resolves first wins, and the other is dead.
    /// </summary>
    [Fact]
    public void NoTwoCommandsShareAGesture()
    {
        var byGesture = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var f in Commands())
            foreach (var gesture in GestureTexts(Command(f.Name)))
            {
                if (!byGesture.TryGetValue(gesture, out var owners))
                    byGesture[gesture] = owners = new List<string>();
                owners.Add(f.Name);
            }

        var clashes = byGesture
            .Where(kv => kv.Value.Count > 1)
            .Select(kv => $"{kv.Key}: {string.Join(" and ", kv.Value)}")
            .ToList();

        Assert.True(clashes.Count == 0, "Gesture conflicts: " + string.Join("; ", clashes));
    }

    /// <summary>
    /// Every keycap printed in a view must be a gesture that exists.
    ///
    /// This check is weaker than it looks, and saying so is the point.
    ///
    /// It asks only whether the keycap names a gesture that exists somewhere.
    /// It does NOT ask whether that gesture does what the button beside it
    /// does - which means it would not have caught the original bug either,
    /// because Ctrl+Shift+R was a perfectly real gesture. It was just a
    /// different command's.
    ///
    /// T21 proved the point again: taking Ctrl+K for the command palette left
    /// the Connect over Wi-Fi tooltip still printing Ctrl+K, and this test
    /// stayed green, because Ctrl+K was still bound - to something else.
    ///
    /// The real fix is not a cleverer scan, it is to stop writing keycaps by
    /// hand. Hint reads the keycap off the command, so the pair cannot drift.
    /// Every one in the views has now been converted, and the second test
    /// below keeps it that way.
    /// </summary>
    [Fact]
    public void EveryKeycapPrintedInAViewIsARealGesture()
    {
        var real = Commands()
            .SelectMany(f => GestureTexts(Command(f.Name)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var g in WindowLevel()) real.Add(g);

        var keycap = new System.Text.RegularExpressions.Regex(
            @"<TextBlock\s+Text=""(?<key>[^""]+)""\s+Style=""\{StaticResource KbdText\}""");

        var wrong = new List<string>();

        foreach (var view in Directory.EnumerateFiles(
                     TestPaths.AppDir(), "*.xaml", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(view) == "Theme.xaml") continue;

            foreach (System.Text.RegularExpressions.Match m in keycap.Matches(File.ReadAllText(view)))
            {
                var key = m.Groups["key"].Value;

                // A bound keycap is a derived one — the palette reads each
                // gesture off its own command — so there is no literal here
                // to be wrong.
                if (key.TrimStart().StartsWith('{')) continue;

                if (!real.Contains(key))
                    wrong.Add($"{Path.GetFileName(view)}: \"{key}\"");
            }
        }

        Assert.True(wrong.Count == 0,
            "Keycaps advertising a gesture that is not bound to anything:\n  " +
            string.Join("\n  ", wrong));
    }

    /// <summary>
    /// Hint.Gesture is the escape hatch for a gesture the window handles
    /// directly rather than through a command, and nothing validated it.
    ///
    /// T14 used it to advertise Ctrl+F with nothing bound, one task after the
    /// mechanism against exactly that was built. The printed-keycap check did
    /// not see it because Hint renders its keycap at runtime rather than as a
    /// literal in the markup.
    /// </summary>
    [Fact]
    public void EveryHintGestureIsRealOrDeliberatelyWindowLevel()
    {
        var real = Commands()
            .SelectMany(f => GestureTexts(Command(f.Name)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var g in WindowLevel()) real.Add(g);

        var pattern = new System.Text.RegularExpressions.Regex(
            @"Hint\.Gesture=""(?<key>[^""]+)""");

        var wrong = new List<string>();

        foreach (var view in Directory.EnumerateFiles(
                     TestPaths.AppDir(), "*.xaml", SearchOption.AllDirectories))
        {
            foreach (System.Text.RegularExpressions.Match m in pattern.Matches(File.ReadAllText(view)))
            {
                var key = m.Groups["key"].Value;
                if (!real.Contains(key))
                    wrong.Add($"{Path.GetFileName(view)}: \"{key}\"");
            }
        }

        Assert.True(wrong.Count == 0,
            "Hint.Gesture advertising something nothing is bound to:\n  " +
            string.Join("\n  ", wrong));
    }

    /// <summary>
    /// The cheat sheet describes each gesture. A blank or duplicated
    /// description makes the Settings table useless.
    /// </summary>
    [Fact]
    public void EveryCheatSheetEntryIsDescribed()
    {
        foreach (var (gesture, description) in AppCommands.CheatSheet)
        {
            Assert.False(string.IsNullOrWhiteSpace(gesture));
            Assert.False(string.IsNullOrWhiteSpace(description),
                $"{gesture} has no description");
        }
    }

    /// <summary>
    /// No keycap is written by hand any more.
    ///
    /// A literal keycap beside a button has nothing connecting it to the
    /// binding it claims to describe, so it is right until someone moves the
    /// gesture and then silently wrong. Hint derives it from the command
    /// instead, so the pair cannot drift. This is the guard the other one
    /// structurally cannot be.
    /// </summary>
    [Fact]
    public void NoViewWritesAKeycapByHand()
    {
        // Bound by the window rather than by a command, so there is no command
        // for Hint to read a keycap off. Keep this list exactly this short.
        string[] windowLevel = { "Esc" };

        var keycap = new System.Text.RegularExpressions.Regex(
            @"<TextBlock\s+Text=""(?<key>[^""]+)""\s+Style=""\{StaticResource KbdText\}""");

        var handWritten = new List<string>();

        foreach (var view in Directory.EnumerateFiles(
                     TestPaths.AppDir(), "*.xaml", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(view) == "Theme.xaml") continue;

            foreach (System.Text.RegularExpressions.Match m in keycap.Matches(File.ReadAllText(view)))
            {
                var key = m.Groups["key"].Value;

                // A bound keycap is a derived one - the palette reads each
                // gesture off its command - which is the thing this test is
                // asking for, not the thing it is complaining about.
                if (key.TrimStart().StartsWith("{")) continue;

                if (!windowLevel.Contains(key))
                    handWritten.Add(Path.GetFileName(view) + ": " + key);
            }
        }

        Assert.True(handWritten.Count == 0,
            "Keycaps written by hand rather than derived from their command. " +
            "Use ctrl:Hint.Text with ctrl:Hint.Command instead: " +
            string.Join(", ", handWritten));
    }
}
