using MirrorHub.Core.Adb;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// The Connect dialog used to accept any non-empty string and hand it to
/// <c>adb connect</c>, so a typo surfaced several seconds later as a generic
/// connection failure. These cases are the ones a person actually types or
/// pastes.
/// </summary>
public class DeviceAddressTests
{
    [Theory]
    [InlineData("192.168.1.42:5555", "192.168.1.42", 5555)]
    [InlineData("192.168.1.42:37541", "192.168.1.42", 37541)]
    [InlineData("10.0.0.1:1", "10.0.0.1", 1)]
    [InlineData("10.0.0.1:65535", "10.0.0.1", 65535)]
    [InlineData("  192.168.1.42:5555  ", "192.168.1.42", 5555)]
    [InlineData("pixel-8-pro.local:5555", "pixel-8-pro.local", 5555)]
    public void ParsesAnAddress(string raw, string host, int port)
    {
        Assert.True(DeviceAddress.TryParse(raw, out var a, out var error), error);
        Assert.Equal(host, a!.Host);
        Assert.Equal(port, a.Port);
    }

    [Theory]
    [InlineData("192.168.1.42")]
    [InlineData("10.0.0.1")]
    public void AMissingPortIsNotAnError(string raw)
    {
        // 5555 is adb's default. Rejecting an address for omitting it would be
        // pedantry: the dialog says which port it is going to use instead.
        Assert.True(DeviceAddress.TryParse(raw, out var a, out _));
        Assert.Equal(DeviceAddress.DefaultPort, a!.Port);
    }

    [Theory]
    [InlineData("", "Enter the device address.")]
    [InlineData("   ", "Enter the device address.")]
    [InlineData(":5555", "Enter the device's IP address before the port.")]
    [InlineData("192.168.1.42:0", "Port must be between 1 and 65535.")]
    [InlineData("192.168.1.42:65536", "Port must be between 1 and 65535.")]
    [InlineData("192.168.1.42:-1", "Port must be between 1 and 65535.")]
    public void NamesTheFix(string raw, string expected)
    {
        Assert.False(DeviceAddress.TryParse(raw, out _, out var error));
        Assert.Equal(expected, error);
    }

    [Theory]
    [InlineData("192.168.1.42:abc")]
    [InlineData("192.168.1.42:55 55")]
    [InlineData("not an address")]
    [InlineData("192.168.1.42:")]
    public void RejectsWhatCannotWork(string raw)
    {
        Assert.False(DeviceAddress.TryParse(raw, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));

        // Never a bare "invalid": every message has to leave the user with
        // something to do.
        Assert.True(error!.Length > 20, $"Unhelpfully terse message: '{error}'");
    }

    [Fact]
    public void ErrorsAreSentences()
    {
        // They are rendered directly under the field, so they read as prose.
        string[] bad = { "", ":5555", "192.168.1.42:0", "nope nope" };

        foreach (var raw in bad)
        {
            Assert.False(DeviceAddress.TryParse(raw, out _, out var error));
            Assert.EndsWith(".", error);
            Assert.True(char.IsUpper(error![0]), $"Message should start capitalised: '{error}'");
        }
    }

    [Theory]
    [InlineData("adb connect 192.168.1.42:5555")]
    [InlineData("tcp://192.168.1.42:5555")]
    public void ToleratesWhatPeopleActuallyPaste(string raw)
    {
        // Copying the command out of a terminal or a wiki page is the common
        // case; making the user trim it by hand is a pointless obstacle.
        Assert.True(DeviceAddress.TryParse(raw, out var a, out var error), error);
        Assert.Equal("192.168.1.42", a!.Host);
        Assert.Equal(5555, a.Port);
    }

    [Fact]
    public void ExtractsAnAddressFromSurroundingText()
    {
        var a = DeviceAddress.Extract("IP address & Port\n192.168.1.88:37541\nPairing code: 482917");
        Assert.NotNull(a);
        Assert.Equal("192.168.1.88", a!.Host);
        Assert.Equal(37541, a.Port);
    }

    [Fact]
    public void ExtractReturnsNullWhenThereIsNothingAddressShaped()
    {
        Assert.Null(DeviceAddress.Extract("no numbers here at all"));
        Assert.Null(DeviceAddress.Extract(""));
        Assert.Null(DeviceAddress.Extract(null));
    }

    [Theory]
    [InlineData("[fe80::1]:5555", "fe80::1", 5555)]
    [InlineData("fe80::1", "fe80::1", 5555)]
    public void HandlesIPv6WithoutMistakingItsColonsForAPort(string raw, string host, int port)
    {
        Assert.True(DeviceAddress.TryParse(raw, out var a, out var error), error);
        Assert.Equal(host, a!.Host);
        Assert.Equal(port, a.Port);
    }

    [Fact]
    public void RoundTripsThroughToString()
    {
        foreach (var raw in new[] { "192.168.1.42:5555", "10.0.0.1:37541", "[fe80::1]:5555" })
        {
            Assert.True(DeviceAddress.TryParse(raw, out var a, out _));
            Assert.True(DeviceAddress.TryParse(a!.ToString(), out var again, out _));
            Assert.Equal(a, again);
        }
    }
}
