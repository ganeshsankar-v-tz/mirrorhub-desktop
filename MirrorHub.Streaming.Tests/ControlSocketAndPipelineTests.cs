using System.Buffers.Binary;
using System.Text;
using MirrorHub.Core.Scrcpy;
using MirrorHub.Streaming.Control;
using MirrorHub.Streaming.Frames;
using MirrorHub.Streaming.Protocol;
using MirrorHub.Streaming.Server;
using Xunit;

namespace MirrorHub.Streaming.Tests;

/// <summary>
/// Byte-layout tests for the control channel, against the real
/// <see cref="ControlSocket"/>.
///
/// These assert exact offsets because the server parses with a fixed-width
/// reader and no message framing: one wrong width does not produce an error,
/// it shifts every following message by that many bytes. The failure mode is a
/// tap landing somewhere else five minutes later, which is why the layouts are
/// pinned here rather than trusted to a phone.
/// </summary>
public class ControlSocketTests
{
    private static (ControlSocket Socket, MemoryStream Sink) NewSocket()
    {
        var sink = new MemoryStream();
        return (new ControlSocket(sink), sink);
    }

    [Fact]
    public async Task TouchEventMatchesTheServerReaderLayout()
    {
        var (socket, sink) = NewSocket();

        await socket.SendTouchEventAsync(
            ScrcpyProtocol.MotionActionDown,
            x: 540, y: 1200,
            screenWidth: 1080, screenHeight: 2400,
            pressure: 1.0f, pointerId: 42);

        var bytes = sink.ToArray();

        Assert.Equal(32, bytes.Length);
        Assert.Equal(ScrcpyProtocol.ControlInjectTouchEvent, bytes[0]);
        Assert.Equal(ScrcpyProtocol.MotionActionDown, bytes[1]);
        Assert.Equal(42L, BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(2, 8)));
        Assert.Equal(540, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(10, 4)));
        Assert.Equal(1200, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(14, 4)));
        Assert.Equal(1080, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(18, 2)));
        Assert.Equal(2400, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(20, 2)));
        Assert.Equal(0xFFFF, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(22, 2)));
        Assert.Equal(ScrcpyProtocol.ButtonPrimary, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(24, 4)));
        Assert.Equal(ScrcpyProtocol.ButtonPrimary, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(28, 4)));
    }

    [Fact]
    public async Task TouchReleaseReportsNoButtonStillHeld()
    {
        var (socket, sink) = NewSocket();

        await socket.SendTouchEventAsync(
            ScrcpyProtocol.MotionActionUp,
            x: 10, y: 20, screenWidth: 1080, screenHeight: 2400);

        var bytes = sink.ToArray();

        // actionButton still names the button that was released...
        Assert.Equal(ScrcpyProtocol.ButtonPrimary, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(24, 4)));
        // ...but nothing is still down. Reporting primary here strands the
        // device mid-drag: it never sees the finger leave the screen.
        Assert.Equal(ScrcpyProtocol.ButtonNone, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(28, 4)));
    }

    [Fact]
    public async Task ScrollIsTwentyOneBytesWithSixteenBitFixedPointDeltas()
    {
        var (socket, sink) = NewSocket();

        await socket.SendScrollAsync(
            x: 100, y: 200, screenWidth: 1080, screenHeight: 2400,
            hScroll: 0f, vScroll: 16f);

        var bytes = sink.ToArray();

        // 21, not 25. scrcpy 2.x sent 32-bit fixed point here; 4.x sends 16-bit
        // over a ±16 range, so the old encoding is both too wide and too large.
        Assert.Equal(21, bytes.Length);
        Assert.Equal(ScrcpyProtocol.ControlInjectScrollEvent, bytes[0]);
        Assert.Equal(100, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(1, 4)));
        Assert.Equal(200, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(5, 4)));
        Assert.Equal(1080, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(9, 2)));
        Assert.Equal(2400, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(11, 2)));
        Assert.Equal(0, BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(13, 2)));
        // Full-scale vertical scroll saturates at i16 max, which the server
        // decodes back to 1.0 and then multiplies by 16.
        Assert.Equal(0x7FFF, BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(15, 2)));
        Assert.Equal(ScrcpyProtocol.ButtonNone, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(17, 4)));
    }

    [Fact]
    public async Task KeyCodeMatchesTheServerReaderLayout()
    {
        var (socket, sink) = NewSocket();

        await socket.SendKeyCodeAsync(keyCode: 4, action: ScrcpyProtocol.KeyActionDown, repeat: 0, metaState: 0);

        var bytes = sink.ToArray();

        Assert.Equal(14, bytes.Length);
        Assert.Equal(ScrcpyProtocol.ControlInjectKeyCode, bytes[0]);
        Assert.Equal(ScrcpyProtocol.KeyActionDown, bytes[1]);
        Assert.Equal(4, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(2, 4)));
        Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(6, 4)));
        Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(10, 4)));
    }

    [Fact]
    public async Task InjectTextIsLengthPrefixedUtf8()
    {
        var (socket, sink) = NewSocket();

        await socket.SendTextAsync("héllo");

        var bytes = sink.ToArray();
        var expected = Encoding.UTF8.GetBytes("héllo");

        Assert.Equal(ScrcpyProtocol.ControlInjectText, bytes[0]);
        Assert.Equal(expected.Length, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(1, 4)));
        Assert.Equal(expected, bytes.AsSpan(5).ToArray());
    }

    [Fact]
    public async Task LongTextIsSplitIntoServerSizedMessages()
    {
        var (socket, sink) = NewSocket();
        var text = new string('a', ScrcpyProtocol.InjectTextMaxLength + 50);

        await socket.SendTextAsync(text);

        var bytes = sink.ToArray();

        // Two messages, not one oversized one: the server refuses anything
        // longer than InjectTextMaxLength and the socket desynchronises.
        var firstLength = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(1, 4));
        Assert.Equal(ScrcpyProtocol.InjectTextMaxLength, firstLength);

        var secondOffset = 5 + firstLength;
        Assert.Equal(ScrcpyProtocol.ControlInjectText, bytes[secondOffset]);
        Assert.Equal(50, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(secondOffset + 1, 4)));
        Assert.Equal(5 + firstLength + 5 + 50, bytes.Length);
    }

    [Fact]
    public void TextChunkingNeverSplitsASurrogatePair()
    {
        // Each emoji is 4 UTF-8 bytes. A limit that does not divide evenly
        // forces a boundary inside what would be a surrogate pair in UTF-16.
        var text = string.Concat(Enumerable.Repeat("😀", 10));

        var chunks = ControlSocket.ChunkUtf8(text, 10);

        Assert.All(chunks, c => Assert.True(c.Length <= 10));
        // Round-tripping proves no code point was cut in half.
        Assert.Equal(text, string.Concat(chunks.Select(Encoding.UTF8.GetString)));
    }

    [Fact]
    public async Task SetDisplayPowerSendsABooleanNotAPowerMode()
    {
        var (socket, sink) = NewSocket();

        await socket.SetDisplayPowerAsync(false);

        var bytes = sink.ToArray();

        Assert.Equal(2, bytes.Length);
        Assert.Equal(ScrcpyProtocol.ControlSetDisplayPower, bytes[0]);
        // scrcpy 2.x took an Android screen-power-mode enum here, where
        // "normal" was 2. In 4.x this is a bool, so a 2 would read as "on".
        Assert.Equal(0, bytes[1]);

        sink.SetLength(0);
        await socket.SetDisplayPowerAsync(true);
        Assert.Equal(1, sink.ToArray()[1]);
    }

    [Fact]
    public async Task SetClipboardIsLengthPrefixedAndCarriesAnAckSequence()
    {
        var (socket, sink) = NewSocket();

        var sequence = await socket.SetClipboardAsync("copied", paste: true);

        var bytes = sink.ToArray();
        var expected = Encoding.UTF8.GetBytes("copied");

        Assert.NotEqual(ScrcpyProtocol.SequenceInvalid, sequence);
        Assert.Equal(ScrcpyProtocol.ControlSetClipboard, bytes[0]);
        Assert.Equal(sequence, BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(1, 8)));
        Assert.Equal(1, bytes[9]);
        Assert.Equal(expected.Length, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(10, 4)));
        Assert.Equal(expected, bytes.AsSpan(14).ToArray());
    }

    [Fact]
    public async Task UnacknowledgedClipboardWritesUseTheReservedSequence()
    {
        var (socket, sink) = NewSocket();

        var sequence = await socket.SetClipboardAsync("x", acknowledge: false);

        Assert.Equal(ScrcpyProtocol.SequenceInvalid, sequence);
        Assert.Equal(
            ScrcpyProtocol.SequenceInvalid,
            BinaryPrimitives.ReadUInt64BigEndian(sink.ToArray().AsSpan(1, 8)));
    }

    [Fact]
    public async Task ReceiveLoopSurfacesClipboardAndAcknowledgements()
    {
        var payload = Encoding.UTF8.GetBytes("from device");
        var incoming = new MemoryStream();

        incoming.WriteByte(ScrcpyProtocol.DeviceMessageClipboard);
        var lengthBytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lengthBytes, payload.Length);
        incoming.Write(lengthBytes);
        incoming.Write(payload);

        incoming.WriteByte(ScrcpyProtocol.DeviceMessageAckClipboard);
        var sequenceBytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(sequenceBytes, 7);
        incoming.Write(sequenceBytes);

        incoming.Position = 0;

        using var socket = new ControlSocket(incoming);
        string? clipboard = null;
        ulong? acked = null;
        socket.ClipboardReceived += text => clipboard = text;
        socket.ClipboardAcknowledged += seq => acked = seq;

        await socket.ReceiveLoopAsync();

        Assert.Equal("from device", clipboard);
        Assert.Equal(7UL, acked);
    }

    [Fact]
    public async Task EmptyMessagesAreASingleTypeByte()
    {
        var (socket, sink) = NewSocket();

        await socket.RotateDeviceAsync();
        await socket.ResetVideoAsync();
        await socket.ExpandNotificationPanelAsync();
        await socket.ExpandSettingsPanelAsync();
        await socket.CollapsePanelsAsync();

        Assert.Equal(
            new[]
            {
                ScrcpyProtocol.ControlRotateDevice,
                ScrcpyProtocol.ControlResetVideo,
                ScrcpyProtocol.ControlExpandNotificationPanel,
                ScrcpyProtocol.ControlExpandSettingsPanel,
                ScrcpyProtocol.ControlCollapsePanels,
            },
            sink.ToArray());
    }
}

