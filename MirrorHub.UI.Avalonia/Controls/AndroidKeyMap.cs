using Avalonia.Input;
using MirrorHub.Streaming.Control;

namespace MirrorHub.UI.Avalonia.Controls;

/// <summary>
/// Maps desktop key presses onto Android key events.
/// </summary>
/// <remarks>
/// <para>
/// Typing is split across two paths and the split is the whole design. Ordinary
/// characters go as <c>INJECT_TEXT</c> from the text-input event, because that
/// is the only way the device sees what the user actually typed — the host
/// keyboard layout, dead keys, an IME and AltGr all resolve before a character
/// is produced, and none of that information survives in a raw key code. A
/// <c>Q</c> key on an AZERTY layout is an <c>A</c>.
/// </para>
/// <para>
/// Keys that produce no character — Backspace, Enter, the arrows — have no text
/// event to carry them, so those go as key codes instead. Modifier combinations
/// do too: Ctrl+A must reach the device as "select all", not as the letter a.
/// </para>
/// </remarks>
internal static class AndroidKeyMap
{
    // KeyEvent.KEYCODE_* values that have no printable character.
    private const int Backspace  = 67;
    private const int ForwardDel = 112;
    private const int Enter      = 66;
    private const int Tab        = 61;
    private const int Escape     = 111;
    private const int DpadUp     = 19;
    private const int DpadDown   = 20;
    private const int DpadLeft   = 21;
    private const int DpadRight  = 22;
    private const int MoveHome   = 122;
    private const int MoveEnd    = 123;
    private const int PageUp     = 92;
    private const int PageDown   = 93;
    private const int Space      = 62;

    // Contiguous ranges in KeyEvent: A..Z is 29..54, 0..9 is 7..16.
    private const int LetterA = 29;
    private const int Digit0  = 7;

    /// <summary>
    /// Android's meta-state bitmask for the modifiers currently held.
    /// </summary>
    public static int MetaState(KeyModifiers modifiers)
    {
        var meta = AndroidKeyCodes.MetaNone;

        if (modifiers.HasFlag(KeyModifiers.Shift)) meta |= AndroidKeyCodes.MetaShiftOn;
        if (modifiers.HasFlag(KeyModifiers.Alt))   meta |= AndroidKeyCodes.MetaAltOn;

        // Meta is the Command key on macOS. Android has no Command, and the
        // shortcuts users expect from it — copy, paste, select all — are the
        // Ctrl ones on the device, so it maps there rather than being dropped.
        if (modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Meta))
            meta |= AndroidKeyCodes.MetaCtrlOn;

        return meta;
    }

    /// <summary>
    /// True when a modifier is held that turns a character key into a command,
    /// so it must be sent as a key code rather than as text.
    /// </summary>
    public static bool IsCommandChord(KeyModifiers modifiers)
        => modifiers.HasFlag(KeyModifiers.Control)
        || modifiers.HasFlag(KeyModifiers.Meta)
        || modifiers.HasFlag(KeyModifiers.Alt);

    /// <summary>
    /// Resolves a key press to an Android key code, or returns false to let the
    /// text-input path handle it instead.
    /// </summary>
    public static bool TryMap(Key key, KeyModifiers modifiers, out int keyCode)
    {
        keyCode = 0;

        // Keys with no character of their own: always by key code.
        switch (key)
        {
            case Key.Back:      keyCode = Backspace;  return true;
            case Key.Delete:    keyCode = ForwardDel; return true;
            // Key.Enter is an alias for Key.Return, not a separate value.
            case Key.Return:    keyCode = Enter;      return true;
            case Key.Tab:       keyCode = Tab;        return true;
            case Key.Escape:    keyCode = Escape;     return true;
            case Key.Up:        keyCode = DpadUp;     return true;
            case Key.Down:      keyCode = DpadDown;   return true;
            case Key.Left:      keyCode = DpadLeft;   return true;
            case Key.Right:     keyCode = DpadRight;  return true;
            case Key.Home:      keyCode = MoveHome;   return true;
            case Key.End:       keyCode = MoveEnd;    return true;
            case Key.PageUp:    keyCode = PageUp;     return true;
            case Key.PageDown:  keyCode = PageDown;   return true;
        }

        // Character keys only when a modifier makes them a command. Without
        // one they belong to the text path, which knows the keyboard layout.
        if (!IsCommandChord(modifiers)) return false;

        if (key is >= Key.A and <= Key.Z)
        {
            keyCode = LetterA + (key - Key.A);
            return true;
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            keyCode = Digit0 + (key - Key.D0);
            return true;
        }

        if (key == Key.Space)
        {
            keyCode = Space;
            return true;
        }

        return false;
    }
}
