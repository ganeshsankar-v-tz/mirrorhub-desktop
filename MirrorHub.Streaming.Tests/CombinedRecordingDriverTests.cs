using MirrorHub.Streaming.Frames;
using MirrorHub.Streaming.Recording;
using Xunit;

namespace MirrorHub.Streaming.Tests;

/// <summary>
/// What a combined recording does while the bench changes underneath it.
/// </summary>
/// <remarks>
/// The interesting cases are all about change — a device unplugged mid-take, a
/// phone rotated, a screen that has gone still — and none of them can move the
/// file, whose dimensions were fixed when the header was written. What happens
/// instead is a decision, so it is pinned down here rather than discovered
/// later in a recording somebody needed.
/// </remarks>
public class CombinedRecordingDriverTests
{
    /// <summary>Records what it was asked to write, without an encoder.</summary>
    private sealed class FakeSink : ICombinedSink
    {
        public readonly List<(long Timestamp, byte[] Canvas, int Stride)> Writes = new();

        public int Width { get; private set; }
        public int Height { get; private set; }
        public int FrameRate { get; private set; }
        public bool Started { get; private set; }
        public bool Stopped { get; private set; }
        public bool Disposed { get; private set; }

        public bool RefuseToStart { get; set; }
        public string? Problem { get; set; }

        public bool Start(int width, int height, int frameRate)
        {
            if (RefuseToStart)
            {
                Problem = "no encoder in this build";
                return false;
            }

            Width = width;
            Height = height;
            FrameRate = frameRate;
            Started = true;
            return true;
        }

        public bool Write(ReadOnlySpan<byte> canvas, int stride, long timestamp)
        {
            Writes.Add((timestamp, canvas.ToArray(), stride));
            return true;
        }

        public void Stop() => Stopped = true;
        public void Dispose() => Disposed = true;
    }

    private static DecodedFrame Frame(int width, int height, byte marker)
    {
        var data = new byte[width * height * 4];

        for (var i = 0; i < data.Length; i += 4)
        {
            data[i] = marker;
            data[i + 3] = 0xFF;
        }

        return new DecodedFrame(width, height, width * 4, FramePixelFormat.Bgra32, data, 0);
    }

    private static RecordingSource Source(byte marker, int width = 1080, int height = 2400)
        => new(width, height, Frame(width / 4, height / 4, marker));

    private static RecordingSource Silent(int width = 1080, int height = 2400)
        => new(width, height, null);

    private static byte MarkerAt(FakeSink sink, int write, TilePlacement tile)
    {
        var (_, canvas, stride) = sink.Writes[write];
        var x = tile.X + tile.Width / 2;
        var y = tile.Y + tile.Height / 2;

        return canvas[y * stride + x * 4];
    }

    // --- Starting -----------------------------------------------------------

    [Fact]
    public void ThePictureIsPlannedFromTheDevicesPresentWhenItStarts()
    {
        var sink = new FakeSink();
        using var driver = new CombinedRecordingDriver(sink);

        Assert.True(driver.Start([Source(0xAA), Source(0xBB)]));

        Assert.True(sink.Started);
        Assert.Equal(sink.Width, driver.Layout.Width);
        Assert.Equal(sink.Height, driver.Layout.Height);
        Assert.Equal(2, driver.Layout.Tiles.Count);
    }

    [Fact]
    public void WithNothingDecodedYetItRefusesRatherThanOpeningAnEmptyFile()
    {
        var sink = new FakeSink();
        using var driver = new CombinedRecordingDriver(sink);

        Assert.False(driver.Start([new RecordingSource(0, 0, null)]));
        Assert.Contains("no device", driver.Problem, StringComparison.OrdinalIgnoreCase);
        Assert.False(sink.Started);
    }

    [Fact]
    public void ASinkThatRefusesIsReportedWithItsOwnReason()
    {
        // Which on most builds is "there is no H.264 encoder", and the user is
        // owed that rather than a generic failure.
        var sink = new FakeSink { RefuseToStart = true };
        using var driver = new CombinedRecordingDriver(sink);

        Assert.False(driver.Start([Source(0xAA)]));
        Assert.Equal("no encoder in this build", driver.Problem);
        Assert.False(driver.IsRecording);
    }

    [Fact]
    public void StartingTwiceDoesNotOpenASecondFile()
    {
        var sink = new FakeSink();
        using var driver = new CombinedRecordingDriver(sink);

        driver.Start([Source(0xAA)]);
        var width = driver.Layout.Width;

        driver.Start([Source(0xAA), Source(0xBB)]);

        Assert.Equal(width, driver.Layout.Width);
    }

    // --- Ticking ------------------------------------------------------------

    [Fact]
    public void EachTickWritesOneComposition()
    {
        var sink = new FakeSink();
        using var driver = new CombinedRecordingDriver(sink);
        driver.Start([Source(0xAA), Source(0xBB)]);

        for (var i = 0; i < 5; i++) driver.Tick([Source(0xAA), Source(0xBB)], i * 33);

        Assert.Equal(5, sink.Writes.Count);
        Assert.Equal(5, driver.Ticks);
        Assert.Equal([0, 33, 66, 99, 132], sink.Writes.Select(w => w.Timestamp));
    }

    [Fact]
    public void EachDevicePictureLandsInItsOwnPlace()
    {
        var sink = new FakeSink();
        using var driver = new CombinedRecordingDriver(sink);
        driver.Start([Source(0xAA), Source(0xBB)]);

        driver.Tick([Source(0xAA), Source(0xBB)], 0);

        Assert.Equal(0xAA, MarkerAt(sink, 0, driver.Layout.Tiles[0]));
        Assert.Equal(0xBB, MarkerAt(sink, 0, driver.Layout.Tiles[1]));
    }

