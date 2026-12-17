using MirrorHub.App;
using MirrorHub.Core.Settings;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// adb remembers the pairing, but nothing remembered the address. Reconnecting
/// to a device you had already paired meant finding its IP again — on the
/// phone, in Wireless debugging — and typing it back in. The one fact the
/// application was best placed to know was the one it made the user look up.
/// </summary>
public class RecentConnectionTests
{
    private static readonly DateTime Now = new(2026, 9, 24, 12, 0, 0);

    private static RecentConnection R(string hostPort, string? name = null, int daysAgo = 0) =>
        new() { HostPort = hostPort, Name = name, LastUsed = Now.AddDays(-daysAgo) };

    [Fact]
    public void TheNewestConnectionComesFirst()
    {
        var list = RecentConnections.Remember(
            new[] { R("10.0.0.1:5555") }, "10.0.0.2:5555", "Pixel", Now);

        Assert.Equal("10.0.0.2:5555", list[0].HostPort);
        Assert.Equal(2, list.Count);
    }

    /// <summary>
    /// Reconnecting to the same address moves it up rather than adding a
    /// second copy. A recents list that fills with one device is a recents
    /// list with no recents in it.
    /// </summary>
    [Fact]
    public void ReconnectingPromotesRatherThanDuplicates()
    {
        var list = RecentConnections.Remember(
            new[] { R("10.0.0.1:5555"), R("10.0.0.2:5555") },
            "10.0.0.2:5555", "Pixel", Now);

        Assert.Equal(2, list.Count);
        Assert.Equal("10.0.0.2:5555", list[0].HostPort);
    }

    [Fact]
    public void AddressesAreMatchedWithoutRegardToCase()
    {
        var list = RecentConnections.Remember(
            new[] { R("ABC.local:5555") }, "abc.local:5555", null, Now);

        Assert.Single(list);
    }

    /// <summary>
    /// A name already known is kept when the new connection does not carry
    /// one: an address that once had a name does not stop deserving it just
    /// because adb has not reported the device yet.
    /// </summary>
    [Fact]
    public void AKnownNameSurvivesAConnectionThatDoesNotCarryOne()
    {
        var list = RecentConnections.Remember(
            new[] { R("10.0.0.1:5555", "Pixel 8") }, "10.0.0.1:5555", null, Now);

        Assert.Equal("Pixel 8", list[0].Name);
    }

    [Fact]
    public void ANewNameReplacesAnOldOne()
    {
        var list = RecentConnections.Remember(
            new[] { R("10.0.0.1:5555", "Old name") }, "10.0.0.1:5555", "Renamed", Now);

        Assert.Equal("Renamed", list[0].Name);
    }

    /// <summary>
    /// The list is capped. One long enough to need scanning is one people stop
    /// scanning, and an address from months ago is more likely to have been
    /// reassigned by DHCP than to still be right.
    /// </summary>
    [Fact]
    public void TheListIsCappedAndDropsTheOldest()
    {
        var existing = Enumerable.Range(1, RecentConnections.Limit)
            .Select(i => R($"10.0.0.{i}:5555"))
            .ToList();

        var list = RecentConnections.Remember(existing, "10.0.0.99:5555", null, Now);

        Assert.Equal(RecentConnections.Limit, list.Count);
        Assert.Equal("10.0.0.99:5555", list[0].HostPort);
        Assert.DoesNotContain(list, r => r.HostPort == $"10.0.0.{RecentConnections.Limit}:5555");
    }

    [Fact]
    public void ForgettingRemovesExactlyOne()
    {
        var list = RecentConnections.Forget(
            new[] { R("10.0.0.1:5555"), R("10.0.0.2:5555") }, "10.0.0.1:5555");

        Assert.Single(list);
        Assert.Equal("10.0.0.2:5555", list[0].HostPort);
    }

    /// <summary>
    /// The address is shown even when a name is known: two phones on a desk
    /// can be the same model, and the address is what says which one this is.
    /// </summary>
    [Fact]
    public void TheDescriptionAlwaysIncludesTheAddress()
    {
        Assert.Equal("Pixel 8 · 10.0.0.1:5555",
            RecentConnections.Describe(R("10.0.0.1:5555", "Pixel 8")));

        Assert.Equal("10.0.0.1:5555",
            RecentConnections.Describe(R("10.0.0.1:5555")));
    }

    /// <summary>
    /// Relative, because the question a recents list answers is "is this
    /// still likely to be right", and a timestamp makes the reader do that
    /// arithmetic themselves.
    /// </summary>
    [Theory]
    [InlineData(0, 0, "just now")]
    [InlineData(0, 25, "25 minutes ago")]
    [InlineData(0, 75, "an hour ago")]
    [InlineData(0, 300, "5 hours ago")]
    [InlineData(1, 0, "yesterday")]
    [InlineData(5, 0, "5 days ago")]
    public void AgeReadsAsEnglish(int days, int minutes, string expected)
    {
        var r = new RecentConnection
        {
            HostPort = "10.0.0.1:5555",
            LastUsed = Now.AddDays(-days).AddMinutes(-minutes),
        };

        Assert.Equal(expected, RecentConnections.LastUsedText(r, Now));
    }
}
