namespace MirrorHub.Streaming.Control;

/// <summary>
/// Android <c>KeyEvent.KEYCODE_*</c> values, for
/// <see cref="ControlSocket.SendKeyCodeAsync"/>.
/// </summary>
/// <remarks>
/// These are the same numbers the old build passed to
/// <c>adb shell input keyevent</c>. The numbers have not changed; what has is
/// the cost. That route spawned an adb process and waited for a shell on the
/// device — a couple of hundred milliseconds for a button press, which is why
/// the toolbar felt laggy. Over the control socket a key is fourteen bytes on
/// a socket that is already open.
/// </remarks>
public static class AndroidKeyCodes
{
    public const int Home            = 3;
    public const int Back            = 4;
    public const int Call            = 5;
    public const int EndCall         = 6;
    public const int VolumeUp        = 24;
    public const int VolumeDown      = 25;
    public const int Power           = 26;
    public const int Camera          = 27;
    public const int Clear           = 28;
    public const int Menu            = 82;
    public const int Notification    = 83;
    public const int Search          = 84;
    public const int MediaPlayPause  = 85;
    public const int MediaStop       = 86;
    public const int MediaNext       = 87;
    public const int MediaPrevious   = 88;
    public const int VolumeMute      = 164;
    public const int AppSwitch       = 187;

    // --- Meta state (KeyEvent.META_*) ---------------------------------------
    public const int MetaNone       = 0;
    public const int MetaShiftOn    = 0x00000001;
    public const int MetaAltOn      = 0x00000002;
    public const int MetaCtrlOn     = 0x00001000;
}
