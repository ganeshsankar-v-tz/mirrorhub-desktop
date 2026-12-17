using MirrorHub.Core.Models;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// The first-run check, and whether it says the useful thing.
/// </summary>
/// <remarks>
/// The case that matters is a Linux machine with no udev rules and a phone
/// plugged in: adb lists the device, the phone never prompts, and nothing
/// works. It is also the hardest situation to test by hand, which is why the
/// facts are handed in rather than gathered.
/// </remarks>
public class SetupReportTests
{
    private static AndroidDevice Device(DeviceState state, string serial = "ABC123")
        => new(serial, state, DeviceTransport.Usb, "Pixel", "pixel");

    private static SetupFacts Healthy(
        string platform = "linux",
        params AndroidDevice[] devices)
        => new(
            ServerJarPath: "/opt/mirrorhub/scrcpy-server",
            DecoderProblem: null,
            AdbWorks: true,
            Devices: devices,
            Platform: platform);

    private static SetupCheck Find(IReadOnlyList<SetupCheck> checks, string title)
        => Assert.Single(checks, c => c.Title == title);

    // --- The good case ------------------------------------------------------

    [Fact]
    public void AWorkingMachineHasNothingToFix()
    {
        var checks = SetupReport.Build(Healthy(devices: Device(DeviceState.Online)));

        Assert.All(checks, c => Assert.Equal(SetupStatus.Ok, c.Status));
        Assert.True(SetupReport.IsReady(checks));
    }

    [Fact]
    public void NoDevicesIsNotAProblem()
    {
        // Opening the app before plugging anything in is ordinary, and a red
        // cross for it would teach people to ignore the screen.
        var checks = SetupReport.Build(Healthy());

        Assert.True(SetupReport.IsReady(checks));
        Assert.Equal(SetupStatus.Ok, Find(checks, "Devices").Status);
    }

    [Fact]
    public void EveryCheckIsNamedAndExplained()
    {
        foreach (var check in SetupReport.Build(Healthy()))
        {
            Assert.False(string.IsNullOrWhiteSpace(check.Title));
            Assert.False(string.IsNullOrWhiteSpace(check.Detail));
        }
    }

    // --- The things that stop mirroring -------------------------------------

    [Fact]
    public void AMissingServerJarBlocksEverything()
    {
        var facts = Healthy() with { ServerJarPath = null };

        var checks = SetupReport.Build(facts);
        var engine = Find(checks, "Mirroring engine");

        Assert.Equal(SetupStatus.Problem, engine.Status);
        Assert.Contains("setup-scrcpy", engine.Remedy);
        Assert.False(SetupReport.IsReady(checks));
    }

    [Fact]
    public void ABrokenDecoderBlocksEverythingAndSaysWhy()
    {
        var facts = Healthy() with { DecoderProblem = "libavcodec.so.62 was not found." };

        var check = Find(SetupReport.Build(facts), "Video decoder");

        Assert.Equal(SetupStatus.Problem, check.Status);
        Assert.Contains("libavcodec.so.62", check.Detail);
    }

    [Fact]
    public void MissingAdbOnLinuxNamesThePackage()
    {
        // The one platform where adb genuinely may not be installed, because
        // it is not ours to bundle in a .deb.
        var facts = Healthy() with { AdbWorks = false };

        var check = Find(SetupReport.Build(facts), "Android Debug Bridge");

        Assert.Equal(SetupStatus.Problem, check.Status);
        Assert.Contains("apt install", check.Remedy);
    }

    [Fact]
    public void MissingAdbElsewherePointsAtOurOwnSetup()
    {
        var facts = Healthy("mac") with { AdbWorks = false };

        Assert.DoesNotContain("apt", Find(SetupReport.Build(facts), "Android Debug Bridge").Remedy);
    }

    [Fact]
    public void WithoutAdbThereIsNothingToSayAboutDevices()
    {
        // A device list gathered without a working adb is not a fact, and
        // "no devices" alongside "adb is broken" reads as a second problem.
        var facts = Healthy(devices: Device(DeviceState.Online)) with { AdbWorks = false };

        Assert.DoesNotContain(SetupReport.Build(facts), c => c.Title == "Devices");
    }

    // --- The reason this screen exists --------------------------------------

    [Fact]
    public void AUdevBlockedDeviceIsExplainedWithTheCommand()
    {
        var checks = SetupReport.Build(
            Healthy("linux", Device(DeviceState.NoPermissions)));

        var devices = Find(checks, "Devices");

        Assert.Equal(SetupStatus.Warning, devices.Status);
        Assert.Contains("not allowed to access", devices.Detail);
        Assert.Contains("udev", devices.Remedy);
        Assert.Contains(DeviceAccessHelpText.UdevPackage, devices.Remedy);
    }

    [Fact]
    public void AUdevBlockedDeviceDoesNotStopTheUserGettingOn()
    {
        // The phone may not be the one they care about, and a second one may
        // work fine. Warning, not problem.
        var checks = SetupReport.Build(
            Healthy("linux", Device(DeviceState.NoPermissions)));

        Assert.True(SetupReport.IsReady(checks));
    }

