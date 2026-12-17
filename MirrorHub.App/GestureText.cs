using System.Globalization;
using System.Windows.Input;

namespace MirrorHub.App;

/// <summary>
/// Renders a key gesture the way a person reads it.
///
/// WPF's own <c>GetDisplayStringForCulture</c> returns "Ctrl+OemComma" for
/// <c>Ctrl+,</c> and "Ctrl+OemQuestion" for <c>Ctrl+/</c>. Showing that in a
/// tooltip asks the user to work out which key "OemComma" is.
/// </summary>
public static class GestureText
{
    /// <summary>The punctuation keys whose WPF names are not what is printed on them.</summary>
    private static readonly Dictionary<Key, string> Punctuation = new()
    {
        [Key.OemComma] = ",",
        [Key.OemPeriod] = ".",
        [Key.OemMinus] = "-",
        [Key.OemPlus] = "+",
        [Key.OemQuestion] = "/",
        [Key.OemPipe] = "\\",
        [Key.OemOpenBrackets] = "[",
        [Key.OemCloseBrackets] = "]",
        [Key.OemSemicolon] = ";",
        [Key.OemQuotes] = "'",
        [Key.OemTilde] = "`",
        [Key.OemBackslash] = "\\",
    };

    /// <summary>"Ctrl+Shift+R", or "Ctrl+," rather than "Ctrl+OemComma".</summary>
    public static string Format(KeyGesture gesture)
    {
        var parts = new List<string>(4);

        // Windows order, which is also the order they are printed on a keyboard.
        if (gesture.Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (gesture.Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (gesture.Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (gesture.Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");

        parts.Add(KeyName(gesture.Key));
        return string.Join("+", parts);
    }

    private static string KeyName(Key key)
    {
        if (Punctuation.TryGetValue(key, out var printed)) return printed;

        // D0-D9 are the number row; the enum name is not what is on the key.
        var name = key.ToString();
        if (name.Length == 2 && name[0] == 'D' && char.IsDigit(name[1]))
            return name[1..];

        return name;
    }

    /// <summary>
    /// Every gesture on a command, already formatted. Empty when the command
    /// has none, which is the honest answer — a tooltip must not invent one.
    /// </summary>
    public static IReadOnlyList<string> For(ICommand? command) =>
        command is RoutedUICommand routed
            ? routed.InputGestures.OfType<KeyGesture>().Select(Format).ToList()
            : Array.Empty<string>();

    /// <summary>The first gesture, or null. What a tooltip shows.</summary>
    public static string? Primary(ICommand? command) => For(command).FirstOrDefault();

    /// <summary>Kept for parity with WPF's API shape; the culture is unused.</summary>
    public static string Format(KeyGesture gesture, CultureInfo _) => Format(gesture);
}
