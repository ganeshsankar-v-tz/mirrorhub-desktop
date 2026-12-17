using MirrorHub.Streaming.Server;
using Xunit;

namespace MirrorHub.Streaming.Tests;

/// <summary>
/// Tracking adb forwards so crash-orphaned ones can be cleaned up.
/// </summary>
/// <remarks>
/// The rule that earns this file is the safety one: only forwards belonging to
/// a dead process may be removed. Sweeping every
/// <c>localabstract:scrcpy_*</c> forward would be simpler and would break a
/// running scrcpy or QtScrcpy session that has nothing to do with us.
/// </remarks>
public class ForwardRegistryTests : IDisposable
{
    private readonly string _path = Path.Combine(
        Path.GetTempPath(), "mirrorhub-forwards-" + Guid.NewGuid().ToString("N") + ".tsv");

    public void Dispose()
    {
        try { File.Delete(_path); } catch { }
    }

    private ForwardRegistry Registry(int pid) => new(_path, pid);

    [Fact]
    public void ARecordedForwardIsRemembered()
    {
        var registry = Registry(100);
        registry.Record("serial-a", "tcp:5555");

        var entry = Assert.Single(registry.Entries());
        Assert.Equal(new ForwardEntry(100, "serial-a", "tcp:5555"), entry);
    }

    [Fact]
    public void ForgettingRemovesOnlyThatEntry()
    {
        var registry = Registry(100);
        registry.Record("a", "tcp:1");
        registry.Record("b", "tcp:2");

        registry.Forget("a", "tcp:1");

        var entry = Assert.Single(registry.Entries());
        Assert.Equal("b", entry.Serial);
    }

    [Fact]
    public void OnlyEntriesFromDeadProcessesAreStale()
    {
        // 100 is us, 200 is another live MirrorHub, 300 crashed.
        var registry = Registry(100);
        registry.Record("a", "tcp:1");

        Registry(200).Record("b", "tcp:2");
        Registry(300).Record("c", "tcp:3");

        var stale = registry.StaleEntries(pid => pid != 300);

        var entry = Assert.Single(stale);
        Assert.Equal(300, entry.Pid);
        Assert.Equal("c", entry.Serial);
    }

    [Fact]
    public void OurOwnForwardsAreNeverStale()
    {
        // The running session is using them.
        var registry = Registry(100);
        registry.Record("a", "tcp:1");

        Assert.Empty(registry.StaleEntries(_ => false));
    }

    [Fact]
    public void AnotherLiveInstancesForwardsAreLeftAlone()
    {
        // Two MirrorHub windows open at once must not sweep each other.
        var registry = Registry(100);
        Registry(200).Record("b", "tcp:2");

        Assert.Empty(registry.StaleEntries(pid => pid == 200));
    }

    [Fact]
    public void RemovingStaleEntriesClearsThemFromTheRecord()
    {
        var registry = Registry(100);
        registry.Record("mine", "tcp:1");
        Registry(300).Record("theirs", "tcp:3");

        var stale = registry.StaleEntries(pid => pid != 300);
        registry.Remove(stale);

        var entry = Assert.Single(registry.Entries());
        Assert.Equal("mine", entry.Serial);
    }

    [Fact]
    public void MalformedLinesAreSkippedRatherThanThrowing()
    {
        // The file is appended to from several places and can be truncated by a
        // crash mid-write. A corrupt line must not stop the sweep that is there
        // to clean up after exactly that crash.
        File.WriteAllLines(_path, new[]
        {
            "not-a-number\tserial\ttcp:1",
            "100\tonly-two-fields",
            "",
            "300\tgood\ttcp:3",
        });

        var registry = Registry(100);

        var entry = Assert.Single(registry.Entries());
        Assert.Equal(new ForwardEntry(300, "good", "tcp:3"), entry);
    }

    [Fact]
    public void AMissingFileIsNotAnError()
    {
        // The normal case on a first run.
        var registry = Registry(100);

        Assert.Empty(registry.Entries());
        Assert.Empty(registry.StaleEntries(_ => false));
        registry.Forget("a", "tcp:1");
        registry.Remove(Array.Empty<ForwardEntry>());
    }

    [Fact]
    public void EntriesRoundTripThroughTheirTextForm()
    {
        var original = new ForwardEntry(4242, "192.168.1.66:41083", "tcp:55010");

        Assert.True(ForwardEntry.TryParse(original.ToLine(), out var parsed));
        Assert.Equal(original, parsed);
    }
}
