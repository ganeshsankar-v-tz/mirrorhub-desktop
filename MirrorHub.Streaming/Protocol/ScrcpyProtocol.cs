namespace MirrorHub.Streaming.Protocol;

/// <summary>
/// Wire constants for scrcpy-server 4.1 — the version of the JAR bundled in
/// <c>MirrorHub.App/Resources/scrcpy/scrcpy-server</c>.
///
/// The version matters more than it looks. scrcpy has changed this protocol
/// between majors without a negotiation step: the server compares
/// <see cref="ServerVersion"/> against its own build and refuses to start on a
/// mismatch, so the constant here is a hard contract, not a hint. Every value
/// below is transcribed from the 4.1 server sources
/// (<c>Streamer.java</c>, <c>ControlMessage.java</c>, <c>DeviceMessage.java</c>,
/// <c>VideoCodec.java</c>) rather than from documentation, because the docs
/// lag the wire format.
/// </summary>
public static class ScrcpyProtocol
{
    public const string ServerVersion = "4.1";

    /// <summary>
    /// Where the JAR must land on the device. The server is launched with
    /// <c>CLASSPATH=</c> this exact path, so the push has to name the file and
    /// not just the directory — the bundled asset has no <c>.jar</c> extension
    /// and pushing to a directory would keep that name.
    /// </summary>
    public const string RemoteServerPath = "/data/local/tmp/scrcpy-server.jar";

    // --- Video codec IDs (32-bit big-endian FourCC) -------------------------
    // VideoCodec.java / AudioCodec.java.
    public const uint CodecH264 = 0x68323634; // "h264"
    public const uint CodecH265 = 0x68323635; // "h265"
    public const uint CodecAv1  = 0x00617631; // "av1"
    public const uint CodecOpus = 0x6f707573; // "opus"
    public const uint CodecAac  = 0x00616163; // "aac"
    public const uint CodecFlac = 0x666c6163; // "flac"
    public const uint CodecRaw  = 0x00726177; // "raw"

    // --- Frame header flags -------------------------------------------------
    // Streamer.java. These moved down one bit in scrcpy 4.0 when the session
    // flag was added at the top: before that, config was 1<<63 and key-frame
    // was 1<<62. Reading a 4.x stream with the old positions silently
    // mislabels every packet, so they are pinned by test.
    public const ulong PacketFlagSession  = 1UL << 63;
    public const ulong PacketFlagConfig   = 1UL << 62;
    public const ulong PacketFlagKeyFrame = 1UL << 61;

    public const ulong PtsMaskValue =
        ~(PacketFlagSession | PacketFlagConfig | PacketFlagKeyFrame);

    /// <summary>
    /// Low bit of a session-meta packet's flag word: the resize was requested
    /// by the client rather than caused by the device rotating.
    /// </summary>
    public const uint SessionFlagClientResize = 1;

    // --- Client → device control messages -----------------------------------
    // ControlMessage.java.
    public const byte ControlInjectKeyCode              = 0;
    public const byte ControlInjectText                 = 1;
    public const byte ControlInjectTouchEvent           = 2;
    public const byte ControlInjectScrollEvent          = 3;
    public const byte ControlBackOrScreenOn             = 4;
    public const byte ControlExpandNotificationPanel    = 5;
    public const byte ControlExpandSettingsPanel        = 6;
    public const byte ControlCollapsePanels             = 7;
    public const byte ControlGetClipboard               = 8;
    public const byte ControlSetClipboard               = 9;
    public const byte ControlSetDisplayPower            = 10;
    public const byte ControlRotateDevice               = 11;
    public const byte ControlUhidCreate                 = 12;
    public const byte ControlUhidInput                  = 13;
    public const byte ControlUhidDestroy                = 14;
    public const byte ControlOpenHardKeyboardSettings   = 15;
    public const byte ControlStartApp                   = 16;
    public const byte ControlResetVideo                 = 17;
    public const byte ControlCameraSetTorch             = 18;
    public const byte ControlCameraZoomIn               = 19;
    public const byte ControlCameraZoomOut              = 20;
    public const byte ControlResizeDisplay              = 21;
    public const byte ControlScanFile                   = 22;

    // --- Device → client messages -------------------------------------------
    // DeviceMessage.java.
    public const byte DeviceMessageClipboard    = 0;
    public const byte DeviceMessageAckClipboard = 1;
    public const byte DeviceMessageUhidOutput   = 2;

    /// <summary>
    /// A <see cref="ControlSetClipboard"/> sequence number the device will not
    /// acknowledge. Use it for fire-and-forget writes.
    /// </summary>
    public const ulong SequenceInvalid = 0;

    // --- GET_CLIPBOARD copy keys (ControlMessage.COPY_KEY_*) ----------------
    public const byte CopyKeyNone = 0;
    public const byte CopyKeyCopy = 1;
    public const byte CopyKeyCut  = 2;

    // --- Motion event actions (Android AMOTION_EVENT_ACTION_*) --------------
    public const byte MotionActionDown   = 0;
    public const byte MotionActionUp     = 1;
    public const byte MotionActionMove   = 2;
    public const byte MotionActionCancel = 3;

    // --- Key event actions (Android AKEY_EVENT_ACTION_*) --------------------
    public const byte KeyActionDown = 0;
    public const byte KeyActionUp   = 1;

    // --- Motion event buttons (Android AMOTION_EVENT_BUTTON_*) --------------
    public const int ButtonNone    = 0;
    public const int ButtonPrimary = 1;

    /// <summary>
    /// Largest single control message the server will read
    /// (<c>ControlMessageReader.MESSAGE_MAX_SIZE</c>). Overshooting it
    /// desynchronises the control socket for every message after it, so text
    /// and clipboard payloads are truncated against this rather than sent and
    /// hoped for.
    /// </summary>
    public const int MessageMaxSize = 1 << 18;

    /// <summary>Max UTF-8 bytes in one INJECT_TEXT. Longer text is chunked.</summary>
    public const int InjectTextMaxLength = 300;

    /// <summary>Max UTF-8 bytes in one SET_CLIPBOARD payload.</summary>
    public const int ClipboardTextMaxLength = MessageMaxSize - 14;

    public static string GetCodecName(uint codecId) => codecId switch
    {
        CodecH264 => "H.264",
        CodecH265 => "H.265 / HEVC",
        CodecAv1  => "AV1",
        CodecOpus => "Opus",
        CodecAac  => "AAC",
        CodecFlac => "FLAC",
        CodecRaw  => "RAW",
        _         => $"Unknown (0x{codecId:X8})"
    };
}
