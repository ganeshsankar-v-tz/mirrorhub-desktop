using System.Windows.Input;
using MirrorHub.App;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// The migration note must be true.
///
/// Telling someone their shortcut moved to a key that does nothing is worse
/// than saying nothing: they press it, it fails, and now they distrust the
/// help as well as the change. This is the same defect class ShortcutTests
/// exists for, pointed at the one string that is specifically about a gesture
/// having changed.
/// </summary>
public class GestureMigrationTests
{
    [Fact]
    public void EveryMigrationNamesACommandThatExists()
    {
        foreach (var m in GestureMigrations.All)
        {
            var field = typeof(AppCommands).GetField(m.CommandName);

            Assert.True(field is not null,
                $"{m.CommandName} is not a command on AppCommands.");
            Assert.IsType<RoutedUICommand>(field!.GetValue(null));
        }
    }

    /// <summary>
    /// The moved behaviour really is bound to something now. An entry saying
    /// "Connect over Wi-Fi is now Ctrl+Shift+K" against a command with no
    /// gesture at all is the lie this is here to prevent.
    /// </summary>
    [Fact]
    public void EveryMigrationLeadsSomewhereReal()
    {
        foreach (var m in GestureMigrations.All)
            Assert.False(string.IsNullOrWhiteSpace(GestureMigrations.NewGestureOf(m)),
                $"{m.Was} moved, but {m.CommandName} has no gesture to move to.");
    }

    /// <summary>
    /// And it really did move. An entry claiming a gesture changed, while that
    /// gesture still does the same thing, is stale documentation of a change
    /// that was reverted.
    /// </summary>
    [Fact]
    public void AMigratedGestureIsNotStillTheOldOne()
    {
        foreach (var m in GestureMigrations.All)
            Assert.NotEqual(m.Gesture, GestureMigrations.NewGestureOf(m));
    }

    /// <summary>
    /// The old keycap is now owned by something else — otherwise nothing was
    /// taken from anyone and the note is just noise.
    /// </summary>
    [Fact]
    public void TheOldGestureNowBelongsToSomethingElse()
    {
        var bound = typeof(AppCommands)
            .GetFields()
            .Where(f => f.FieldType == typeof(RoutedUICommand))
            .SelectMany(f => GestureText.For((RoutedUICommand)f.GetValue(null)!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var m in GestureMigrations.All)
            Assert.True(bound.Contains(m.Gesture),
                $"{m.Gesture} is advertised as reassigned, but nothing is bound to it.");
    }

    [Fact]
    public void TheNoteReadsAsASentence()
    {
        Assert.Equal("Connect over Wi-Fi is now Ctrl+Shift+K",
            GestureMigrations.NoteFor("Ctrl+K"));
    }

    [Fact]
    public void AGestureThatDidNotMoveHasNoNote()
    {
        Assert.Null(GestureMigrations.NoteFor("F5"));
    }
}
