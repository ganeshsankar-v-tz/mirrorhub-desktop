using MirrorHub.Core.Input;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// The keyboard, on three platforms that disagree about it.
/// </summary>
/// <remarks>
/// Worth testing rather than eyeballing: two of the three platforms cannot be
/// checked by hand from here, and the failure is not a crash but a menu that
/// quietly tells a Mac user to press a key combination that does nothing.
/// </remarks>
public class AppShortcutsTests
{
    private static Shortcut Find(string id, string platform)
        => Assert.Single(AppShortcuts.For(platform), s => s.Id == id);

    private static string? Text(string id, string platform)
        => ShortcutText.For(Find(id, platform), platform);

    // --- The chords ---------------------------------------------------------

    [Fact]
    public void CommandReplacesControlOnMac()
    {
        Assert.Equal("Ctrl+Shift+A", Text(AppShortcuts.MirrorAllOnline, "win"));
        Assert.Equal("Ctrl+Shift+A", Text(AppShortcuts.MirrorAllOnline, "linux"));
        Assert.Equal("⇧⌘A", Text(AppShortcuts.MirrorAllOnline, "mac"));
    }

    [Fact]
    public void PreferencesIsTheStandardCommaChord()
    {
        Assert.Equal("⌘,", Text(AppShortcuts.OpenSettings, "mac"));
        Assert.Equal("Ctrl+,", Text(AppShortcuts.OpenSettings, "win"));
    }

    [Fact]
    public void SettingsIsCalledPreferencesOnMac()
    {
        // Where the item lives in the application menu, and what every other
        // Mac application calls it.
        Assert.Equal("Preferences…", Find(AppShortcuts.OpenSettings, "mac").Description);
        Assert.Equal("Settings…", Find(AppShortcuts.OpenSettings, "win").Description);
    }

    [Fact]
    public void FullscreenIsNotMerelyF11WithACommandKey()
    {
        // ⌘F11 is the shape a blind modifier swap would produce, and nobody
        // would press it.
        Assert.Equal("F11", Text(AppShortcuts.ToggleFullscreen, "win"));
        Assert.Equal("F11", Text(AppShortcuts.ToggleFullscreen, "linux"));
        Assert.Equal("⌃⌘F", Text(AppShortcuts.ToggleFullscreen, "mac"));
    }

    [Fact]
    public void RefreshAvoidsTheFunctionRowOnMac()
    {
        // The function row is a media row on a Mac unless the user has changed
        // a system setting, so F5 is a shortcut most of them cannot press.
        Assert.Equal("F5", Text(AppShortcuts.RefreshDevices, "win"));
        Assert.Equal("⌘R", Text(AppShortcuts.RefreshDevices, "mac"));
    }

    [Fact]
    public void TheWelcomeWizardHasNoMacAccelerator()
    {
        Assert.Equal("F1", Text(AppShortcuts.ShowWelcome, "linux"));
        Assert.Null(Text(AppShortcuts.ShowWelcome, "mac"));

        // It is still a menu item, which is the point of keeping it in the
        // catalogue with no key.
        Assert.False(Find(AppShortcuts.ShowWelcome, "mac").HasAccelerator);
        Assert.Equal(ShortcutSection.Help, Find(AppShortcuts.ShowWelcome, "mac").Section);
    }

    [Fact]
    public void MacModifiersAreInApplesOrderNotTheOrderTheyWereDeclared()
    {
        var chord = ShortcutText.For(
            new Shortcut("x", "x", ShortcutSection.Tools, "T",
                Accel.Shift | Accel.Primary | Accel.Alt | Accel.Control),
            "mac");

        Assert.Equal("⌃⌥⇧⌘T", chord);
    }

    [Fact]
    public void WindowsWritesModifiersOutAndJoinsThem()
    {
        var chord = ShortcutText.For(
            new Shortcut("x", "x", ShortcutSection.Tools, "T", Accel.Shift | Accel.Primary | Accel.Alt),
            "win");

        Assert.Equal("Ctrl+Alt+Shift+T", chord);
    }

