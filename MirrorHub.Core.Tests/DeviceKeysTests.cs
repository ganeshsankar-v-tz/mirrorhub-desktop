using MirrorHub.Core.Input;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// The device buttons, on the keyboard.
/// </summary>
/// <remarks>
/// The failure worth guarding is a shortcut that swallows a keystroke the
/// phone wanted. A mirror is a text field as often as it is a screen.
/// </remarks>
public class DeviceKeysTests
{
    [Fact]
    public void TheChordIsCtrlAltSoNothingBareIsTakenFromThePhone()
    {
        Assert.Equal(Accel.Primary | Accel.Alt, DeviceKeys.Modifiers);
    }

    [Fact]
    public void AKeyOnItsOwnIsNotADeviceKey()
    {
        // Typing "h" into a device must reach the device.
        Assert.Null(DeviceKeys.Match("H", primary: false, alt: false));
        Assert.Null(DeviceKeys.Match("H", primary: true, alt: false));
        Assert.Null(DeviceKeys.Match("H", primary: false, alt: true));
    }

    [Fact]
    public void TheRightChordMatches()
    {
        var home = DeviceKeys.Match("H", primary: true, alt: true);

        Assert.NotNull(home);
        Assert.Equal(3, home!.Value.Keycode);
        Assert.Equal("Home", home.Value.Label);
    }

    [Fact]
    public void AnExtraModifierDoesNotMatch()
    {
        // Or a chord bound elsewhere would fire this as well.
        Assert.Null(DeviceKeys.Match("H", primary: true, alt: true, shift: true));
    }

    [Fact]
    public void AKeyThatIsNotOnTheListDoesNotMatch()
    {
        Assert.Null(DeviceKeys.Match("Z", primary: true, alt: true));
    }

    [Fact]
    public void MatchingIsCaseInsensitive()
    {
        Assert.NotNull(DeviceKeys.Match("h", primary: true, alt: true));
        Assert.NotNull(DeviceKeys.Match("up", primary: true, alt: true));
    }

    [Fact]
    public void EveryKeycodeIsDistinct()
    {
        // Two buttons sharing a keycode means one of them does the other's job.
        var codes = DeviceKeys.All.Select(k => k.Keycode).ToList();

        Assert.Equal(codes.Count, codes.Distinct().Count());
    }

    [Fact]
    public void EveryChordIsDistinct()
    {
        var keys = DeviceKeys.All.Select(k => k.Key.ToLowerInvariant()).ToList();

        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public void EveryEntryIsNamed()
    {
        Assert.All(DeviceKeys.All, k => Assert.False(string.IsNullOrWhiteSpace(k.Label)));
    }

    [Fact]
    public void NoDeviceKeyCollidesWithAnApplicationShortcut()
    {
        // The one that would be silent: Ctrl+Alt+R firing both Recents on the
        // phone and something in the shell.
        foreach (var platform in new[] { "win", "mac", "linux" })
        {
            var appChords = AppShortcuts.For(platform)
                .Where(s => s.HasAccelerator)
                .Select(s => ShortcutText.For(s, platform))
                .ToHashSet();

            foreach (var key in DeviceKeys.All)
            {
                var chord = ShortcutText.For(
                    new Shortcut(key.Label, key.Label, ShortcutSection.View, key.Key, DeviceKeys.Modifiers),
                    platform);

                Assert.DoesNotContain(chord, appChords);
            }
        }
    }

    [Fact]
    public void TheCheatSheetListsThemInEachPlatformsNotation()
    {
        Assert.Contains(DeviceKeys.CheatSheet("win"), r => r.Gesture == "Ctrl+Alt+H");
        Assert.Contains(DeviceKeys.CheatSheet("mac"), r => r.Gesture == "⌥⌘H");
    }

    [Fact]
    public void TheShortcutListIncludesTheDeviceKeys()
    {
        // Derived from the same list that fires them, so the sheet cannot
        // advertise a key that does something else.
        var sheet = ShortcutText.CheatSheet("win");

        Assert.Contains(sheet, r => r.Gesture == "Ctrl+Alt+H");
        Assert.Contains(sheet, r => r.Description.Contains("focused device"));
    }
}