    [Fact]
    public void TickingBeforeStartingWritesNothing()
    {
        var sink = new FakeSink();
        using var driver = new CombinedRecordingDriver(sink);

        Assert.False(driver.Tick([Source(0xAA)], 0));
        Assert.Empty(sink.Writes);
    }

    // --- A screen that has gone still ---------------------------------------

    [Fact]
    public void ADeviceWithNoNewFrameKeepsTheLastOneRatherThanGoingBlack()
    {
        // Android's encoder stops producing frames when nothing on screen
        // changes. Blanking on a missing frame would make every idle device
        // flicker, which is most of a bench most of the time.
        var sink = new FakeSink();
        using var driver = new CombinedRecordingDriver(sink);
        driver.Start([Source(0xAA), Source(0xBB)]);

        driver.Tick([Source(0xAA), Source(0xBB)], 0);
        driver.Tick([Silent(), Silent()], 33);

        Assert.Equal(0xAA, MarkerAt(sink, 1, driver.Layout.Tiles[0]));
        Assert.Equal(0xBB, MarkerAt(sink, 1, driver.Layout.Tiles[1]));
    }

    [Fact]
    public void ATickWhereNothingChangedIsStillWrittenAndCounted()
    {
        // The file has a fixed frame rate. Skipping a write would make the
        // recording shorter than the thing it recorded.
        var sink = new FakeSink();
        using var driver = new CombinedRecordingDriver(sink);
        driver.Start([Source(0xAA)]);

        driver.Tick([Silent()], 0);
        driver.Tick([Silent()], 33);

        Assert.Equal(2, sink.Writes.Count);
        Assert.Equal(2, driver.EmptyTicks);
    }

    // --- The bench changing -------------------------------------------------

    [Fact]
    public void ADeviceUnpluggedMidRecordingGoesBlackInItsOwnPlace()
    {
        // Not removed, because the picture cannot reflow — and not left
        // showing its last frame either, which would be a lie about a device
        // that is no longer there.
        var sink = new FakeSink();
        using var driver = new CombinedRecordingDriver(sink);
        driver.Start([Source(0xAA), Source(0xBB)]);

        driver.Tick([Source(0xAA), Source(0xBB)], 0);
        driver.Tick([Source(0xAA)], 33);                    // the second one is gone

        Assert.Equal(0xAA, MarkerAt(sink, 1, driver.Layout.Tiles[0]));
        Assert.NotEqual(0xBB, MarkerAt(sink, 1, driver.Layout.Tiles[1]));
    }

    [Fact]
    public void ADeviceArrivingMidRecordingIsNotAddedToThePicture()
    {
        // Replanning would need a new file. A "record everything" that split
        // into four files whenever someone picked a handset up would be worse
        // than one that held still.
        var sink = new FakeSink();
        using var driver = new CombinedRecordingDriver(sink);
        driver.Start([Source(0xAA)]);

        var before = driver.Layout;
        driver.Tick([Source(0xAA), Source(0xBB)], 0);

        Assert.Equal(before.Width, driver.Layout.Width);
        Assert.Single(driver.Layout.Tiles);
        Assert.Equal(before.Width * 4, sink.Writes[0].Stride);
    }

    [Fact]
    public void ARotatedDeviceKeepsItsPlaceRatherThanResizingTheFile()
    {
        // The file's dimensions were fixed when the header was written. The
        // rotated frame is letterboxed into the place it already had.
        var sink = new FakeSink();
        using var driver = new CombinedRecordingDriver(sink);
        driver.Start([Source(0xAA)]);

        var before = (driver.Layout.Width, driver.Layout.Height);

        driver.Tick([new RecordingSource(2400, 1080, Frame(600, 270, 0xCC))], 0);

        Assert.Equal(before, (driver.Layout.Width, driver.Layout.Height));
        Assert.Equal(0xCC, MarkerAt(sink, 0, driver.Layout.Tiles[0]));
    }

    [Fact]
    public void EveryTileKeepsItsOwnDeviceWhenTheListGrows()
    {
        // The failure worth guarding: one phone's picture under another
        // phone's name.
        var sink = new FakeSink();
        using var driver = new CombinedRecordingDriver(sink);
        driver.Start([Source(0xAA), Source(0xBB)]);

        driver.Tick([Source(0xAA), Source(0xBB), Source(0xCC)], 0);

        Assert.Equal(0xAA, MarkerAt(sink, 0, driver.Layout.Tiles[0]));
        Assert.Equal(0xBB, MarkerAt(sink, 0, driver.Layout.Tiles[1]));
    }

    // --- Finishing ----------------------------------------------------------

    [Fact]
    public void StoppingFinishesTheFileOnce()
    {
        var sink = new FakeSink();
        var driver = new CombinedRecordingDriver(sink);
        driver.Start([Source(0xAA)]);

        driver.Stop();
        Assert.True(sink.Stopped);
        Assert.False(driver.IsRecording);

        driver.Tick([Source(0xAA)], 100);
        Assert.Empty(sink.Writes);
    }

    [Fact]
    public void DisposingFinishesAnUnstoppedRecording()
    {
        // Closing the window mid-recording must not leave a file with no
        // index, which holds every byte of video and opens in nothing.
        var sink = new FakeSink();

        using (var driver = new CombinedRecordingDriver(sink))
        {
            driver.Start([Source(0xAA)]);
            driver.Tick([Source(0xAA)], 0);
        }

        Assert.True(sink.Stopped);
        Assert.True(sink.Disposed);
    }

    [Fact]
    public void DisposingTwiceIsSafe()
    {
        var sink = new FakeSink();
        var driver = new CombinedRecordingDriver(sink);
        driver.Start([Source(0xAA)]);

        driver.Dispose();
        driver.Dispose();
    }
}
