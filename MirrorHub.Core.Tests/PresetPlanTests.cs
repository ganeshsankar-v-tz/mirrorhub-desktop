using MirrorHub.Core.Models;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// Applying a preset stops mirrors, which is not a thing to find out about
/// afterwards. Working the plan out as a value is what lets the dialog show it
/// before it happens — and lets these tests check the one rule that matters.
/// </summary>
public class PresetPlanTests
{
    private static PresetPlan Plan(
        string[] wanted, string[] mirroring, string[] online) =>
        new(wanted, mirroring, online, s => s.ToUpperInvariant());

    /// <summary>
    /// The rule this class exists for.
    ///
    /// A device in the preset that is already mirroring is left alone.
    /// Restarting it would drop the video for several seconds, lose whatever
    /// the user was doing on that phone, and look exactly like a crash.
    /// </summary>
    [Fact]
    public void ADeviceAlreadyMirroringIsNeverRestarted()
    {
        var p = Plan(wanted: new[] { "a", "b" },
                     mirroring: new[] { "a" },
                     online: new[] { "a", "b" });

        Assert.Equal(PresetAction.Keep, p.Steps.First(s => s.Serial == "a").Action);
        Assert.DoesNotContain("a", p.Serials(PresetAction.Start));
        Assert.DoesNotContain("a", p.Serials(PresetAction.Stop));
    }

    [Fact]
    public void AConnectedDeviceNotYetMirroringIsStarted()
    {
        var p = Plan(new[] { "a" }, Array.Empty<string>(), new[] { "a" });

        Assert.Equal(new[] { "a" }, p.Serials(PresetAction.Start));
    }

    /// <summary>
    /// Restoring a workspace means ending up with that workspace, not that
    /// workspace plus whatever happened to be open already.
    /// </summary>
    [Fact]
    public void SomethingMirroringThatThePresetDoesNotNameIsStopped()
    {
        var p = Plan(new[] { "a" }, new[] { "a", "stray" }, new[] { "a", "stray" });

        Assert.Equal(new[] { "stray" }, p.Serials(PresetAction.Stop));
    }

    /// <summary>
    /// A device the preset names that adb cannot see is reported, not silently
    /// skipped: the restored workspace will be missing a tile and the user
    /// should learn that from the plan rather than from counting.
    /// </summary>
    [Fact]
    public void ADeviceThatIsNotConnectedIsCalledOut()
    {
        var p = Plan(new[] { "a", "gone" }, Array.Empty<string>(), new[] { "a" });

        Assert.Equal(new[] { "gone" }, p.Serials(PresetAction.Unavailable));
        Assert.DoesNotContain("gone", p.Serials(PresetAction.Start));
    }

    /// <summary>A device that is present but offline is not startable either.</summary>
    [Fact]
    public void AnOfflineDeviceIsUnavailableRatherThanStartable()
    {
        // "b" is known to the fleet but absent from the online set.
        var p = Plan(new[] { "b" }, Array.Empty<string>(), Array.Empty<string>());

        Assert.Equal(PresetAction.Unavailable, p.Steps.Single().Action);
    }

    [Fact]
    public void ThePlanKeepsThePresetsOwnOrder()
    {
        var p = Plan(new[] { "c", "a", "b" }, Array.Empty<string>(), new[] { "a", "b", "c" });

        Assert.Equal(new[] { "c", "a", "b" }, p.Steps.Select(s => s.Serial));
    }

    /// <summary>
    /// Applying the preset you are already in changes nothing, and saying so
    /// is better than a progress message for work that never happens.
    /// </summary>
    [Fact]
    public void ApplyingThePresetYouAreAlreadyInIsANoOp()
    {
        var p = Plan(new[] { "a", "b" }, new[] { "a", "b" }, new[] { "a", "b" });

        Assert.True(p.IsNoOp);
        Assert.Equal("2 already mirroring", p.Summary());
    }

    /// <summary>
    /// An unavailable device alone is still a no-op: nothing starts and
    /// nothing stops, however much the preset wanted otherwise.
    /// </summary>
    [Fact]
    public void APresetOfOnlyMissingDevicesDoesNothing()
    {
        var p = Plan(new[] { "gone" }, Array.Empty<string>(), Array.Empty<string>());

        Assert.True(p.IsNoOp);
        Assert.Equal("1 not connected", p.Summary());
    }

    /// <summary>
    /// The summary names what will happen and omits the zeroes. Four counts of
    /// nothing reads as noise, and a summary that reads as noise stops being
    /// read at all.
    /// </summary>
    [Fact]
    public void TheSummaryOmitsWhatIsNotHappening()
    {
        var p = Plan(new[] { "a", "b", "gone" }, new[] { "a", "stray" }, new[] { "a", "b" });

        Assert.Equal("1 already mirroring · 1 to start · 1 to stop · 1 not connected",
            p.Summary());
    }

    [Fact]
    public void AnEmptyPresetStopsEverythingAndSaysSo()
    {
        var p = Plan(Array.Empty<string>(), new[] { "a", "b" }, new[] { "a", "b" });

        Assert.Equal(2, p.Count(PresetAction.Stop));
        Assert.False(p.IsNoOp);
        Assert.Equal("2 to stop", p.Summary());
    }

    [Fact]
    public void EveryStepCarriesADisplayName()
    {
        var p = Plan(new[] { "a" }, Array.Empty<string>(), new[] { "a" });

        Assert.Equal("A", p.Steps.Single().Name);
    }
}
