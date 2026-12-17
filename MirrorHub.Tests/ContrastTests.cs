using System.Globalization;
using System.Xml.Linq;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// WCAG 2.1 contrast enforcement for the shipped palettes.
///
/// This is a port of <c>docs/design/tokens/check-contrast.mjs</c>, and it is
/// deliberately a *second* implementation rather than a wrapper around the
/// first. The Node gate reads <c>tokens.json</c>; this reads the XAML the
/// application actually loads. A generator bug, a hand-edit, or a merge that
/// resurrects an old palette would pass the Node gate and fail here — which is
/// the whole reason for having both.
///
/// Thresholds:
///   text      4.5:1   body text, and everything below 18.66px / 14px-bold
///   largeText 3.0:1   headings, and disabled text (exempt from 1.4.3, but
///                     held here so a disabled control still reads as one)
///   nonText   3.0:1   focus rings, status indicators, control boundaries (1.4.11)
///
/// Only the semantic role layer is covered. The legacy keys are exempt until
/// their usages migrate and they are deleted; several of them are known to fail
/// and that is what the migration exists to fix.
/// </summary>
public class ContrastTests
{
    private static readonly XNamespace Xaml =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    private const double Text = 4.5;
    private const double LargeText = 3.0;
    private const double NonText = 3.0;

    public static TheoryData<string> EveryPalette()
    {
        var data = new TheoryData<string>();
        foreach (var p in PaletteParityTests.AllPalettes) data.Add(p);
        return data;
    }

    /* ------------------------------------------------------------ colour -- */

    private readonly record struct Rgba(byte A, byte R, byte G, byte B)
    {
        public override string ToString() =>
            A == 255 ? $"#{R:X2}{G:X2}{B:X2}" : $"#{A:X2}{R:X2}{G:X2}{B:X2}";
    }

