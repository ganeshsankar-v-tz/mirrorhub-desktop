using System.Globalization;
using System.Xml.Linq;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// Structural rules about how control states are expressed in Theme.xaml.
/// </summary>
public class ThemeStateTests
{
    private static readonly XNamespace Xaml =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X =
        "http://schemas.microsoft.com/winfx/2006/xaml";


    private static XDocument Theme() =>
        XDocument.Load(Path.Combine(TestPaths.RepoRoot(), "MirrorHub.App", "Resources", "Theme.xaml"));

    /// <summary>
    /// Disabled is its own set of colours, never opacity on the whole control.
    ///
    /// Fading the element also fades the focus ring and any status colour inside
    /// it, so a disabled control that still holds focus becomes impossible to
    /// locate — and a disabled menu item loses the shortcut text that was
    /// probably the reason the menu was opened.
    /// </summary>
    [Fact]
    public void NoDisabledStateIsExpressedAsOpacity()
    {
        var offenders = Theme().Descendants(Xaml + "Trigger")
            .Where(t => (string?)t.Attribute("Property") == "IsEnabled"
                     && (string?)t.Attribute("Value") == "False")
            .Where(t => t.Elements(Xaml + "Setter")
                         .Any(s => (string?)s.Attribute("Property") == "Opacity"))
            .Select(t => t.Ancestors(Xaml + "Style")
                          .Select(a => (string?)a.Attribute(X + "Key") ?? (string?)a.Attribute("TargetType"))
                          .FirstOrDefault() ?? "<unknown style>")
            .ToList();

        Assert.True(offenders.Count == 0,
            "Disabled states using Opacity instead of the disabled roles: " +
            string.Join(", ", offenders));
    }

    /* ------------------------------------------------------------ palette -- */

    private static Dictionary<string, string> Colours(string palette)
    {
        var path = Path.Combine(TestPaths.RepoRoot(), "MirrorHub.App", "Resources", palette);
        return XDocument.Load(path).Root!.Elements(Xaml + "Color")
            .Where(e => e.Attribute(X + "Key") is not null)
            .ToDictionary(e => (string)e.Attribute(X + "Key")!,
                          e => e.Value.Trim().ToUpperInvariant());
    }

    public static TheoryData<string> EveryPalette()
    {
        var data = new TheoryData<string>();
        foreach (var p in PaletteParityTests.AllPalettes) data.Add(p);
        return data;
    }

    /// <summary>
    /// Rest, hover and active must be three different colours.
    ///
    /// A copy-paste that leaves hover equal to rest produces a button that looks
    /// dead under the pointer, and nothing else would catch it: the contrast
    /// gate is satisfied because all three states measure identically.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryPalette))]
    public void FilledActionsHaveThreeDistinctStates(string palette)
    {
        var c = Colours(palette);
        var problems = new List<string>();

        foreach (var group in new[] { "ActionPrimary", "ActionSecondary", "ActionDanger" })
        {
            var states = new[] { "Rest", "Hover", "Active" }
                .Select(s => (State: s, Key: $"{group}{s}Color"))
                .ToList();

            foreach (var (_, key) in states)
                Assert.True(c.ContainsKey(key), $"{palette}: missing {key}");

            var values = states.Select(s => c[s.Key]).ToList();
            if (values.Distinct().Count() != values.Count)
            {
                problems.Add(
                    $"{group}: rest={values[0]} hover={values[1]} active={values[2]}");
            }
        }

        Assert.True(problems.Count == 0,
            $"{palette} has action groups whose states are not distinct:\n  " +
            string.Join("\n  ", problems));
    }