public class FramePipelineTests
{
    private static DecodedFrame Frame(long pts)
        => new(2, 2, 8, FramePixelFormat.Bgra32, new byte[16], pts);

    [Fact]
    public void OldFramesAreDroppedRatherThanQueued()
    {
        // pumpEvents: false keeps the pump thread out of it, so the drop
        // accounting is the only thing under test.
        using var pipeline = new FramePipeline(maxCapacity: 1, pumpEvents: false);

        pipeline.Enqueue(Frame(100));
        pipeline.Enqueue(Frame(200));
        pipeline.Enqueue(Frame(300));

        Assert.Equal(3, pipeline.TotalReceived);
        Assert.Equal(2, pipeline.TotalDropped);

        Assert.True(pipeline.TryGetLatestFrame(out var latest));
        Assert.Equal(300, latest!.Pts);
        Assert.Equal(1, pipeline.TotalRendered);

        Assert.False(pipeline.TryGetLatestFrame(out _));
    }

    [Fact]
    public void CapacityIsHonouredRatherThanForcedToOne()
    {
        using var pipeline = new FramePipeline(maxCapacity: 3, pumpEvents: false);

        pipeline.Enqueue(Frame(1));
        pipeline.Enqueue(Frame(2));
        pipeline.Enqueue(Frame(3));

        Assert.Equal(3, pipeline.Capacity);
        Assert.Equal(0, pipeline.TotalDropped);
    }

