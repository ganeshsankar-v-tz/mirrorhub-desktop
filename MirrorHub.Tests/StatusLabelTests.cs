using MirrorHub.Core.Models;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// Two rules, pinned: a count is never a bare number, and an action states its
/// scope before it runs.
///
/// Both are easy to apply unevenly when the strings are built at each call
/// site, which is why they are built in one.
/// </summary>
public class StatusLabelTests
{
    [Theory]
    [InlineData(0, "No devices detected")]
    [InlineData(1, "1 device")]
    [InlineData(7, "7 devices")]
    public void DeviceCountsReadAsEnglish(int n, string expected) =>
        Assert.Equal(expected, StatusLabels.Devices(n));

    [Theory]
    [InlineData(1, "1 issue")]
    [InlineData(2, "2 issues")]
    public void IssuesArePluralised(int n, string expected) =>
        Assert.Equal(expected, StatusLabels.Issues(n));

    [Theory]
    [InlineData(1, "Stop 1 mirror")]
    [InlineData(4, "Stop all 4 mirrors")]
    public void DestructiveActionsCarryTheirScope(int n, string expected) =>
        Assert.Equal(expected, StatusLabels.StopAll(n));

    [Fact]
    public void SelectionActionsCountWhatTheyWillAffect() =>
        Assert.Equal("Mirror 4 selected", StatusLabels.MirrorSelected(4));

    [Fact]
    public void ABatchReportsPerItemOutcomes()
    {
        // "4 succeeded" hides nothing; "3 succeeded · 1 failed" is the case
        // that matters, and it must not collapse to "mostly worked".
        Assert.Equal("4 succeeded", StatusLabels.BatchResult(4, 0));
        Assert.Equal("3 succeeded · 1 failed", StatusLabels.BatchResult(3, 1));
    }

    [Fact]
    public void BatchProgressNamesThePosition() =>
        Assert.Equal("Starting 3 of 6…", StatusLabels.BatchProgress(3, 6));

    [Theory]
    [InlineData(7, 0, "7")]
    [InlineData(7, 1, "7 · 1 unauthorized")]
    [InlineData(0, 0, "0")]
    public void TheFleetChipSurfacesTroubleWithoutReadingTheList(int total, int unauth, string expected) =>
        Assert.Equal(expected, StatusLabels.DeviceChip(total, unauth));

    /// <summary>
    /// The chip is the one deliberate exception to "never a bare number": it
    /// sits immediately after the word "Devices", so the context is on screen.
    /// A screen reader gets no such context, which is why the chip's accessible
    /// name is the full phrase instead.
    /// </summary>
    [Fact]
    public void TheChipsAccessibleNameCarriesTheNounTheChipOmits()
    {
        Assert.Equal("7", StatusLabels.DeviceChip(7, 0));
        Assert.Equal("7 devices", StatusLabels.Devices(7));
        Assert.Contains("device", StatusLabels.Devices(7));
    }

    /// <summary>
    /// The rule itself: no label is just digits. A green "3" in the corner of a
    /// window says nothing to a screen reader and nothing to anyone who has not
    /// already learned what that corner means.
    /// </summary>
    [Fact]
    public void NoCountLabelIsEverJustANumber()
    {
        var labels = new[]
        {
            StatusLabels.Devices(0), StatusLabels.Devices(1), StatusLabels.Devices(9),
            StatusLabels.Active(1), StatusLabels.Active(9),
            StatusLabels.Mirroring(1), StatusLabels.Mirroring(9),
            StatusLabels.Issues(1), StatusLabels.Issues(9),
            StatusLabels.StopAll(1), StatusLabels.StopAll(9),
            StatusLabels.MirrorSelected(1), StatusLabels.MirrorSelected(9),
            StatusLabels.BatchResult(1, 0), StatusLabels.BatchResult(1, 1),
            StatusLabels.BatchProgress(1, 9),
        };

        foreach (var label in labels)
        {
            Assert.False(string.IsNullOrWhiteSpace(label));
            Assert.Contains(label, l => char.IsLetter(l));
            Assert.False(label.All(c => char.IsDigit(c) || char.IsWhiteSpace(c)),
                $"'{label}' is only digits");
        }
    }