    /// <summary>Parses #RRGGBB and #AARRGGBB, the two forms WPF accepts here.</summary>
    private static Rgba ParseHex(string raw)
    {
        var s = raw.Trim().TrimStart('#');
        Assert.True(s.Length is 6 or 8, $"Not a hex colour: '{raw}'");

        static byte B(string t, int i) =>
            byte.Parse(t.Substring(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        return s.Length == 6
            ? new Rgba(255, B(s, 0), B(s, 2), B(s, 4))
            : new Rgba(B(s, 0), B(s, 2), B(s, 4), B(s, 6));
    }

    private static double Channel(byte v)
    {
        var s = v / 255.0;
        return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }

    private static double Luminance(Rgba c) =>
        0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);

    private static double Ratio(Rgba fg, Rgba bg)
    {
        var (hi, lo) = (Luminance(fg), Luminance(bg));
        if (hi < lo) (hi, lo) = (lo, hi);
        return (hi + 0.05) / (lo + 0.05);
    }

    /// <summary>
    /// Flattens a translucent colour onto an opaque one. Without this, the
    /// floating fullscreen bar and the install scrim would be measured as if
    /// they were opaque, which is not what anyone sees.
    /// </summary>
    private static Rgba Over(Rgba fg, Rgba bg)
    {
        if (fg.A == 255) return fg;
        var a = fg.A / 255.0;
        static byte Mix(byte f, byte b, double alpha) => (byte)Math.Round(f * alpha + b * (1 - alpha));
        return new Rgba(255, Mix(fg.R, bg.R, a), Mix(fg.G, bg.G, a), Mix(fg.B, bg.B, a));
    }

    /* ------------------------------------------------------------ palette -- */


    /// <summary>Every brush in a palette, resolved through StaticResource to a colour.</summary>
    private static Dictionary<string, Rgba> Load(string file)
    {
        var path = Path.Combine(TestPaths.RepoRoot(), "MirrorHub.App", "Resources", file);
        Assert.True(File.Exists(path), $"Missing palette: {path}");
        var doc = XDocument.Load(path);

        var colors = doc.Root!.Elements(Xaml + "Color")
            .Where(e => e.Attribute(X + "Key") is not null)
            .ToDictionary(e => (string)e.Attribute(X + "Key")!, e => e.Value.Trim());

        var brushes = new Dictionary<string, Rgba>(StringComparer.Ordinal);

        foreach (var e in doc.Root.Elements(Xaml + "SolidColorBrush"))
        {
            var key = (string?)e.Attribute(X + "Key");
            var value = (string?)e.Attribute("Color");
            if (key is null || value is null) continue;

            if (value.StartsWith("{StaticResource ", StringComparison.Ordinal))
            {
                var target = value["{StaticResource ".Length..].TrimEnd('}').Trim();
                Assert.True(colors.ContainsKey(target),
                    $"{file}: brush '{key}' points at undefined colour '{target}'");
                brushes[key] = ParseHex(colors[target]);
            }
            else
            {
                brushes[key] = ParseHex(value);
            }
        }

        Assert.NotEmpty(brushes);
        return brushes;
    }

    /* -------------------------------------------------------------- pairs -- */

    private sealed record Pair(string Label, string Fg, string Bg, double Need);

    /// <summary>
    /// Mirrors pairsFor() in check-contrast.mjs. Surfaces a text role can land
    /// on, filled-button labels at every interaction state, status text and
    /// indicators, and the two boundary roles that carry a requirement.
    /// </summary>
    private static List<Pair> Pairs()
    {
        var pairs = new List<Pair>();

        string[] surfaces =
        {
            "SurfaceCanvas", "SurfacePanel", "SurfaceRaised", "SurfaceOverlay",
            "SurfaceHover", "SurfacePressed", "SurfaceSelected",
        };

        // Text roles must hold on every surface they can legally land on.
        foreach (var s in surfaces)
            foreach (var t in new[] { "TextPrimary", "TextSecondary", "TextTertiary", "TextAccent" })
                pairs.Add(new Pair($"{t} on {s}", t, s, Text));

        pairs.Add(new Pair("TextDisabled on SurfaceRaised", "TextDisabled", "SurfaceRaised", LargeText));
        pairs.Add(new Pair("TextDisabled on SurfacePanel", "TextDisabled", "SurfacePanel", LargeText));

        // Filled actions: the label, at rest / hover / active.
        foreach (var state in new[] { "Rest", "Hover", "Active" })
        {
            pairs.Add(new Pair($"ActionPrimaryText on ActionPrimary{state}",
                "ActionPrimaryText", $"ActionPrimary{state}", Text));
            pairs.Add(new Pair($"ActionDangerText on ActionDanger{state}",
                "ActionDangerText", $"ActionDanger{state}", Text));
        }

        pairs.Add(new Pair("ActionSecondaryText on ActionSecondaryRest",
            "ActionSecondaryText", "ActionSecondaryRest", Text));
        pairs.Add(new Pair("ActionGhostText on SurfaceCanvas",
            "ActionGhostText", "SurfaceCanvas", Text));
        pairs.Add(new Pair("ActionDisabledText on ActionDisabledFill",
            "ActionDisabledText", "ActionDisabledFill", LargeText));

        foreach (var g in new[] { "Success", "Warning", "Danger", "Info" })
        {
            pairs.Add(new Pair($"Status{g}Fg on Status{g}Surface", $"Status{g}Fg", $"Status{g}Surface", Text));
            pairs.Add(new Pair($"Status{g}Fg on SurfacePanel", $"Status{g}Fg", "SurfacePanel", Text));
            pairs.Add(new Pair($"Status{g}Fg on SurfaceRaised", $"Status{g}Fg", "SurfaceRaised", Text));

            // Indicators are graphical objects: 1.4.11 applies, not 1.4.3.
            pairs.Add(new Pair($"Status{g}Indicator on SurfacePanel",
                $"Status{g}Indicator", "SurfacePanel", NonText));
            pairs.Add(new Pair($"Status{g}Indicator on SurfaceRaised",
                $"Status{g}Indicator", "SurfaceRaised", NonText));
        }

        // BorderSubtle and BorderDefault are dividers and card edges: 1.4.11
        // does not apply and they are deliberately not checked. BorderStrong is
        // what identifies a control, so it is.
        foreach (var s in new[] { "SurfaceCanvas", "SurfacePanel", "SurfaceRaised" })
            pairs.Add(new Pair($"BorderStrong on {s}", "BorderStrong", s, NonText));

        // The focus ring is drawn at a 2px offset, so it lands on the surface
        // behind the control rather than on the control's own fill.
        foreach (var s in new[] { "SurfaceCanvas", "SurfacePanel", "SurfaceRaised", "SurfaceSelected" })
            pairs.Add(new Pair($"BorderFocus on {s}", "BorderFocus", s, NonText));

        return pairs;
    }

    /* --------------------------------------------------------------- test -- */

    [Theory]
    [MemberData(nameof(EveryPalette))]
    public void EveryRolePairMeetsItsContrastRequirement(string file)
    {
        var p = Load(file);
        var failures = new List<string>();

        foreach (var pair in Pairs())
        {
            Assert.True(p.ContainsKey(pair.Fg), $"{file}: missing role '{pair.Fg}'");
            Assert.True(p.ContainsKey(pair.Bg), $"{file}: missing role '{pair.Bg}'");

            var measured = Ratio(p[pair.Fg], p[pair.Bg]);
            if (measured < pair.Need)
            {
                failures.Add(
                    $"  {pair.Label}: {p[pair.Fg]} on {p[pair.Bg]} " +
                    $"= {measured:0.00}:1, needs {pair.Need:0.0}:1");
            }
        }

        Assert.True(failures.Count == 0,
            $"{file} has {failures.Count} contrast failure(s):\n{string.Join("\n", failures)}");
    }

    /// <summary>
    /// Chrome that sits against a mirrored phone screen. These keep a near-black
    /// backdrop in every theme, so they are measured once against the invariant
    /// text roles rather than per-theme — resolving the light theme's near-black
    /// text onto the floating fullscreen bar would measure about 1.01:1.
    ///
    /// The translucent fills are flattened over the backdrop first.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryPalette))]
    public void VideoAdjacentChromeIsLegibleOverTheBackdrop(string file)
    {
        var p = Load(file);
        var white = new Rgba(255, 255, 255, 255);
        var backdrop = p["InvariantVideoBackdrop"];

        var bar = Over(p["InvariantOverlayBar"], backdrop);
        var scrim = Over(p["InvariantOverlayScrim"], backdrop);
        var drop = Over(p["InvariantDropHighlight"], backdrop);

        var checks = new (string Label, Rgba Fg, Rgba Bg, double Need)[]
        {
            ("InvariantTextPrimary on backdrop", p["InvariantTextPrimary"], backdrop, Text),
            ("InvariantTextSecondary on backdrop", p["InvariantTextSecondary"], backdrop, Text),
            ("InvariantFocusRing on backdrop", p["InvariantFocusRing"], backdrop, NonText),
            ("InvariantTextPrimary on overlay bar", p["InvariantTextPrimary"], bar, Text),
            ("InvariantRecordPulse on overlay bar", p["InvariantRecordPulse"], bar, NonText),
            ("white on overlay scrim", white, scrim, Text),
            ("white on drop highlight", white, drop, Text),
            ("InvariantDropBorder on drop highlight", p["InvariantDropBorder"], drop, NonText),
        };

        var failures = checks
            .Where(c => Ratio(c.Fg, c.Bg) < c.Need)
            .Select(c => $"  {c.Label}: {c.Fg} on {c.Bg} " +
                         $"= {Ratio(c.Fg, c.Bg):0.00}:1, needs {c.Need:0.0}:1")
            .ToList();

        Assert.True(failures.Count == 0,
            $"{file} has {failures.Count} invariant contrast failure(s):\n{string.Join("\n", failures)}");
    }

    /// <summary>
    /// The maths itself, against values with known ratios. A contrast gate that
    /// silently computed nonsense would pass everything, so the formula is
    /// pinned rather than trusted.
    /// </summary>
    [Theory]
    [InlineData("#FFFFFF", "#000000", 21.00)]
    [InlineData("#000000", "#FFFFFF", 21.00)]
    [InlineData("#FFFFFF", "#FFFFFF", 1.00)]
    [InlineData("#777777", "#FFFFFF", 4.48)]   // the classic just-fails grey
    [InlineData("#767676", "#FFFFFF", 4.54)]   // and the just-passes one
    [InlineData("#E7EAF0", "#0B0E13", 16.04)]  // TextPrimary on SurfaceCanvas, dark
    [InlineData("#FFFFFF", "#2F6FE4", 4.65)]   // ActionPrimaryText on rest, dark
    public void TheContrastFormulaIsCorrect(string fg, string bg, double expected)
    {
        Assert.Equal(expected, Ratio(ParseHex(fg), ParseHex(bg)), 2);
    }

    /// <summary>Alpha flattening, pinned the same way.</summary>
    [Fact]
    public void TranslucentColoursAreFlattenedBeforeMeasuring()
    {
        var black = new Rgba(255, 0, 0, 0);
        var white = new Rgba(255, 255, 255, 255);

        Assert.Equal(new Rgba(255, 128, 128, 128), Over(new Rgba(128, 255, 255, 255), black));
        Assert.Equal(white, Over(new Rgba(255, 255, 255, 255), black));   // opaque passes through
        Assert.Equal(black, Over(new Rgba(0, 255, 255, 255), black));     // fully transparent
    }
}