    [Fact]
    public async Task ASlowConsumerDoesNotBlockTheProducer()
    {
        // The whole reason the pipeline exists: the demux thread calls Enqueue
        // straight off the socket read, so if a slow renderer could block it
        // the device-side encoder backs up and the mirror drifts behind.
        using var pipeline = new FramePipeline(maxCapacity: 1);
        using var consumerEntered = new SemaphoreSlim(0);
        using var releaseConsumer = new ManualResetEventSlim(false);

        pipeline.FrameAvailable += _ =>
        {
            consumerEntered.Release();
            releaseConsumer.Wait(TimeSpan.FromSeconds(5));
        };

        pipeline.Enqueue(Frame(1));
        Assert.True(await consumerEntered.WaitAsync(TimeSpan.FromSeconds(5)));

        // The consumer is now parked inside its handler. Enqueue must still
        // return promptly.
        var producer = Task.Run(() =>
        {
            for (var i = 0; i < 100; i++) pipeline.Enqueue(Frame(i));
        });

        var finished = await Task.WhenAny(producer, Task.Delay(TimeSpan.FromSeconds(5)));
        releaseConsumer.Set();

        Assert.True(ReferenceEquals(finished, producer), "Enqueue blocked behind a slow consumer");
        await producer;
    }
}

public class ScrcpyServerDeployerTests
{
    [Fact]
    public void CommandLineCarriesTheOptionsTheServerUnderstands()
    {
        var options = new ScrcpyOptions
        {
            MaxSize = "1080",
            VideoBitRate = "8M",
            VideoCodec = "h264",
            NoAudio = true,
            StayAwake = true,
        };

        var cmdLine = ScrcpyServerDeployer.BuildServerCommandLine("testscid", options);

        Assert.StartsWith(ScrcpyProtocol.ServerVersion, cmdLine);
        Assert.Contains("scid=testscid", cmdLine);
        Assert.Contains("tunnel_forward=true", cmdLine);
        Assert.Contains("video=true", cmdLine);
        Assert.Contains("control=true", cmdLine);
        Assert.Contains("max_size=1080", cmdLine);
        Assert.Contains("video_codec=h264", cmdLine);
        Assert.Contains("audio=false", cmdLine);
        Assert.Contains("stay_awake=true", cmdLine);
    }

