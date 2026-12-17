using System.Xml.Linq;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// Every button has a name, whether or not it draws one.
///
/// WPF derives a control's accessible name from its <c>Content</c> only when
/// that content is a string. The moment a button holds a panel — an icon
/// beside a label, which is most of this toolbar — the name becomes empty and
/// nothing warns.
///
/// This was not theoretical. Reading the running window's automation tree
/// found five nameless buttons in the stage toolbar: Fullscreen, Presets, Sync
/// Controls, Record and Broadcast. Each one draws a perfectly good label that
/// a screen reader could not see.
/// </summary>
public class AccessibleNameTests
{

    private static readonly string[] ButtonTags =
        { "Button", "ToggleButton", "RepeatButton" };

    /// <summary>
    /// Everything else a user can operate.
    ///
    /// T33 found 26 of these announcing nothing. A nameless text box is worse
    /// than a nameless button: the button at least has a glyph a sighted user
    /// can guess from, while a screen reader gets "edit" and no indication of
    /// what is being edited. Every one of them had a visible label sitting
    /// beside it; nothing connected the two.
    /// </summary>
    private static readonly string[] InputTags =
    {
        "TextBox", "PasswordBox", "ComboBox", "CheckBox",
        "RadioButton", "Slider", "ListBox",
    };

    /// <summary>
    /// Controls whose name genuinely cannot be written in the markup, because
    /// it changes with state — "Mirror 3 selected".
    ///
    /// Keep this list short. A control that has a sensible *rest* name should
    /// declare it and let the code override it, rather than relying on code
    /// that may not have run yet: the record button was named only from
    /// UpdatePageRecordingChrome(), which does not run at startup, so it
    /// announced nothing until the first recording.
    ///
    /// Being on this list is not an exemption. The second half of the test
    /// requires each of these to be named in code, so the list is a statement
    /// about *where* the name lives, not about whether it exists.
    /// </summary>
    private static readonly Dictionary<string, string> NamedAtRuntime = new()
    {
        ["MirrorSelectedBtn"] = "counts the selection: \"Mirror 3 selected\"",
        ["SendBtn"] = "counts the broadcast targets: \"Send to 4 devices\"",
        ["ActionButton"] = "StateBlock's way forward, whatever the state calls it",
        ["Hit"] = "RailItem's target, named from its Label by Hint",
    };

    private static IEnumerable<string> Views() =>
        Directory.EnumerateFiles(TestPaths.AppDir(), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith("Theme.xaml", StringComparison.Ordinal)
                        && !Path.GetFileName(f).StartsWith("Palette.", StringComparison.Ordinal)
                        && !f.EndsWith("App.xaml", StringComparison.Ordinal));

    private static bool HasDeclaredName(XElement button)
    {
        foreach (var a in button.Attributes())
        {
            var n = a.Name.LocalName;

            if (n == "AutomationProperties.Name") return true;

            // Hint sets the tooltip and the accessible name together.
            if (n == "Hint.Text") return true;

            if (n != "Content" || string.IsNullOrWhiteSpace(a.Value)) continue;

            var content = a.Value.TrimStart();

            // A literal string is a name WPF can use, and so is a binding —
            // it resolves to one at runtime ("Undo", "Open folder").
            //
            // A resource reference is not, even though it is also a string:
            // it resolves to an icon glyph, and "" is not a name. That
            // distinction is the whole point of this check, since an icon-only
            // button is exactly the one that looks fine and announces nothing.
            if (!content.StartsWith('{')) return true;
            if (content.StartsWith("{Binding", StringComparison.Ordinal)) return true;
        }

        return false;
    }

    private static string NameOf(XElement e) =>
        e.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value
        ?? string.Empty;

    [Fact]
    public void EveryInputHasAnAccessibleName()
    {
        var nameless = new List<string>();

        foreach (var view in Views())
        {
            var doc = XDocument.Load(view);

            foreach (var input in doc.Descendants()
                         .Where(e => InputTags.Contains(e.Name.LocalName)))
            {
                if (HasDeclaredName(input)) continue;

                // A label elsewhere in the window, pointed at explicitly.
                if (input.Attributes().Any(a => a.Name.LocalName == "AutomationProperties.LabeledBy"))
                    continue;

                var id = NameOf(input);
                if (id.Length > 0 && NamedAtRuntime.ContainsKey(id)) continue;

                nameless.Add(
                    $"{Path.GetFileName(view)}: <{input.Name.LocalName} " +
                    (id.Length > 0 ? $"x:Name=\"{id}\"" : "(unnamed)") + ">");
            }
        }

        Assert.True(nameless.Count == 0,
            "Inputs a screen reader would announce without saying what they are for. " +
            "The visible label is already there — connect it with " +
            "AutomationProperties.Name, or LabeledBy: " +
            string.Join(", ", nameless));
    }

    [Fact]
    public void EveryButtonHasAnAccessibleName()
    {
        var nameless = new List<string>();

        foreach (var view in Views())
        {
            var doc = XDocument.Load(view);

            foreach (var button in doc.Descendants()
                         .Where(e => ButtonTags.Contains(e.Name.LocalName)))
            {
                if (HasDeclaredName(button)) continue;

                var id = NameOf(button);
                if (id.Length > 0 && NamedAtRuntime.ContainsKey(id)) continue;

                nameless.Add(
                    $"{Path.GetFileName(view)}: <{button.Name.LocalName} " +
                    (id.Length > 0 ? $"x:Name=\"{id}\"" : "(unnamed)") + ">");
            }
        }

        Assert.True(nameless.Count == 0,
            "Buttons a screen reader would announce as nothing. Give each an\n" +
            "AutomationProperties.Name, or ctrl:Hint.Text, or add it to\n" +
            "NamedAtRuntime with the code that names it:\n  " +
            string.Join("\n  ", nameless));
    }

    /// <summary>
    /// The other half. A control listed as "named at runtime" must actually be
    /// named at runtime, or the list is just a way of silencing the check.
    /// </summary>
    [Fact]
    public void EveryRuntimeNamedControlIsReallyNamedInCode()
    {
        var code = string.Concat(
            Directory.EnumerateFiles(TestPaths.AppDir(), "*.cs", SearchOption.AllDirectories)
                .Select(File.ReadAllText));

        var unnamed = NamedAtRuntime.Keys
            .Where(id => !code.Contains($"AutomationProperties.SetName({id}")
                         && !code.Contains($"SetName({id},")
                         // RailItem names its target through Hint, which sets
                         // AutomationProperties.Name underneath.
                         && !code.Contains($"Hint.SetText({id}"))
            .ToList();

        Assert.True(unnamed.Count == 0,
            "Listed as named at runtime, but nothing names them: " +
            string.Join(", ", unnamed));
    }
}