    /// <summary>
    /// Nothing mirroring is an empty state, not a batch of zero. "Stop all 0
    /// mirrors" is the kind of string that reads as a bug to anyone who sees
    /// it, and a disabled control is still read.
    /// </summary>
    [Fact]
    public void StopAllDoesNotCountZero()
    {
        Assert.Equal("Stop all mirrors", StatusLabels.StopAll(0));
        Assert.Equal("Stop 1 mirror", StatusLabels.StopAll(1));
        Assert.Equal("Stop all 4 mirrors", StatusLabels.StopAll(4));
    }

    /// <summary>
    /// The selection bar's primary action states what it will act on. This is
    /// the rule the old "Add Selected" broke: the label was identical whether
    /// it was about to start one mirror or nine.
    /// </summary>
    [Theory]
    [InlineData(1, "Mirror 1 selected")]
    [InlineData(3, "Mirror 3 selected")]
    public void MirrorSelectedNamesItsScope(int n, string expected)
        => Assert.Equal(expected, StatusLabels.MirrorSelected(n));


    /// <summary>
    /// A device row must not announce the record's ToString().
    ///
    /// This is not hypothetical: the shipping build announced
    /// "AndroidDevice { Serial = KNOVBYIZY95TWS6H, State = Online, Transport =
    /// Usb, Model = 2412DPC0AI, Product = rodin_in }", read off the running
    /// window's automation tree. A record with no explicit accessible name
    /// falls back to ToString(), and for a record that is the whole object.
    /// </summary>
    [Fact]
    public void DeviceRowSpeaksTheSameThreeFactsTheRowShows()
    {
        var spoken = StatusLabels.DeviceRow(
            "Pixel 8", "1A2B3C", DeviceStatus.Connected, DeviceTransport.Usb);

        Assert.Equal("Pixel 8, Connected, USB, serial 1A2B3C", spoken);

        // The shape of the failure, rather than any one of its strings.
        Assert.DoesNotContain("AndroidDevice", spoken);
        Assert.DoesNotContain("{", spoken);
        Assert.DoesNotContain("=", spoken);
    }

    /// <summary>
    /// "Usb" and "Tcp" are how adb spells them. Nobody says "tick-pea".
    /// </summary>
    [Fact]
    public void DeviceRowSpellsTheTransportTheWayItIsSaid()
    {
        Assert.Contains("USB", StatusLabels.DeviceRow(
            "a", "b", DeviceStatus.Connected, DeviceTransport.Usb));
        Assert.Contains("Wi-Fi", StatusLabels.DeviceRow(
            "a", "b", DeviceStatus.Connected, DeviceTransport.Tcp));

        Assert.DoesNotContain("Tcp", StatusLabels.DeviceRow(
            "a", "b", DeviceStatus.Connected, DeviceTransport.Tcp));
    }

    /// <summary>
    /// No user-facing string spells a plural "(s)".
    ///
    /// StatusLabels exists so counts read as English, and it was applied to
    /// the labels it was written for — while ten call sites elsewhere kept
    /// saying "Mirroring 1 device(s)". That one is in the status bar of the
    /// main window, under a running mirror, which is about as visible as a
    /// string gets.
    ///
    /// Log lines are exempt: nobody reads a log for its prose.
    /// </summary>
    [Fact]
    public void NoUserFacingStringSpellsAPluralWithBrackets()
    {
        var offenders = new List<string>();

        var files = TestPaths.UiSourceDirs().SelectMany(dir => Directory
            .EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                     || f.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase)));

        foreach (var file in files)
        {
            var lines = File.ReadAllLines(file);

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];

                var at = line.IndexOf("(s)", StringComparison.Ordinal);
                if (at < 0) continue;
                if (line.Contains("Log.", StringComparison.Ordinal)) continue;

                var t = line.TrimStart();
                if (t.StartsWith("//") || t.StartsWith("///")) continue;

                // Only inside a string. Without this the check trips over
                // every lambda parameter named s — Where(s => ...) contains
                // the same three characters and means nothing like it.
                var quote = line.IndexOf('"');
                if (quote < 0 || quote > at) continue;

                offenders.Add($"{Path.GetFileName(file)}:{i + 1}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Strings spelling a plural as \"(s)\". StatusLabels already says " +
            "these properly: " + string.Join(", ", offenders));
    }
}
