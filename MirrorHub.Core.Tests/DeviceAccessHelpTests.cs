using MirrorHub.Core.Adb;
using MirrorHub.Core.Models;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// Recognising a device that is visible but unusable, and saying what to do.
/// </summary>
/// <remarks>
/// Missing udev rules are the biggest first-run obstacle on Linux and the
/// failure is quiet — the phone appears in the list and simply refuses to work.
/// These pin both halves: that the state is recognised at all, and that the
/// advice points at the right machine.
/// </remarks>
public class DeviceAccessHelpTests
{
    // --- Parsing ------------------------------------------------------------

    [Fact]
    public void NoPermissionsIsRecognisedRatherThanUnknown()
    {
        // What adb actually prints on Linux without udev rules. It is several
        // words, so it cannot be matched the way the single-word states are.
        const string output = """
            List of devices attached
            1234567890ABCDEF       no permissions (user zz is not in the plugdev group); see [http://developer.android.com/tools/device.html]
            """;

        var device = Assert.Single(AdbService.Parse(output));

        Assert.Equal(DeviceState.NoPermissions, device.State);
        Assert.Equal("1234567890ABCDEF", device.Serial);
    }

    [Fact]
    public void NoPermissionsIsNotConfusedWithUnauthorized()
    {
        // Different cause, different machine to fix it on.
        const string output = """
            List of devices attached
            AAAA    unauthorized
            BBBB    no permissions (udev requires plugdev group membership)
            """;

        var devices = AdbService.Parse(output);

        Assert.Equal(DeviceState.Unauthorized, devices.Single(d => d.Serial == "AAAA").State);
        Assert.Equal(DeviceState.NoPermissions, devices.Single(d => d.Serial == "BBBB").State);
    }

    [Theory]
    [InlineData("device", DeviceState.Online)]
    [InlineData("offline", DeviceState.Offline)]
    [InlineData("unauthorized", DeviceState.Unauthorized)]
    public void TheOtherStatesStillParse(string word, DeviceState expected)
    {
        var device = Assert.Single(AdbService.Parse($"List of devices attached\nSERIAL\t{word}"));

        Assert.Equal(expected, device.State);
    }

    [Fact]
    public void AnUnrecognisedStateIsStillUnknown()
    {
        var device = Assert.Single(AdbService.Parse("List of devices attached\nSERIAL\tsideloading"));

        Assert.Equal(DeviceState.Unknown, device.State);
    }

    // --- Advice -------------------------------------------------------------

    [Fact]
    public void UnauthorizedPointsAtThePhone()
    {
        var remedy = DeviceAccessHelp.Remedy(DeviceState.Unauthorized, "linux");

        Assert.Contains("USB debugging", remedy);
        // The fix is a prompt on the device, so it must not send anyone to a
        // terminal.
        Assert.DoesNotContain("sudo", remedy);
    }

    [Fact]
    public void NoPermissionsOnLinuxPointsAtTheComputer()
    {
        var remedy = DeviceAccessHelp.Remedy(DeviceState.NoPermissions, "linux");

        Assert.Contains("udev", remedy);
        Assert.Contains("plugdev", remedy);

        // Telling a Linux user to check their phone when the problem is on
        // their laptop is the most common way to lose an hour here.
        Assert.DoesNotContain("Allow USB debugging", remedy);
    }

    [Theory]
    [InlineData("win")]
    [InlineData("mac")]
    public void OtherPlatformsAreNotSentToUdev(string platform)
    {
        var remedy = DeviceAccessHelp.Remedy(DeviceState.NoPermissions, platform);

        // Neither has udev, so naming it would send them somewhere that does
        // not exist.
        Assert.DoesNotContain("udev", remedy);
        Assert.False(DeviceAccessHelp.UsesUdevRules(platform));
    }

    [Fact]
    public void OnlyLinuxUsesUdevRules()
    {
        Assert.True(DeviceAccessHelp.UsesUdevRules("linux"));
        Assert.False(DeviceAccessHelp.UsesUdevRules("win"));
        Assert.False(DeviceAccessHelp.UsesUdevRules("mac"));
    }

    [Fact]
    public void TheUdevAdviceInstallsTheMaintainedPackage()
    {
        // Rather than pasting a vendor id into /etc/udev/rules.d, which works
        // once and rots as soon as someone plugs in a different phone.
        Assert.Contains("android-sdk-platform-tools-common", DeviceAccessHelp.UdevCommand);
        Assert.Contains("usermod", DeviceAccessHelp.UdevCommand);

        // Group membership only takes effect on a new login, and leaving that
        // out makes the advice look like it did not work.
        Assert.Contains("log out", DeviceAccessHelp.UdevCommand);
    }

    [Fact]
    public void AHealthyDeviceNeedsNothingSaid()
    {
        Assert.False(DeviceAccessHelp.NeedsAttention(DeviceState.Online));
        Assert.Null(DeviceAccessHelp.Describe(DeviceState.Online));
        Assert.Null(DeviceAccessHelp.Remedy(DeviceState.Online, "linux"));
    }

    [Theory]
    [InlineData(DeviceState.Unauthorized)]
    [InlineData(DeviceState.NoPermissions)]
    [InlineData(DeviceState.Offline)]
    public void EveryActionableStateHasBothAReasonAndAFix(DeviceState state)
    {
        Assert.True(DeviceAccessHelp.NeedsAttention(state));
        Assert.False(string.IsNullOrWhiteSpace(DeviceAccessHelp.Describe(state)));
        Assert.False(string.IsNullOrWhiteSpace(DeviceAccessHelp.Remedy(state, "linux")));
    }
}
