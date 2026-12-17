using System.Xml.Linq;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// The two palettes are interchangeable at runtime: App.ApplyTheme swaps one
/// ResourceDictionary for the other while windows are open. A key present in
/// only one of them therefore fails the moment a user switches theme — as a
/// missing brush, or a XamlParseException — and nothing at compile time would
/// have caught it. These tests do.
/// </summary>
public class PaletteParityTests
{
    private static readonly XNamespace Xaml =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>Walks up from the test binary to the directory holding the solution.</summary>

    private static XDocument Palette(string name)
    {
        var path = Path.Combine(TestPaths.RepoRoot(), "MirrorHub.App", "Resources", name);
        Assert.True(File.Exists(path), $"Missing palette: {path}");
        return XDocument.Load(path);
    }

    private static HashSet<string> KeysOf(XDocument doc, string element) =>
        doc.Root!.Elements(Xaml + element)
            .Select(e => (string?)e.Attribute(X + "Key"))
            .Where(k => k is not null)
            .Select(k => k!)
            .ToHashSet();

    /// <summary>
    /// Every palette MirrorHub ships, not just the two full systems. A variant
    /// that is missing a key throws the moment a user switches to it, and
    /// comparing only Dark against Light would not catch that.
    /// </summary>
    public static readonly string[] AllPalettes =
    {
        "Palette.Dark.xaml",
        "Palette.Light.xaml",
        "Palette.Nordic.xaml",
        "Palette.Cyberpunk.xaml",
    };

    public static TheoryData<string> EveryPalette()
    {
        var data = new TheoryData<string>();
        foreach (var p in AllPalettes) data.Add(p);
        return data;
    }

    [Theory]
    [InlineData("SolidColorBrush")]
    [InlineData("Color")]
    public void EveryPaletteDefinesTheSameKeys(string element)
    {
        var reference = KeysOf(Palette(AllPalettes[0]), element);

        Assert.False(reference.Count == 0,
            $"No {element} entries found in {AllPalettes[0]} — did the palette format change?");

        foreach (var file in AllPalettes.Skip(1))
        {
            var keys = KeysOf(Palette(file), element);

            var missing = reference.Except(keys).OrderBy(k => k).ToList();
            var extra = keys.Except(reference).OrderBy(k => k).ToList();

            Assert.True(missing.Count == 0,
                $"{file} is missing {element}: {string.Join(", ", missing)}");
            Assert.True(extra.Count == 0,
                $"{file} defines {element} the others do not: {string.Join(", ", extra)}");
        }
    }

    [Fact]
    public void PalettesCarryTheBrushesTheThemeActuallyUses()
    {
        // A spot-check on the names the styles reference, so renaming a brush
        // in Theme.xaml without updating both palettes is caught here.
        string[] required =
        {
            // Legacy keys, still referenced by the views until their usages migrate.
            "Bg0", "Bg1", "Bg2", "Bg3", "BorderBrush2",
            "Fg", "Fg2", "Muted",
            "Accent", "AccentHover", "AccentPressed",
            "Success", "Warn", "Danger",
            "VideoBackdrop", "OverlayBar", "OverlayScrim", "DropHighlight",
            "EnvBadgeFill", "EnvBadgeStroke",

            // The semantic layer. Named explicitly so deleting a role from
            // tokens.json without updating the views fails here rather than at
            // runtime, and so a hand-edited palette cannot quietly drop one.
            "SurfaceSunken", "SurfaceCanvas", "SurfacePanel", "SurfaceRaised",
            "SurfaceOverlay", "SurfaceHover", "SurfacePressed", "SurfaceSelected",
            "TextPrimary", "TextSecondary", "TextTertiary", "TextDisabled",
            "TextAccent", "TextOnAccent",
            "BorderSubtle", "BorderDefault", "BorderStrong", "BorderFocus",
            "ActionPrimaryRest", "ActionPrimaryHover", "ActionPrimaryActive", "ActionPrimaryText",
            "ActionSecondaryRest", "ActionSecondaryHover", "ActionSecondaryActive",
            "ActionSecondaryText", "ActionSecondaryBorder",
            "ActionDangerRest", "ActionDangerHover", "ActionDangerActive", "ActionDangerText",
            "ActionDisabledFill", "ActionDisabledText", "ActionDisabledBorder",
            "ActionGhostHover", "ActionGhostActive", "ActionGhostText",
            "StatusSuccessFg", "StatusSuccessIndicator", "StatusSuccessSurface", "StatusSuccessBorder",
            "StatusWarningFg", "StatusWarningIndicator", "StatusWarningSurface", "StatusWarningBorder",
            "StatusDangerFg", "StatusDangerIndicator", "StatusDangerSurface", "StatusDangerBorder",
            "StatusInfoFg", "StatusInfoIndicator", "StatusInfoSurface", "StatusInfoBorder",
            "InvariantTextPrimary", "InvariantTextSecondary", "InvariantVideoBackdrop",
            "InvariantOverlayBar", "InvariantOverlayScrim", "InvariantDropHighlight",
            "InvariantDropBorder", "InvariantFocusRing", "InvariantRecordPulse",
        };

        foreach (var file in AllPalettes)
        {
            var keys = KeysOf(Palette(file), "SolidColorBrush");
            foreach (var key in required)
                Assert.True(keys.Contains(key), $"{file} is missing brush '{key}'");
        }
    }

    [Theory]
    [MemberData(nameof(EveryPalette))]
    public void EveryStaticResourceInAPaletteResolvesWithinIt(string file)
    {
        // BAML compilation does not resolve StaticResource, so a typo like
        // "{StaticResource Bg9Color}" builds cleanly and only blows up when the
        // dictionary is loaded — which, for the palette that is not the
        // default, might be the first time a user switches theme.
        var doc = Palette(file);

        var defined = doc.Root!.Elements()
            .Select(e => (string?)e.Attribute(X + "Key"))
            .Where(k => k is not null)
            .Select(k => k!)
            .ToHashSet();

        var referenced = doc.Root.Elements()
            .SelectMany(e => e.Attributes())
            .Select(a => a.Value)
            .Where(v => v.StartsWith("{StaticResource ", StringComparison.Ordinal))
            .Select(v => v["{StaticResource ".Length..].TrimEnd('}').Trim())
            .Distinct()
            .ToList();

        Assert.NotEmpty(referenced);

        var dangling = referenced.Where(r => !defined.Contains(r)).OrderBy(r => r).ToList();
        Assert.True(dangling.Count == 0,
            $"{file} references undefined keys: {string.Join(", ", dangling)}");
    }

    [Fact]
    public void TheThemeItselfHoldsNoColours()
    {
        // Theme.xaml is structure only; a colour that creeps back in would be
        // invisible to the theme switch and would look wrong in one of them.
        var path = Path.Combine(TestPaths.RepoRoot(), "MirrorHub.App", "Resources", "Theme.xaml");
        var doc = XDocument.Load(path);

        var strays = doc.Root!.Elements()
            .Where(e => e.Name == Xaml + "Color" || e.Name == Xaml + "SolidColorBrush")
            .Select(e => (string?)e.Attribute(X + "Key") ?? e.Name.LocalName)
            .ToList();

        Assert.True(strays.Count == 0,
            "Theme.xaml should define no palette entries; found: " + string.Join(", ", strays));
    }
}
