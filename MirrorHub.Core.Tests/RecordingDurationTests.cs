using MirrorHub.Core.Models;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// How long a recording ran, said in words.
/// </summary>
/// <remarks>
/// The awkward cases are all ones where the honest answer is not a number: a
/// recording whose length cannot be read, one paused twice where only some
/// segments can be read, and one so short that rounding would call it empty.
/// </remarks>
public class RecordingDurationTests
{
    // --- Wording ------------------------------------------------------------

    [Fact]
    public void ALengthIsNeverABareNumberOfSeconds()
    {
        // "94" says nothing at a glance.
        Assert.Equal("1:34", RecordingSegments.DescribeDuration(TimeSpan.FromSeconds(94)));
    }

    [Fact]
    public void SecondsAreAlwaysTwoDigits()
    {
        // "2:5" reads as two point five minutes.
        Assert.Equal("2:05", RecordingSegments.DescribeDuration(TimeSpan.FromSeconds(125)));
    }

    [Fact]
    public void AnHourLongRecordingGetsAnHoursField()
    {
        // Without it, 90 minutes reads as "90:00" — ninety minutes of what?
        Assert.Equal("1:30:00", RecordingSegments.DescribeDuration(TimeSpan.FromMinutes(90)));
        Assert.Equal("2:05:09", RecordingSegments.DescribeDuration(new TimeSpan(2, 5, 9)));
    }

    [Fact]
    public void AVeryShortRecordingIsNotCalledEmpty()
    {
        // One frame caught is not nothing, and "0:00" says it is.
        Assert.Equal("under a second", RecordingSegments.DescribeDuration(TimeSpan.FromMilliseconds(400)));
        Assert.Equal("under a second", RecordingSegments.DescribeDuration(TimeSpan.Zero));
    }

    [Fact]
    public void AnUnreadableLengthSaysSoRatherThanShowingZero()
    {
        // A recording cut short by a crash has no trailer and no duration.
        // Reporting 0:00 would claim it is empty when it is merely unfinished.
        Assert.Equal("Length unknown", RecordingSegments.DescribeDuration(null));
    }

    [Fact]
    public void APartlyReadableRecordingSaysTheTotalIsAFloor()
    {
        var text = RecordingSegments.DescribeDuration(TimeSpan.FromSeconds(90), unreadable: 1);

        Assert.Equal("1:30 or more", text);
    }

    // --- Summing segments ---------------------------------------------------

    [Fact]
    public void APausedRecordingsLengthIsTheSumOfItsSegments()
    {
        // The complaint the grouping was written to answer: "how long was
        // that" should not hand back three numbers to add up.
        var (total, unreadable) = RecordingSegments.SumDurations(
        [
            TimeSpan.FromSeconds(30),
            TimeSpan.FromSeconds(45),
            TimeSpan.FromSeconds(15),
        ]);

        Assert.Equal(TimeSpan.FromSeconds(90), total);
        Assert.Equal(0, unreadable);
        Assert.Equal("1:30", RecordingSegments.DescribeDuration(total, unreadable));
    }

    [Fact]
    public void OneUnreadableSegmentIsCountedRatherThanTreatedAsZero()
    {
        var (total, unreadable) = RecordingSegments.SumDurations(
        [
            TimeSpan.FromSeconds(30),
            null,
            TimeSpan.FromSeconds(15),
        ]);

        Assert.Equal(TimeSpan.FromSeconds(45), total);
        Assert.Equal(1, unreadable);

        // And the wording admits it rather than under-reporting silently.
        Assert.EndsWith("or more", RecordingSegments.DescribeDuration(total, unreadable));
    }

    [Fact]
    public void NothingReadableIsUnknownRatherThanZero()
    {
        var (total, unreadable) = RecordingSegments.SumDurations([null, null]);

        Assert.Null(total);
        Assert.Equal(2, unreadable);
        Assert.Equal("Length unknown", RecordingSegments.DescribeDuration(total, unreadable));
    }

    [Fact]
    public void NoSegmentsAtAllIsUnknown()
    {
        var (total, _) = RecordingSegments.SumDurations([]);

        Assert.Null(total);
    }

    [Fact]
    public void ARecordingOfExactlyZeroIsStillDistinctFromAnUnknownOne()
    {
        // A file that opened and recorded nothing is a fact; a file whose
        // length could not be read is an absence. They must not read alike.
        var (zero, _) = RecordingSegments.SumDurations([TimeSpan.Zero]);

        Assert.NotNull(zero);
        Assert.NotEqual(
            RecordingSegments.DescribeDuration(null),
            RecordingSegments.DescribeDuration(zero));
    }
}
