using System.Text.RegularExpressions;
using System.Xml.Linq;
using MirrorHub.Core.Models;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// Status must be legible without colour.
///
/// The device list and the wizard previously drew a coloured <c>Ellipse</c> and
/// nothing else, so the difference between connected, unauthorized and offline
/// was hue alone: indistinguishable in greyscale, on a monochrome printout,
/// under Windows High Contrast, and to roughly one man in twelve.
/// </summary>
public class DeviceStatusTests
{
    private static readonly DeviceStatus[] All = Enum.GetValues<DeviceStatus>();

    [Fact]
    public void EveryStatusHasAWord()
    {
        foreach (var s in All)
            Assert.False(string.IsNullOrWhiteSpace(s.Word()), $"{s} has no word");

        // Several words are simply the enum name, because "Connected" is
        // already the right English. The ones that are not get written for a
        // person rather than dumped from the type.
        Assert.Equal("No video yet", DeviceStatus.Stalled.Word());
        Assert.Equal("Mirror failed", DeviceStatus.Failed.Word());
        Assert.Equal("Starting mirror…", DeviceStatus.Starting.Word());
    }

    [Fact]
    public void WordsAreDistinct()
    {
        // Two states that read identically are two states the user cannot tell
        // apart, whatever they are drawn as.
        var words = All.Select(s => s.Word()).ToList();
        Assert.Equal(words.Count, words.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void EveryStatusExplainsItselfAndTheUrgentOnesSayWhatToDo()
    {
        foreach (var s in All)
            Assert.False(string.IsNullOrWhiteSpace(s.Explain()), $"{s} has no explanation");

        // The states a user can be stuck on have to name the way out.
        Assert.Contains("tap Allow", DeviceStatus.Unauthorized.Explain());
        Assert.True(DeviceStatus.Unauthorized.Explain().Length > DeviceStatus.Unauthorized.Word().Length);
    }

    /// <summary>
    /// Shape is the cue that survives colour being removed, so states that mean
    /// materially different things must not share one.
    /// </summary>
    [Theory]
    [InlineData(DeviceStatus.Connected, DeviceStatus.Unauthorized)]
    [InlineData(DeviceStatus.Connected, DeviceStatus.Offline)]
    [InlineData(DeviceStatus.Connected, DeviceStatus.Failed)]
    [InlineData(DeviceStatus.Unauthorized, DeviceStatus.Offline)]
    [InlineData(DeviceStatus.Mirroring, DeviceStatus.Paused)]
    [InlineData(DeviceStatus.Mirroring, DeviceStatus.Stalled)]
    [InlineData(DeviceStatus.Stalled, DeviceStatus.Failed)]
    public void StatesThatMeanDifferentThingsHaveDifferentShapes(DeviceStatus a, DeviceStatus b)
    {
        Assert.NotEqual(a.Shape(), b.Shape());
    }

    /// <summary>
    /// Where a shape is shared, it is because the states are genuinely the same
    /// kind of thing, and the word separates them. Pinned so the grouping is a
    /// decision rather than an accident.
    /// </summary>
    [Fact]
    public void SharedShapesAreDeliberate()
    {
        Assert.Equal(DeviceStatus.Mirroring.Shape(), DeviceStatus.Recording.Shape());
        Assert.Equal(DeviceStatus.Detecting.Shape(), DeviceStatus.Starting.Shape());
        Assert.Equal(DeviceStatus.Offline.Shape(), DeviceStatus.Disconnected.Shape());

        // ...and those pairs are still told apart by colour and by word.
        Assert.NotEqual(DeviceStatus.Mirroring.Severity(), DeviceStatus.Recording.Severity());
        Assert.NotEqual(DeviceStatus.Offline.Severity(), DeviceStatus.Disconnected.Severity());
        Assert.NotEqual(DeviceStatus.Detecting.Word(), DeviceStatus.Starting.Word());
    }

    [Theory]
    [InlineData(DeviceState.Online, DeviceStatus.Connected)]
    [InlineData(DeviceState.Unauthorized, DeviceStatus.Unauthorized)]
    [InlineData(DeviceState.Offline, DeviceStatus.Offline)]
    [InlineData(DeviceState.Unknown, DeviceStatus.Detecting)]
    public void MapsEveryAdbState(DeviceState state, DeviceStatus expected)
    {
        Assert.Equal(expected, DeviceStatusInfo.From(state));
    }

    [Fact]
    public void EveryAdbStateIsMapped()
    {
        // A new DeviceState falling through to Detecting would be silent.
        foreach (var state in Enum.GetValues<DeviceState>())
            Assert.True(Enum.IsDefined(DeviceStatusInfo.From(state)));
    }

    /* ------------------------------------------------------------- xaml -- */


    /// <summary>Every shape the code can ask for has a geometry to draw.</summary>
    [Fact]
    public void EveryShapeHasAGeometryInTheTheme()
    {
        var xaml = File.ReadAllText(
            Path.Combine(TestPaths.RepoRoot(), "MirrorHub.App", "Resources", "Theme.xaml"));

        foreach (var shape in Enum.GetValues<StatusShape>())
        {
            var key = $"StatusShape{shape}";
            Assert.Contains($"x:Key=\"{key}\"", xaml);
        }
    }

    /// <summary>
    /// The geometries must actually differ. Two keys pointing at the same path
    /// data would pass every other check here and still leave the states
    /// indistinguishable.
    /// </summary>
    [Fact]
    public void TheGeometriesAreDistinct()
    {
        var doc = XDocument.Load(
            Path.Combine(TestPaths.RepoRoot(), "MirrorHub.App", "Resources", "Theme.xaml"));
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var paths = doc.Root!.Elements(xaml + "Geometry")
            .Where(e => ((string?)e.Attribute(x + "Key"))?.StartsWith("StatusShape", StringComparison.Ordinal) == true)
            .Select(e => Regex.Replace(e.Value.Trim(), @"\s+", " "))
            .ToList();

        Assert.Equal(Enum.GetValues<StatusShape>().Length, paths.Count);
        Assert.Equal(paths.Count, paths.Distinct().Count());
    }

    /// <summary>
    /// No view may go back to signalling status with a bare coloured shape.
    /// This is the regression that matters: it is an easy, invisible relapse.
    /// </summary>
    [Fact]
    public void NoViewSignalsStatusWithAColouredEllipse()
    {
        var views = Directory.EnumerateFiles(
            Path.Combine(TestPaths.RepoRoot(), "MirrorHub.App"), "*.xaml", SearchOption.AllDirectories);

        var offenders = new List<string>();

        foreach (var view in views)
        {
            var text = File.ReadAllText(view);
            // An Ellipse is fine; an Ellipse whose Fill is driven by the device
            // state is the thing being banned.
            if (Regex.IsMatch(text, @"<Ellipse[^>]*>[\s\S]{0,600}?DataTrigger\s+Binding=""\{Binding State\}"""))
                offenders.Add(Path.GetFileName(view));
        }

        Assert.True(offenders.Count == 0,
            "Views signalling device state by fill colour alone: " + string.Join(", ", offenders));
    }
}
