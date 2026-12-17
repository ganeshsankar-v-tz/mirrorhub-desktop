using System.Windows.Input;

namespace MirrorHub.App;

/// <summary>A gesture that used to do one thing and now does another.</summary>
/// <param name="Gesture">The keycap whose meaning changed.</param>
/// <param name="Was">What it used to do.</param>
/// <param name="CommandName">The command that used to own it, by field name.</param>
public readonly record struct GestureMigration(
    string Gesture,
    string Was,
    string CommandName);

/// <summary>
/// Shortcuts whose meaning changed, and where the old behaviour went.
///
/// Moving a gesture someone has learned is a small theft. They press what they
/// have always pressed, something else happens, and the usual conclusion is
/// that the application is broken rather than that it was redesigned. The cost
/// of saying so is one line in the palette; the cost of not saying so is paid
/// by the user, silently, every time.
///
/// This list is *checked*, not decorative: every entry must name a real
/// command, and that command must genuinely have the new gesture. A migration
/// note that lies is worse than none, and it is exactly the defect class T10
/// was built for.
/// </summary>
public static class GestureMigrations
{
    public static readonly IReadOnlyList<GestureMigration> All = new[]
    {
        new GestureMigration(
            "Ctrl+K",
            "Connect over Wi-Fi",
            nameof(AppCommands.ConnectWifi)),
    };

    /// <summary>
    /// The note to show when a moved gesture was just pressed, or null.
    ///
    /// Reads "Connect over Wi-Fi is now Ctrl+Shift+K" — the new keycap comes
    /// off the command itself rather than being written here, so it cannot
    /// drift away from the binding it describes.
    /// </summary>
    public static string? NoteFor(string gesture)
    {
        foreach (var m in All)
        {
            if (!string.Equals(m.Gesture, gesture, StringComparison.OrdinalIgnoreCase))
                continue;

            var now = NewGestureOf(m);
            return now is null ? null : $"{m.Was} is now {now}";
        }

        return null;
    }

    /// <summary>Where the old behaviour lives now, read off the command.</summary>
    public static string? NewGestureOf(GestureMigration migration)
    {
        var field = typeof(AppCommands).GetField(migration.CommandName);
        if (field?.GetValue(null) is not RoutedUICommand command) return null;

        return GestureText.For(command).FirstOrDefault();
    }
}
