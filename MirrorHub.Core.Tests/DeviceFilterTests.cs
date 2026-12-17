using MirrorHub.Core.Models;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// Narrowing a bench of devices to the one you are looking for.
/// </summary>
public class DeviceFilterTests
{
    private static AndroidDevice Device(string serial, string? model = null)
        => new(serial, DeviceState.Online, DeviceTransport.Usb, model, null);

    private static IReadOnlyList<AndroidDevice> Apply(
        IEnumerable<AndroidDevice> devices, string? query, params (string Serial, string Alias)[] aliases)
        => DeviceFilter.Apply(devices, query, d =>
        {
            var alias = aliases.FirstOrDefault(a => a.Serial == d.Serial).Alias;
            return (d.Serial, d.Model, alias);
        });

    // --- What counts as a match ---------------------------------------------

    [Fact]
    public void AnEmptyQueryKeepsEverything()
    {
        var devices = new[] { Device("A"), Device("B") };

        Assert.Equal(2, Apply(devices, null).Count);
        Assert.Equal(2, Apply(devices, "").Count);
        Assert.Equal(2, Apply(devices, "   ").Count);
    }

    [Fact]
    public void EveryNameADeviceGoesByIsSearched()
    {
        // The alias the user chose, the model the manufacturer chose, and the
        // serial on the label. People arrive from all three.
        Assert.True(DeviceFilter.Matches("bench", "R5CT", "SM-G991B", "Bench phone 2"));
        Assert.True(DeviceFilter.Matches("SM-G99", "R5CT", "SM-G991B", "Bench phone 2"));
        Assert.True(DeviceFilter.Matches("R5CT", "R5CT", "SM-G991B", "Bench phone 2"));
    }

    [Fact]
    public void MatchingIsCaseInsensitive()
    {
        Assert.True(DeviceFilter.Matches("pixel", "abc", "Pixel 8"));
        Assert.True(DeviceFilter.Matches("PIXEL", "abc", "Pixel 8"));
    }

    [Fact]
    public void TheMatchIsASubstringNotAPrefix()
    {
        // A serial is a long opaque string and the memorable part is rarely at
        // the front — people type the last four characters off a label.
        Assert.True(DeviceFilter.Matches("9F2A", "RF8N204X9F2A"));
        Assert.False(DeviceFilter.Matches("ZZZZ", "RF8N204X9F2A"));
    }

    [Fact]
    public void SurroundingSpaceIsIgnored()
    {
        // Typed with a trailing space, or pasted with one.
        Assert.True(DeviceFilter.Matches("  pixel  ", "abc", "Pixel 8"));
    }

    [Fact]
    public void ADeviceWithNoModelOrAliasIsStillSearchableBySerial()
    {
        Assert.True(DeviceFilter.Matches("abc", "abc123", model: null, alias: null));
        Assert.False(DeviceFilter.Matches("pixel", "abc123", model: null, alias: null));
    }

    // --- The list -----------------------------------------------------------

    [Fact]
    public void OnlyMatchingDevicesAreKept()
    {
        var devices = new[] { Device("A1", "Pixel 8"), Device("B2", "Galaxy S21"), Device("C3", "Pixel 6") };

        var kept = Apply(devices, "pixel");

        Assert.Equal(2, kept.Count);
        Assert.Equal(["A1", "C3"], kept.Select(d => d.Serial));
    }

    [Fact]
    public void TheRemainingDevicesKeepTheirOrder()
    {
        // Filtering a list people have learned the shape of should remove
        // rows, not rearrange the ones that stay.
        var devices = new[] { Device("C", "Pixel"), Device("A", "Pixel"), Device("B", "Pixel") };

        Assert.Equal(["C", "A", "B"], Apply(devices, "pixel").Select(d => d.Serial));
    }

    [Fact]
    public void AnAliasIsSearchedEvenWhenTheModelDoesNotMatch()
    {
        var devices = new[] { Device("A1", "SM-G991B"), Device("B2", "SM-G991B") };

        var kept = Apply(devices, "spare", ("B2", "Spare handset"));

        Assert.Equal("B2", Assert.Single(kept).Serial);
    }

    [Fact]
    public void NoMatchIsAnEmptyListRatherThanEverything()
    {
        // The failure that would make a filter useless: falling back to the
        // full list when nothing matched.
        Assert.Empty(Apply([Device("A1", "Pixel")], "nothing-like-this"));
    }

    // --- Saying why the list is empty ---------------------------------------

    [Fact]
    public void AnEmptyListWithNoQueryAsksForADevice()
    {
        Assert.Contains("Plug one in", DeviceFilter.DescribeEmpty(null, 0));
    }

    [Fact]
    public void AnEmptyListUnderAQueryNamesTheQuery()
    {
        // Otherwise it reads equally as "nothing is connected" and "your
        // search matched nothing", and those need opposite reactions.
        var text = DeviceFilter.DescribeEmpty("pixel", totalDevices: 4);

        Assert.Contains("pixel", text);
        Assert.Contains("4 devices", text);
        Assert.DoesNotContain("Plug one in", text);
    }

    [Fact]
    public void AQueryWithNothingConnectedStillAsksForADevice()
    {
        // A filter matching nothing out of nothing is not a filter problem.
        Assert.Contains("Plug one in", DeviceFilter.DescribeEmpty("pixel", totalDevices: 0));
    }
}
