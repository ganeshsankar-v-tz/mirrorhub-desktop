using MirrorHub.App;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// "24.1 MB of 48.0 MB (50%)" answers how far, which is not the question
/// people have while watching a progress bar. A bar that does not say how long
/// is a bar people sit and watch.
/// </summary>
public class DownloadProgressTests
{
    private const long MB = 1024 * 1024;

    [Fact]
    public void ItSaysHowFarHowFastAndHowLong()
    {
        var text = DownloadProgress.Describe(
            received: 24 * MB, total: 48 * MB, elapsed: TimeSpan.FromSeconds(12));

        Assert.Contains("24 MB of 48 MB", text);
        Assert.Contains("/s", text);
        Assert.Contains("left", text);
    }

    /// <summary>
    /// The first moments have no meaningful rate, so nothing is claimed. A
    /// download that opens with "about 4 hours left" and then says "a few
    /// seconds" is worse than one that waits a beat.
    /// </summary>
    [Fact]
    public void NoRateIsClaimedBeforeThereIsOneToMeasure()
    {
        Assert.Null(DownloadProgress.RateBytesPerSecond(1024, TimeSpan.FromMilliseconds(200)));
        Assert.Null(DownloadProgress.Remaining(1024, 48 * MB, TimeSpan.FromMilliseconds(200)));

        var text = DownloadProgress.Describe(1024, 48 * MB, TimeSpan.FromMilliseconds(200));

        Assert.DoesNotContain("/s", text);
        Assert.DoesNotContain("left", text);
    }

    /// <summary>
    /// A server that sends no Content-Length gives no total, so there is no
    /// honest percentage or estimate — only how much has arrived.
    /// </summary>
    [Fact]
    public void AnUnknownTotalIsNotGuessedAt()
    {
        var text = DownloadProgress.Describe(5 * MB, total: 0, elapsed: TimeSpan.FromSeconds(10));

        Assert.Contains("5 MB downloaded", text);
        Assert.DoesNotContain("of", text);
        Assert.DoesNotContain("left", text);
    }

    [Fact]
    public void NothingIsLeftOnceItIsFinished()
    {
        Assert.Null(DownloadProgress.Remaining(48 * MB, 48 * MB, TimeSpan.FromSeconds(20)));
    }

    /// <summary>
    /// The average, not the instantaneous rate: the latter jitters by a factor
    /// of several between reads, so an estimate built on it swings between "3
    /// seconds" and "2 minutes" while the user watches, which looks like the
    /// download is unstable.
    /// </summary>
    [Fact]
    public void TheRateIsTheAverageOverTheWholeDownload()
    {
        var rate = DownloadProgress.RateBytesPerSecond(10 * MB, TimeSpan.FromSeconds(5));

        Assert.Equal(2 * MB, rate!.Value, 0);
    }

    [Fact]
    public void RemainingFollowsFromTheAverageRate()
    {
        // 10 MB in 5s = 2 MB/s; 40 MB left = 20s.
        var left = DownloadProgress.Remaining(10 * MB, 50 * MB, TimeSpan.FromSeconds(5));

        Assert.Equal(20, left!.Value.TotalSeconds, 0);
    }

    /// <summary>Rounded to something a person would say.</summary>
    [Theory]
    [InlineData(2, "a few seconds")]
    [InlineData(12, "15 seconds")]
    [InlineData(45, "45 seconds")]
    [InlineData(80, "a minute")]
    [InlineData(200, "4 minutes")]
    [InlineData(7200, "over an hour")]
    public void DurationsReadAsEnglish(int seconds, string expected) =>
        Assert.Equal(expected, DownloadProgress.Duration(TimeSpan.FromSeconds(seconds)));
}

/// <summary>
/// The installer closes the application. Nothing checked what that would
/// interrupt, so pressing "Run installer" during a recording ended it — and a
/// recording is the one thing here that cannot be reproduced by doing it again.
/// </summary>
public class WorkInProgressTests
{
    [Fact]
    public void AnIdleApplicationHasNothingToWarnAbout() =>
        Assert.Null(WorkInProgress.Describe(Array.Empty<string>(), 0));

    [Fact]
    public void OpenMirrorsAreMentioned() =>
        Assert.Equal("3 mirrors are open.",
            WorkInProgress.Describe(Array.Empty<string>(), 3));

    [Fact]
    public void OneMirrorReadsAsOne() =>
        Assert.Equal("1 mirror is open.",
            WorkInProgress.Describe(Array.Empty<string>(), 1));

    /// <summary>
    /// Recordings come first and are named, because a mirror can be restarted
    /// in seconds and footage cannot be recovered at all.
    /// </summary>
    [Fact]
    public void RecordingsAreNamedAndComeFirst()
    {
        var text = WorkInProgress.Describe(new[] { "Pixel 8" }, 3);

        Assert.StartsWith("Pixel 8 is still recording", text);
        Assert.Contains("3 mirrors are open", text);
    }

    [Fact]
    public void SeveralRecordingsAreAllNamed()
    {
        var text = WorkInProgress.Describe(new[] { "Pixel 8", "Galaxy" }, 0);

        Assert.Contains("2 devices are still recording", text);
        Assert.Contains("Pixel 8, Galaxy", text);
    }

    /// <summary>
    /// Only a recording gets to interrupt. Losing a mirror costs seconds;
    /// blocking on that would train people to click through the dialog that
    /// matters.
    /// </summary>
    [Fact]
    public void OnlyARecordingIsTreatedAsUnrecoverable()
    {
        Assert.False(WorkInProgress.IsUnrecoverable(Array.Empty<string>()));
        Assert.True(WorkInProgress.IsUnrecoverable(new[] { "Pixel 8" }));
    }
}
