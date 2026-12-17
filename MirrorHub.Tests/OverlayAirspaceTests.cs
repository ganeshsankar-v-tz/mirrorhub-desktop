using System.Xml.Linq;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// Nothing that has to be reachable over a mirror is drawn in the same window
/// as one.
///
/// A mirror is an scrcpy window owned by another process, embedded through an
/// HwndHost. The window manager composites a child HWND above everything WPF
/// draws in that window, so an overlay placed in the ordinary visual tree over
/// a mirror is not dimmed or partly covered — it is invisible and cannot be
/// clicked. Both of MirrorHub's overlays were built that way, which meant the
/// per-device record, pause and timer controls, and the floating bar that is
/// the only way to stop a recording in fullscreen, could not be operated at
/// all once video appeared.
///
/// The fix is an <c>OverlayPopup</c>, which is hosted in its own top-level
/// window. This test exists because the failure is invisible in the markup and
/// silent at build time: moving one of these back into the Grid beside the
/// tiles looks tidier, compiles, and restores the bug.
/// </summary>
public class OverlayAirspaceTests
{
    private static readonly XNamespace X =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>
    /// The named elements that sit over the mirror area, and so must be inside
    /// an overlay window rather than in the page.
    /// </summary>
    public static TheoryData<string, string> OverMirrors() => new()
    {
        { "Controls/MirrorTile.xaml", "ControlPill" },
        { "Views/MainWindow.xaml", "FullscreenBar" },
        { "Views/MainWindow.xaml", "Toasts" },
    };

    [Theory]
    [MemberData(nameof(OverMirrors))]
    public void EveryControlOverAMirrorLivesInAnOverlayPopup(string view, string element)
    {
        var path = Path.Combine(TestPaths.AppDir(), view);
        var doc = XDocument.Load(path);

        var target = doc.Descendants()
            .SingleOrDefault(e => (string?)e.Attribute(X + "Name") == element);

        Assert.True(target is not null,
            $"{view} has no element named {element} — has it been renamed?");

        var overlaid = target!.Ancestors()
            .Any(a => a.Name.LocalName == "OverlayPopup");

        Assert.True(overlaid,
            $"{element} in {view} is drawn in the page rather than in an OverlayPopup. "
            + "Over an embedded scrcpy window that makes it invisible and unclickable.");
    }

    /// <summary>
    /// And each overlay says where it is anchored.
    ///
    /// A popup with no placement target lands relative to the mouse or the
    /// screen's top-left, which for chrome that is supposed to hug the bottom
    /// of the video is not a smaller mistake than not showing at all. The
    /// tile's pill sets its target in code — it anchors to the video body
    /// rather than to the whole tile — so that one is checked by the XAML
    /// smoke test instead.
    /// </summary>
    [Fact]
    public void EveryOverlayInTheWindowIsAnchored()
    {
        var doc = XDocument.Load(Path.Combine(TestPaths.AppDir(), "Views/MainWindow.xaml"));

        var unanchored = doc.Descendants()
            .Where(e => e.Name.LocalName == "OverlayPopup")
            .Where(e => e.Attribute("PlacementTarget") is null)
            .Select(e => (string?)e.Attribute(X + "Name") ?? "(unnamed)")
            .ToList();

        Assert.True(unanchored.Count == 0,
            "OverlayPopup without a PlacementTarget: " + string.Join(", ", unanchored));
    }
}