    [Fact]
    public void AnUnauthorisedDeviceIsSentToThePhoneNotTheHost()
    {
        var devices = Find(
            SetupReport.Build(Healthy("linux", Device(DeviceState.Unauthorized))),
            "Devices");

        Assert.Contains("Allow USB debugging", devices.Remedy);
        Assert.DoesNotContain("udev", devices.Remedy);
    }

    [Fact]
    public void OnMacTheSameStateNeverMentionsUdev()
    {
        // /etc/udev does not exist there, and sending someone to it is worse
        // than saying nothing.
        var devices = Find(
            SetupReport.Build(Healthy("mac", Device(DeviceState.NoPermissions))),
            "Devices");

        Assert.DoesNotContain("udev", devices.Remedy);
        Assert.DoesNotContain("apt", devices.Remedy);
    }

    [Fact]
    public void AWorkingDeviceAlongsideABlockedOneStillReportsTheBlockedOne()
    {
        // Counting the good one and staying quiet would hide the fault.
        var checks = SetupReport.Build(Healthy(
            "linux",
            Device(DeviceState.Online, "GOOD"),
            Device(DeviceState.NoPermissions, "BLOCKED")));

        Assert.Equal(SetupStatus.Warning, Find(checks, "Devices").Status);
    }

    [Fact]
    public void ReadyDevicesAreCountedInWords()
    {
        var devices = Find(
            SetupReport.Build(Healthy(
                "linux",
                Device(DeviceState.Online, "A"),
                Device(DeviceState.Online, "B"))),
            "Devices");

        Assert.Contains("2 devices", devices.Detail);
    }

    [Fact]
    public void ADeviceInAnUnknownStateIsNotReportedAsReady()
    {
        var devices = Find(
            SetupReport.Build(Healthy("linux", Device(DeviceState.Unknown))),
            "Devices");

        Assert.Contains("No devices yet", devices.Detail);
    }

    // --- What this build can and cannot record ------------------------------

    [Fact]
    public void NothingIsSaidAboutRecordingWhenItAllWorks()
    {
        // A row confirming that every feature is present is a row nobody
        // needs to read.
        Assert.DoesNotContain(SetupReport.Build(Healthy()), c => c.Title == "Recording");
    }

    [Fact]
    public void ABuildThatCannotEncodeSaysWhatStillWorks()
    {
        // The scrcpy bundle: eleven decoders, no encoders. Per-device
        // recording is unaffected because it never encodes anything.
        var facts = Healthy() with { CanRecordCombined = false };

        var check = Find(SetupReport.Build(facts), "Recording");

        Assert.Equal(SetupStatus.Warning, check.Status);
        Assert.Contains("Recording each device works", check.Detail);
        Assert.Contains("combining several devices", check.Detail);
        Assert.DoesNotContain("durations", check.Detail);
    }

    [Fact]
    public void ABuildThatCannotReadBackSaysSoToo()
    {
        var facts = Healthy() with { CanInspectRecordings = false };

        var check = Find(SetupReport.Build(facts), "Recording");

        Assert.Contains("durations and thumbnails", check.Detail);
        Assert.DoesNotContain("combining", check.Detail);
    }

    [Fact]
    public void TwoMissingCapabilitiesReadAsASentence()
    {
        var facts = Healthy() with { CanRecordCombined = false, CanInspectRecordings = false };

        var check = Find(SetupReport.Build(facts), "Recording");

        Assert.Contains(", and ", check.Detail);
        Assert.DoesNotContain(",  ", check.Detail);
    }

    [Fact]
    public void ALimitedBuildStillLetsTheUserGetOn()
    {
        // It is a property of the build, not a fault in the machine, and
        // mirroring is unaffected.
        var facts = Healthy() with { CanRecordCombined = false, CanInspectRecordings = false };

        Assert.True(SetupReport.IsReady(SetupReport.Build(facts)));
    }

    [Fact]
    public void TheExplanationDoesNotPretendToBeACommand()
    {
        // There is nothing the user can run to change this, and advice that
        // implies otherwise wastes their afternoon.
        var facts = Healthy() with { CanRecordCombined = false };

        var check = Find(SetupReport.Build(facts), "Recording");

        Assert.NotNull(check.Remedy);
        Assert.DoesNotContain("setup-scrcpy", check.Remedy);
        Assert.DoesNotContain("sudo", check.Remedy);
    }

    [Fact]
    public void ABrokenDecoderIsNotFollowedByAListOfConsequences()
    {
        // Everything is unavailable when FFmpeg did not load. Repeating that
        // underneath the real fault buries it.
        var facts = Healthy() with
        {
            DecoderProblem = "libavcodec.so.62 was not found.",
            CanRecordCombined = false,
            CanInspectRecordings = false,
        };

        Assert.DoesNotContain(SetupReport.Build(facts), c => c.Title == "Recording");
    }

    /// <summary>
    /// The part of the udev advice the wizard must actually carry through.
    /// </summary>
    private static class DeviceAccessHelpText
    {
        public const string UdevPackage = "android-sdk-platform-tools-common";
    }
}