    /// <summary>
    /// A disabled control must not look like an enabled one. This is the check
    /// that replaces what opacity used to guarantee for free.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryPalette))]
    public void DisabledIsVisiblyDifferentFromEnabled(string palette)
    {
        var c = Colours(palette);

        Assert.NotEqual(c["ActionDisabledTextColor"], c["ActionSecondaryTextColor"]);
        Assert.NotEqual(c["ActionDisabledTextColor"], c["TextPrimaryColor"]);

        // And the disabled label has to sit on the disabled fill legibly enough
        // to read as a control rather than a smear. ContrastTests holds this to
        // the large-text threshold; this asserts they are not simply equal.
        Assert.NotEqual(c["ActionDisabledTextColor"], c["ActionDisabledFillColor"]);
    }

    /// <summary>
    /// An input must be able to show that it is wrong.
    ///
    /// Without an error state the only way to report a bad value is a message
    /// box after the fact, which is what the Connect dialog did: it accepted any
    /// non-empty string and let adb fail several seconds later.
    /// </summary>
    [Fact]
    public void TextInputsHaveAnErrorState()
    {
        var style = Theme().Root!.Elements(Xaml + "Style")
            .SingleOrDefault(e => (string?)e.Attribute("TargetType") == "TextBox"
                               && e.Attribute(X + "Key") is null);

        Assert.True(style is not null, "No implicit TextBox style");

        var hasErrorTrigger = style!.Descendants(Xaml + "Trigger")
            .Any(t => ((string?)t.Attribute("Property"))?.EndsWith("FieldState.HasError", StringComparison.Ordinal) == true);

        Assert.True(hasErrorTrigger,
            "The TextBox style has no error state, so a field cannot show that its value is wrong.");
    }

    /// <summary>
    /// The message under a field is the cue that carries the meaning; the red
    /// border alone is colour-only. Both styles must exist and must draw from
    /// the status roles.
    /// </summary>
    [Theory]
    [InlineData("FieldError", "StatusDangerFg")]
    [InlineData("FieldHelper", "TextTertiary")]
    public void FieldTextStylesUseTheirRole(string key, string role)
    {
        var style = Theme().Root!.Elements(Xaml + "Style")
            .SingleOrDefault(e => (string?)e.Attribute(X + "Key") == key);

        Assert.True(style is not null, $"No style named {key}");

        var foreground = style!.Elements(Xaml + "Setter")
            .FirstOrDefault(s => (string?)s.Attribute("Property") == "Foreground");

        Assert.True(foreground is not null, $"{key} sets no Foreground");
        Assert.Equal($"{{DynamicResource {role}}}", (string?)foreground!.Attribute("Value"));
    }

    /// <summary>
    /// Every variant that can hold a multi-element content (an icon plus a
    /// label) must re-bind TextBlock foreground to the button's own.
    ///
    /// The app-wide TextBlock style pins Foreground=Fg and a style setter beats
    /// inherited TextElement.Foreground, so without this a filled button renders
    /// its label in Fg and silently ignores the foreground it was given. That
    /// measured 3.86:1 in Dark and 1.35:1 in Cyberpunk on the accent button
    /// while its Foreground property said white.
    /// </summary>
    [Theory]
    [InlineData("BaseButton")]
    [InlineData("AccentButton")]
    [InlineData("DangerButton")]
    [InlineData("OnAccentButton")]
    public void FilledButtonTemplatesRebindTextBlockForeground(string key)
    {
        var style = Theme().Root!.Elements(Xaml + "Style")
            .SingleOrDefault(e => (string?)e.Attribute(X + "Key") == key);

        Assert.True(style is not null, $"No style named {key}");

        var rebinds = style!.Descendants(Xaml + "Style")
            .Where(s => (string?)s.Attribute("TargetType") == "TextBlock")
            .SelectMany(s => s.Elements(Xaml + "Setter"))
            .Any(s => (string?)s.Attribute("Property") == "Foreground"
                   && ((string?)s.Attribute("Value"))?.Contains("AncestorType=Button", StringComparison.Ordinal) == true);

        Assert.True(rebinds,
            $"{key} does not re-bind TextBlock foreground, so a <TextBlock> label " +
            "will render in Fg and ignore the button's foreground.");
    }
}
