using System.Buffers.Binary;
using System.Text;
using MirrorHub.Streaming.Protocol;

namespace MirrorHub.Streaming.Control;

/// <summary>
/// The client half of the scrcpy 4.1 control channel: input and device
/// commands out, clipboard and acknowledgements back.
///
/// Takes a <see cref="Stream"/> rather than a <c>NetworkStream</c> on purpose.
/// Every method here is a byte layout the server parses with a fixed-width
/// reader, and one wrong offset desynchronises the socket for every message
/// after it — which shows up as unrelated input going to the wrong place
/// rather than as an error. A plain Stream means those layouts can be asserted
/// against a MemoryStream in a unit test instead of against a phone.
/// </summary>
public sealed class ControlSocket : IDisposable
{
    private readonly Stream _stream;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private long _clipboardSequence;
    private bool _disposed;

    /// <summary>Device clipboard contents, in response to a GET_CLIPBOARD or a device-side copy.</summary>
    public event Action<string>? ClipboardReceived;

    /// <summary>The device confirming a SET_CLIPBOARD with the sequence we sent.</summary>
    public event Action<ulong>? ClipboardAcknowledged;

    public ControlSocket(Stream stream)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
    }

    // --- Input --------------------------------------------------------------

    /// <summary>
    /// INJECT_TOUCH_EVENT. 32 bytes: action, pointer id, position, the screen
    /// size that position was measured against, pressure, and the button state.
    /// </summary>
    /// <remarks>
    /// The screen size is part of the message because the device may have
    /// rotated between our render and this event reaching it; the server
    /// discards events whose stated size no longer matches rather than
    /// injecting a tap at the wrong place.
    /// </remarks>
    public Task SendTouchEventAsync(
        byte action,
        int x,
        int y,
        int screenWidth,
        int screenHeight,
        float pressure = 1.0f,
        long pointerId = 0,
        CancellationToken ct = default)
    {
        var buffer = new byte[32];
        buffer[0] = ScrcpyProtocol.ControlInjectTouchEvent;
        buffer[1] = action;
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(2, 8), pointerId);
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(10, 4), x);
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(14, 4), y);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(18, 2), (ushort)screenWidth);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(20, 2), (ushort)screenHeight);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(22, 2), ToU16FixedPoint(pressure));

        // An UP carries the button that was released in actionButton but must
        // report no buttons still held. Reporting primary-still-down on release
        // leaves the device believing a finger is on the screen, which strands
        // it mid-drag.
        var stillDown = action == ScrcpyProtocol.MotionActionUp
                     || action == ScrcpyProtocol.MotionActionCancel
            ? ScrcpyProtocol.ButtonNone
            : ScrcpyProtocol.ButtonPrimary;

        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(24, 4), ScrcpyProtocol.ButtonPrimary);
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(28, 4), stillDown);

        return SendBytesAsync(buffer, ct);
    }

    /// <summary>
    /// INJECT_SCROLL_EVENT. 21 bytes. Scroll amounts are in units of "one
    /// notch" and travel as signed 16-bit fixed point over the range ±16 —
    /// scrcpy 2.x sent them as plain 32-bit fixed point, which is both a
    /// different width and a different scale.
    /// </summary>
    public Task SendScrollAsync(
        int x,
        int y,
        int screenWidth,
        int screenHeight,
        float hScroll,
        float vScroll,
        int buttons = ScrcpyProtocol.ButtonNone,
        CancellationToken ct = default)
    {
        var buffer = new byte[21];
        buffer[0] = ScrcpyProtocol.ControlInjectScrollEvent;
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(1, 4), x);
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(5, 4), y);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(9, 2), (ushort)screenWidth);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(11, 2), (ushort)screenHeight);
        BinaryPrimitives.WriteInt16BigEndian(buffer.AsSpan(13, 2), ToI16FixedPoint(hScroll / 16f));
        BinaryPrimitives.WriteInt16BigEndian(buffer.AsSpan(15, 2), ToI16FixedPoint(vScroll / 16f));
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(17, 4), buttons);

        return SendBytesAsync(buffer, ct);
    }

    /// <summary>INJECT_KEYCODE. 14 bytes.</summary>
    public Task SendKeyCodeAsync(
        int keyCode,
        byte action = ScrcpyProtocol.KeyActionDown,
        int repeat = 0,
        int metaState = 0,
        CancellationToken ct = default)
    {
        var buffer = new byte[14];
        buffer[0] = ScrcpyProtocol.ControlInjectKeyCode;
        buffer[1] = action;
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(2, 4), keyCode);
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(6, 4), repeat);
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(10, 4), metaState);

        return SendBytesAsync(buffer, ct);
    }

    public async Task SendKeyClickAsync(int keyCode, int metaState = 0, CancellationToken ct = default)
    {
        await SendKeyCodeAsync(keyCode, ScrcpyProtocol.KeyActionDown, metaState: metaState, ct: ct);
        await SendKeyCodeAsync(keyCode, ScrcpyProtocol.KeyActionUp, metaState: metaState, ct: ct);
    }

    /// <summary>
    /// INJECT_TEXT. Chunked at <see cref="ScrcpyProtocol.InjectTextMaxLength"/>
    /// UTF-8 bytes, on a code-point boundary — the server rejects an
    /// over-length message, and splitting mid-sequence would inject mojibake.
    /// </summary>
    public async Task SendTextAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(text)) return;

        foreach (var chunk in ChunkUtf8(text, ScrcpyProtocol.InjectTextMaxLength))
        {
            var buffer = new byte[5 + chunk.Length];
            buffer[0] = ScrcpyProtocol.ControlInjectText;
            BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(1, 4), chunk.Length);
            chunk.CopyTo(buffer.AsSpan(5));
            await SendBytesAsync(buffer, ct);
        }
    }

    /// <summary>
    /// BACK_OR_SCREEN_ON. Back when the screen is on, wake when it is off —
    /// the device decides, which is why this is its own message and not a
    /// KEYCODE_BACK.
    /// </summary>
    public Task SendBackOrScreenOnAsync(byte action = ScrcpyProtocol.KeyActionDown, CancellationToken ct = default)
        => SendBytesAsync(new[] { ScrcpyProtocol.ControlBackOrScreenOn, action }, ct);

    // --- Clipboard ----------------------------------------------------------

    /// <summary>
    /// GET_CLIPBOARD. The answer comes back asynchronously on
    /// <see cref="ClipboardReceived"/>, so <see cref="ReceiveLoopAsync"/> has
    /// to be running for this to produce anything.
    /// </summary>
    public Task GetClipboardAsync(byte copyKey = ScrcpyProtocol.CopyKeyNone, CancellationToken ct = default)
        => SendBytesAsync(new[] { ScrcpyProtocol.ControlGetClipboard, copyKey }, ct);

    /// <summary>
    /// SET_CLIPBOARD. Returns the sequence number the device will echo on
    /// <see cref="ClipboardAcknowledged"/>, or
    /// <see cref="ScrcpyProtocol.SequenceInvalid"/> when no acknowledgement was
    /// requested.
    /// </summary>
    public async Task<ulong> SetClipboardAsync(
        string text,
        bool paste = false,
        bool acknowledge = true,
        CancellationToken ct = default)
    {
        var textBytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
        if (textBytes.Length > ScrcpyProtocol.ClipboardTextMaxLength)
            throw new ArgumentException(
                $"Clipboard text is {textBytes.Length} bytes, over the {ScrcpyProtocol.ClipboardTextMaxLength}-byte limit.",
                nameof(text));

        // Sequence 0 is reserved as "do not acknowledge", so the counter starts
        // at 1 and the increment has to skip a wrap back onto 0.
        var sequence = ScrcpyProtocol.SequenceInvalid;
        if (acknowledge)
        {
            do
            {
                sequence = unchecked((ulong)Interlocked.Increment(ref _clipboardSequence));
            }
            while (sequence == ScrcpyProtocol.SequenceInvalid);
        }

        var buffer = new byte[14 + textBytes.Length];
        buffer[0] = ScrcpyProtocol.ControlSetClipboard;
        BinaryPrimitives.WriteUInt64BigEndian(buffer.AsSpan(1, 8), sequence);
        buffer[9] = (byte)(paste ? 1 : 0);
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(10, 4), textBytes.Length);
        textBytes.CopyTo(buffer.AsSpan(14));

        await SendBytesAsync(buffer, ct);
        return sequence;
    }

    // --- Device commands ----------------------------------------------------

    /// <summary>
    /// SET_DISPLAY_POWER. A boolean in 4.x — earlier versions sent an Android
    /// screen-power-mode enum (0 off / 2 normal) in the same position, so the
    /// old encoding puts a 2 where the server now expects a bool.
    /// </summary>
    public Task SetDisplayPowerAsync(bool on, CancellationToken ct = default)
        => SendBytesAsync(new[] { ScrcpyProtocol.ControlSetDisplayPower, (byte)(on ? 1 : 0) }, ct);

    public Task RotateDeviceAsync(CancellationToken ct = default)
        => SendBytesAsync(new[] { ScrcpyProtocol.ControlRotateDevice }, ct);

    /// <summary>
    /// RESET_VIDEO. Asks the encoder to restart, which makes it emit a fresh
    /// config packet and key frame. The recovery path for a decoder that has
    /// lost sync.
    /// </summary>
    public Task ResetVideoAsync(CancellationToken ct = default)
        => SendBytesAsync(new[] { ScrcpyProtocol.ControlResetVideo }, ct);

    public Task ExpandNotificationPanelAsync(CancellationToken ct = default)
        => SendBytesAsync(new[] { ScrcpyProtocol.ControlExpandNotificationPanel }, ct);

    public Task ExpandSettingsPanelAsync(CancellationToken ct = default)
        => SendBytesAsync(new[] { ScrcpyProtocol.ControlExpandSettingsPanel }, ct);

    public Task CollapsePanelsAsync(CancellationToken ct = default)
        => SendBytesAsync(new[] { ScrcpyProtocol.ControlCollapsePanels }, ct);

    // --- Device → client ----------------------------------------------------

    /// <summary>
    /// Drains device messages until the stream ends or cancellation. Without
    /// this running the socket's receive buffer eventually fills and the
    /// device blocks writing to it, which stalls the whole control channel.
    /// </summary>
    public async Task ReceiveLoopAsync(CancellationToken ct = default)
    {
        var header = new byte[1];

        while (!ct.IsCancellationRequested && !_disposed)
        {
            try
            {
                if (!await ReadExactAsync(header, ct)) return;

                switch (header[0])
                {
                    case ScrcpyProtocol.DeviceMessageClipboard:
                    {
                        var lengthBuffer = new byte[4];
                        if (!await ReadExactAsync(lengthBuffer, ct)) return;
                        var length = BinaryPrimitives.ReadInt32BigEndian(lengthBuffer);
                        if (length < 0 || length > ScrcpyProtocol.MessageMaxSize)
                            throw new InvalidDataException($"Abnormal clipboard length: {length}");

                        var payload = new byte[length];
                        if (length > 0 && !await ReadExactAsync(payload, ct)) return;
                        ClipboardReceived?.Invoke(Encoding.UTF8.GetString(payload));
                        break;
                    }

                    case ScrcpyProtocol.DeviceMessageAckClipboard:
                    {
                        var sequenceBuffer = new byte[8];
                        if (!await ReadExactAsync(sequenceBuffer, ct)) return;
                        ClipboardAcknowledged?.Invoke(BinaryPrimitives.ReadUInt64BigEndian(sequenceBuffer));
                        break;
                    }

                    case ScrcpyProtocol.DeviceMessageUhidOutput:
                    {
                        // No UHID devices are created, so this cannot arrive —
                        // but it still has to be consumed to keep the stream
                        // framed if a future caller does create one.
                        var idAndLength = new byte[4];
                        if (!await ReadExactAsync(idAndLength, ct)) return;
                        var length = BinaryPrimitives.ReadUInt16BigEndian(idAndLength.AsSpan(2, 2));
                        var payload = new byte[length];
                        if (length > 0 && !await ReadExactAsync(payload, ct)) return;
                        break;
                    }

                    default:
                        // Framing is lost: message sizes are implicit in the
                        // type, so there is no way to skip an unknown one.
                        throw new InvalidDataException($"Unknown device message type: {header[0]}");
                }
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException)    { return; }
            catch (IOException)                { return; }
        }
    }

    private async Task<bool> ReadExactAsync(byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await _stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    // --- Plumbing -----------------------------------------------------------

    private async Task SendBytesAsync(byte[] data, CancellationToken ct)
    {
        if (_disposed) return;
        await _sendLock.WaitAsync(ct);
        try
        {
            await _stream.WriteAsync(data, ct);
            await _stream.FlushAsync(ct);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>Encodes a float in [0,1] the way the server's u16 fixed point decodes it.</summary>
    internal static ushort ToU16FixedPoint(float value)
    {
        var clamped = Math.Clamp(value, 0f, 1f);
        var scaled = (uint)(clamped * 65536f);
        return scaled >= 0xFFFF ? (ushort)0xFFFF : (ushort)scaled;
    }

    /// <summary>Encodes a float in [-1,1] the way the server's i16 fixed point decodes it.</summary>
    internal static short ToI16FixedPoint(float value)
    {
        var clamped = Math.Clamp(value, -1f, 1f);
        var scaled = (int)(clamped * 32768f);
        if (scaled >= 0x7FFF) return 0x7FFF;
        if (scaled < -0x8000) return -0x8000;
        return (short)scaled;
    }

    /// <summary>
    /// Splits text into UTF-8 chunks of at most <paramref name="maxBytes"/>,
    /// never cutting a code point in half.
    /// </summary>
    internal static List<byte[]> ChunkUtf8(string text, int maxBytes)
    {
        var chunks = new List<byte[]>();
        var start = 0;

        while (start < text.Length)
        {
            var count = text.Length - start;

            while (count > 0 && Encoding.UTF8.GetByteCount(text.AsSpan(start, count)) > maxBytes)
            {
                count--;
                // Never split a surrogate pair: the low half alone is not valid
                // UTF-8 and the server would reject the whole message.
                if (count > 0 && char.IsHighSurrogate(text[start + count - 1]))
                    count--;
            }

            if (count == 0) break; // A single code point over the limit; nothing sendable.

            chunks.Add(Encoding.UTF8.GetBytes(text.Substring(start, count)));
            start += count;
        }

        return chunks;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sendLock.Dispose();
        _stream.Dispose();
    }
}