    [Fact]
    public void TheControlFlagIsStillCtrlAwayFromMac()
    {
        // Primary and Control are the same key off macOS, and naming it twice
        // would read as "Ctrl+Ctrl+F".
        var chord = ShortcutText.For(
            new Shortcut("x", "x", ShortcutSection.View, "F", Accel.Primary | Accel.Control),
            "linux");

        Assert.Equal("Ctrl+F", chord);
    }

    [Fact]
    public void KeysAreNamedAsAKeyboardHasThemNotAsTheEnumSpellsThem()
    {
        Assert.Equal(",", ShortcutText.KeyName("OemComma"));
        Assert.Equal("/", ShortcutText.KeyName("OemQuestion"));
        Assert.Equal("F11", ShortcutText.KeyName("F11"));
        Assert.Equal("A", ShortcutText.KeyName("A"));
    }

    // --- The catalogue as a whole -------------------------------------------

    [Theory]
    [InlineData("win")]
    [InlineData("mac")]
    [InlineData("linux")]
    public void NoTwoCommandsClaimTheSameChord(string platform)
    {
        // The failure this prevents is silent: two bindings on one chord means
        // one command simply stops working, on one platform, for whoever
        // happens to be on it.
        var chords = AppShortcuts.For(platform)
            .Where(s => s.HasAccelerator)
            .Select(s => ShortcutText.For(s, platform))
            .ToList();

        Assert.Equal(chords.Count, chords.Distinct().Count());
    }

    [Theory]
    [InlineData("win")]
    [InlineData("mac")]
    [InlineData("linux")]
    public void EveryCommandIsNamedAndPlaced(string platform)
    {
        foreach (var shortcut in AppShortcuts.For(platform))
        {
            Assert.False(string.IsNullOrWhiteSpace(shortcut.Id));
            Assert.False(string.IsNullOrWhiteSpace(shortcut.Description));
            Assert.True(Enum.IsDefined(shortcut.Section));
        }
    }

    [Theory]
    [InlineData("win")]
    [InlineData("mac")]
    [InlineData("linux")]
    public void EveryPlatformOffersTheSameCommands(string platform)
    {
        // Platforms differ in which key runs a command, never in whether the
        // command exists — a menu item missing on one OS is a feature missing
        // on one OS.
        var ids = AppShortcuts.For(platform).Select(s => s.Id).ToList();

        Assert.Equal(AppShortcuts.For("win").Select(s => s.Id), ids);
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void EveryCommandInTheCatalogueIsOneTheShellActuallyHas()
    {
        // The ids are the contract with the shell, which looks each one up to
        // find the action behind it. A typo here is a dead menu item.
        var declared = typeof(AppShortcuts)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.FieldType == typeof(string) && f.IsLiteral)
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToHashSet();

        var used = AppShortcuts.For("win").Select(s => s.Id).ToHashSet();

        Assert.Equal(declared, used);
    }

    // --- The cheat sheet ----------------------------------------------------

    [Fact]
    public void TheCheatSheetLeavesOutCommandsWithNothingToPress()
    {
        var sheet = ShortcutText.CheatSheet("win");

        Assert.All(sheet, row => Assert.False(string.IsNullOrWhiteSpace(row.Gesture)));
        Assert.DoesNotContain(sheet, row => row.Description == "Workspaces…");
        Assert.Contains(sheet, row => row.Gesture == "Ctrl+Shift+G");
    }

    [Fact]
    public void TheCheatSheetIncludesTheKeysTheWindowOwns()
    {
        // Esc has no command behind it, so it cannot be derived — but a user
        // still needs to be told it exists.
        Assert.Contains(ShortcutText.CheatSheet("mac"), row => row.Gesture == "Esc");
    }

    [Fact]
    public void TheCheatSheetIsWrittenInTheLocalConvention()
    {
        Assert.All(
            ShortcutText.CheatSheet("mac").Take(AppShortcuts.For("mac").Count(s => s.HasAccelerator)),
            row => Assert.DoesNotContain("Ctrl", row.Gesture));
    }
}
