using System.Xml.Linq;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// Every control a keyboard can reach must show where the keyboard is.
///
/// WPF's default focus visual is a dotted rectangle that the custom templates
/// here either paint over or never draw, so a style that forgets
/// <c>FocusVisualStyle</c> leaves a control that can be tabbed to and gives no
/// sign of it. Nothing warns: the app builds, and the control works for anyone
/// using a mouse.
/// </summary>
public class FocusVisualTests
{
    private static readonly XNamespace Xaml =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>
    /// Types that take keyboard focus and are drawn with a custom template.
    ///
    /// MenuItem and ComboBoxItem are deliberately absent: a menu takes focus as
    /// a whole and highlights its rows, so a ring on each row would be both
    /// wrong and noisy. They are covered by their IsHighlighted triggers.
    /// </summary>
    private static readonly string[] Focusable =
    {
        "Button", "TextBox", "ComboBox", "CheckBox",
        "RadioButton", "ToggleButton", "ListBoxItem", "Slider", "TabItem",
    };


    private static XDocument Theme() =>
        XDocument.Load(Path.Combine(TestPaths.RepoRoot(), "MirrorHub.App", "Resources", "Theme.xaml"));

    private static string Describe(XElement style) =>
        (string?)style.Attribute(X + "Key") is { } k
            ? $"{k} ({(string?)style.Attribute("TargetType")})"
            : $"implicit {(string?)style.Attribute("TargetType")}";

    [Fact]
    public void EveryFocusableControlStyleShowsAFocusVisual()
    {
        var doc = Theme();

        var styles = doc.Root!.Elements(Xaml + "Style").ToList();
        Assert.NotEmpty(styles);

        // Styles addressable by key, so BasedOn can be followed.
        var byKey = styles
            .Where(e => e.Attribute(X + "Key") is not null)
            .ToDictionary(e => (string)e.Attribute(X + "Key")!, e => e);

        // A style satisfies the rule if it sets FocusVisualStyle itself, or
        // inherits from one that does.
        bool HasRing(XElement style, int depth = 0)
        {
            if (depth > 8) return false;

            var sets = style.Elements(Xaml + "Setter")
                .Any(s => (string?)s.Attribute("Property") == "FocusVisualStyle");
            if (sets) return true;

            var basedOn = (string?)style.Attribute("BasedOn");
            if (basedOn is null) return false;

            // "{StaticResource BaseButton}" -> "BaseButton"
            var key = basedOn.Replace("{StaticResource", "").TrimEnd('}').Trim();
            return byKey.TryGetValue(key, out var parent) && HasRing(parent, depth + 1);
        }

        var missing = styles
            .Where(e =>
            {
                var target = (string?)e.Attribute("TargetType");
                return target is not null && Focusable.Contains(target) && !HasRing(e);
            })
            .Select(Describe)
            .ToList();

        Assert.True(missing.Count == 0,
            "Focusable control styles with no focus visual, so keyboard users " +
            $"cannot see where they are:\n  {string.Join("\n  ", missing)}");
    }

    /// <summary>
    /// The ring is one shared style. Two rings that drifted apart would be
    /// worse than one that is slightly wrong, because only one of them would
    /// ever get fixed.
    /// </summary>
    [Fact]
    public void ThereIsExactlyOneFocusVisual()
    {
        var doc = Theme();

        var visuals = doc.Root!.Elements(Xaml + "Style")
            .Where(e => ((string?)e.Attribute(X + "Key"))?.Contains("Focus", StringComparison.Ordinal) == true)
            .Select(e => (string)e.Attribute(X + "Key")!)
            .ToList();

        Assert.Equal(new[] { "FocusVisual" }, visuals);

        var referenced = doc.Descendants(Xaml + "Setter")
            .Where(s => (string?)s.Attribute("Property") == "FocusVisualStyle")
            .Select(s => (string?)s.Attribute("Value"))
            .Distinct()
            .ToList();

        Assert.Equal(new[] { "{StaticResource FocusVisual}" }, referenced);
    }

    /// <summary>
    /// The ring draws its colour from the palette, and carries the inner
    /// contrast ring that keeps it visible on an accent-filled button.
    /// </summary>
    [Fact]
    public void TheFocusVisualUsesTheBorderFocusRoleAndAContrastRing()
    {
        var visual = Theme().Root!.Elements(Xaml + "Style")
            .Single(e => (string?)e.Attribute(X + "Key") == "FocusVisual");

        var strokes = visual.Descendants(Xaml + "Rectangle")
            .Select(r => (string?)r.Attribute("Stroke"))
            .ToList();

        Assert.Contains("{DynamicResource BorderFocus}", strokes);
        Assert.True(strokes.Count >= 2,
            "The focus ring needs its inner contrast ring; found only " +
            $"{strokes.Count} stroke(s).");

        foreach (var s in strokes)
            Assert.StartsWith("{DynamicResource ", s);
    }
}
