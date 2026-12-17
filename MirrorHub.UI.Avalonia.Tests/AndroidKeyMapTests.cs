using Avalonia.Input;
using MirrorHub.Streaming.Control;
using MirrorHub.UI.Avalonia.Controls;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// Desktop keys to Android key codes.
/// </summary>
/// <remarks>
/// Worth pinning because the failure mode is silent and remote: a letter off by
/// one in the contiguous A..Z range sends a different character to the phone,
/// and a dropped modifier turns Ctrl+A from "select all" into typing an "a".
/// Neither raises anything on either side.
/// </remarks>
public class AndroidKeyMapTests
{
    // KeyEvent.KEYCODE_* — transcribed, so spelled out rather than derived.
    private const int KeycodeA = 29;
    private const int KeycodeZ = 54;
    private const int Keycode0 = 7;
    private const int Keycode9 = 16;
    private const int KeycodeDel = 67;
    private const int KeycodeEnter = 66;
    private const int KeycodeDpadLeft = 21;

    [Theory]
    [InlineData(Key.Back, KeycodeDel)]
    [InlineData(Key.Delete, 112)]
    [InlineData(Key.Return, KeycodeEnter)]
    [InlineData(Key.Tab, 61)]
    [InlineData(Key.Escape, 111)]
    [InlineData(Key.Up, 19)]
    [InlineData(Key.Down, 20)]
    [InlineData(Key.Left, KeycodeDpadLeft)]
    [InlineData(Key.Right, 22)]
    [InlineData(Key.Home, 122)]
    [InlineData(Key.End, 123)]
    [InlineData(Key.PageUp, 92)]
    [InlineData(Key.PageDown, 93)]
    public void KeysWithNoCharacterAreSentAsKeyCodes(Key key, int expected)
    {
        Assert.True(AndroidKeyMap.TryMap(key, KeyModifiers.None, out var code));
        Assert.Equal(expected, code);
    }

    [Theory]
    [InlineData(Key.A)]
    [InlineData(Key.M)]
    [InlineData(Key.Z)]
    [InlineData(Key.D0)]
    [InlineData(Key.D5)]
    [InlineData(Key.Space)]
    public void PlainCharacterKeysAreLeftToTheTextPath(Key key)
    {
        // Sending these as key codes would ignore the host keyboard layout —
        // the Q key on AZERTY is an A — and bypass dead keys and the IME.
        Assert.False(AndroidKeyMap.TryMap(key, KeyModifiers.None, out _));
        Assert.False(AndroidKeyMap.TryMap(key, KeyModifiers.Shift, out _));
    }

    [Fact]
    public void ModifiedCharacterKeysBecomeCommands()
    {
        // Ctrl+A must reach the device as "select all", not as an "a".
        Assert.True(AndroidKeyMap.TryMap(Key.A, KeyModifiers.Control, out var a));
        Assert.Equal(KeycodeA, a);

        Assert.True(AndroidKeyMap.TryMap(Key.C, KeyModifiers.Control, out var c));
        Assert.Equal(KeycodeA + 2, c);
    }

    [Fact]
    public void TheLetterRangeIsContiguousAndCorrectlyAnchored()
    {
        Assert.True(AndroidKeyMap.TryMap(Key.A, KeyModifiers.Control, out var first));
        Assert.True(AndroidKeyMap.TryMap(Key.Z, KeyModifiers.Control, out var last));

        Assert.Equal(KeycodeA, first);
        Assert.Equal(KeycodeZ, last);
        Assert.Equal(25, last - first);
    }

    [Fact]
    public void TheDigitRangeIsContiguousAndCorrectlyAnchored()
    {
        Assert.True(AndroidKeyMap.TryMap(Key.D0, KeyModifiers.Control, out var first));
        Assert.True(AndroidKeyMap.TryMap(Key.D9, KeyModifiers.Control, out var last));

        Assert.Equal(Keycode0, first);
        Assert.Equal(Keycode9, last);
        Assert.Equal(9, last - first);
    }

    [Fact]
    public void ModifiersBecomeAndroidMetaState()
    {
        Assert.Equal(AndroidKeyCodes.MetaNone, AndroidKeyMap.MetaState(KeyModifiers.None));
        Assert.Equal(AndroidKeyCodes.MetaShiftOn, AndroidKeyMap.MetaState(KeyModifiers.Shift));
        Assert.Equal(AndroidKeyCodes.MetaAltOn, AndroidKeyMap.MetaState(KeyModifiers.Alt));
        Assert.Equal(AndroidKeyCodes.MetaCtrlOn, AndroidKeyMap.MetaState(KeyModifiers.Control));

        Assert.Equal(
            AndroidKeyCodes.MetaCtrlOn | AndroidKeyCodes.MetaShiftOn,
            AndroidKeyMap.MetaState(KeyModifiers.Control | KeyModifiers.Shift));
    }

    [Fact]
    public void TheCommandKeyMapsToCtrlSoMacShortcutsWork()
    {
        // Android has no Command key, and the shortcuts a Mac user expects from
        // it — copy, paste, select all — are the Ctrl ones on the device.
        Assert.Equal(AndroidKeyCodes.MetaCtrlOn, AndroidKeyMap.MetaState(KeyModifiers.Meta));

        Assert.True(AndroidKeyMap.TryMap(Key.C, KeyModifiers.Meta, out var c));
        Assert.Equal(KeycodeA + 2, c);
    }

    [Fact]
    public void ShiftAloneIsNotACommandChord()
    {
        // Shift+A is a capital A, which the text path already produces.
        Assert.False(AndroidKeyMap.IsCommandChord(KeyModifiers.Shift));
        Assert.True(AndroidKeyMap.IsCommandChord(KeyModifiers.Control));
        Assert.True(AndroidKeyMap.IsCommandChord(KeyModifiers.Alt));
        Assert.True(AndroidKeyMap.IsCommandChord(KeyModifiers.Meta));
    }

    [Fact]
    public void UnmappedKeysAreRejectedRatherThanSentAsZero()
    {
        // A key code of 0 is KEYCODE_UNKNOWN, which the device would accept and
        // silently ignore — so the map has to say "no" rather than fall through.
        Assert.False(AndroidKeyMap.TryMap(Key.F13, KeyModifiers.Control, out _));
        Assert.False(AndroidKeyMap.TryMap(Key.Scroll, KeyModifiers.None, out _));
    }
}