    [Fact]
    public void StreamMetadataUsesTheCurrentOptionName()
    {
        var cmdLine = ScrcpyServerDeployer.BuildServerCommandLine("abc", null);

        // send_codec_meta was the scrcpy 2.x/3.x spelling. The 4.x server logs
        // "Unknown server option" and carries on with its default, so the wrong
        // name is invisible until the default changes underneath us.
        Assert.Contains("send_stream_meta=true", cmdLine);
        Assert.DoesNotContain("send_codec_meta", cmdLine);
    }

    [Fact]
    public void ViewOnlyIsEnforcedOnTheServerNotJustInTheUi()
    {
        var cmdLine = ScrcpyServerDeployer.BuildServerCommandLine(
            "abc", new ScrcpyOptions { NoControl = true });

        // NoControl can come from an administrator cap, so it has to reach the
        // device: a client-side-only restriction is not a security control.
        Assert.Contains("control=false", cmdLine);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AudioIsNeverRequested(bool userWantsAudio)
    {
        // Not a preference — a handshake requirement. Every enabled stream is a
        // socket the client must connect, and the server accepts video, then
        // audio, then control before sending anything. Requesting audio without
        // connecting an audio socket means the control socket is accepted as
        // the audio one and the session hangs with no error on either side.
        // This must stay false until an audio demuxer exists.
        var cmdLine = ScrcpyServerDeployer.BuildServerCommandLine(
            "abc", new ScrcpyOptions { NoAudio = !userWantsAudio });

        Assert.Contains("audio=false", cmdLine);
        Assert.DoesNotContain("audio=true", cmdLine);
        Assert.False(ScrcpyServerDeployer.AudioForwardingSupported);
    }

    [Fact]
    public void TheDefaultCommandLineAlsoDisablesAudio()
    {
        Assert.Contains("audio=false", ScrcpyServerDeployer.BuildServerCommandLine("abc", null));
    }

    [Fact]
    public void ClipboardAutosyncOptOutReachesTheServer()
    {
        var cmdLine = ScrcpyServerDeployer.BuildServerCommandLine(
            "abc", new ScrcpyOptions { NoClipboardAutosync = true });

        Assert.Contains("clipboard_autosync=false", cmdLine);
    }

    [Fact]
    public void TurnScreenOffIsNotSentAsAServerOption()
    {
        var cmdLine = ScrcpyServerDeployer.BuildServerCommandLine(
            "abc", new ScrcpyOptions { TurnScreenOff = true });

        // There is no server option for it; scrcpy does it over the control
        // socket after connecting. power_off_on_close is a different feature
        // (what happens to the screen when the session *ends*) and mapping
        // onto it left the screen on and then blanked it at the wrong moment.
        Assert.DoesNotContain("power_off_on_close", cmdLine);
        Assert.DoesNotContain("turn_screen_off", cmdLine);
    }

    [Theory]
    [InlineData("8M", "8000000")]
    [InlineData("2000K", "2000000")]
    [InlineData("4000000", "4000000")]
    public void BitRateSuffixesAreExpandedForTheServer(string setting, string expected)
    {
        // Settings store the scrcpy CLI spelling; the server wants a bit count
        // and fails to parse the suffix.
        Assert.Equal(expected, ScrcpyServerDeployer.NormaliseBitRate(setting));
    }
}
