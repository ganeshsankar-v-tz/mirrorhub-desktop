using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Serilog;

namespace MirrorHub.App.Interop;

/// <summary>
/// Keyboard shortcuts that keep working while a mirror has the keyboard.
///
/// Every tile embeds a window owned by a <em>different process</em> (scrcpy).
/// The moment the user clicks a phone to drive it — which is most of the time —
/// keystrokes go to that process and WPF's InputBindings stop firing entirely.
/// Stop All, Record All and the fullscreen toggle were therefore dead in exactly
/// the state a user is most likely to want them.
///
/// A registered hotkey is delivered to our own HWND as WM_HOTKEY regardless of
/// which child has focus, which fixes that. Registration is system-wide, so it
/// is held only while MirrorHub is the active application: clicking away
/// releases every gesture back to whatever else wants it. Because the scrcpy
/// windows are children of our own, interacting with a mirror keeps MirrorHub
/// active and the hotkeys live.
///
/// Only gestures the phone is unlikely to want are registered here — nothing
/// bare-alphabetic, since those have to keep reaching the device.
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    private sealed class Binding
    {
        public required int Id { get; init; }
        public required uint Modifiers { get; init; }
        public required uint VirtualKey { get; init; }
        public required Action Action { get; init; }
        public required string Label { get; init; }

        /// <summary>
        /// Whether the gesture is currently claimed. Registering is what takes
        /// the key away from the device, so a shortcut that only applies in a
        /// particular mode (Esc, which is meaningful only in fullscreen) has to
        /// be released the rest of the time rather than merely ignored.
        /// </summary>
        public bool Enabled { get; set; } = true;
    }

    private readonly Window _window;
    private readonly List<Binding> _bindings = new();
    private readonly HashSet<int> _live = new();

    private HwndSource? _source;
    private IntPtr _hwnd = IntPtr.Zero;
    private int _nextId = 0xB000; // arbitrary base, just has to be unique per window
    private bool _disposed;

    public HotkeyManager(Window window)
    {
        _window = window;
        _window.Activated += OnActivated;
        _window.Deactivated += OnDeactivated;
        _window.Closed += (_, _) => Dispose();
    }

    /// <summary>
    /// Adds a gesture. Takes effect the next time the window is activated (or
    /// immediately, if it already is). Returns an id for <see cref="SetEnabled"/>.
    /// </summary>
    public int Add(ModifierKeys modifiers, Key key, Action action, string label, bool enabled = true)
    {
        if (modifiers == ModifierKeys.None && !IsFunctionKey(key) && key != Key.Escape)
            throw new ArgumentException(
                $"Refusing to register bare '{key}' — it would stop reaching the device.",
                nameof(key));

        var binding = new Binding
        {
            Id = _nextId++,
            Modifiers = ToWin32Modifiers(modifiers) | User32.MOD_NOREPEAT,
            VirtualKey = (uint)KeyInterop.VirtualKeyFromKey(key),
            Action = action,
            Label = label,
            Enabled = enabled,
        };
        _bindings.Add(binding);

        if (_window.IsActive) Register();
        return binding.Id;
    }

    /// <summary>
    /// Claims or releases one gesture. Use for shortcuts that only make sense
    /// in a particular mode — holding them the rest of the time would take the
    /// key away from the mirrored device for no reason.
    /// </summary>
    public void SetEnabled(int id, bool enabled)
    {
        var binding = _bindings.FirstOrDefault(b => b.Id == id);
        if (binding is null || binding.Enabled == enabled) return;

        binding.Enabled = enabled;

        if (enabled)
        {
            if (_window.IsActive) Register();
        }
        else if (_live.Remove(id) && _hwnd != IntPtr.Zero)
        {
            User32.UnregisterHotKey(_hwnd, id);
        }
    }

    private static bool IsFunctionKey(Key key) => key is >= Key.F1 and <= Key.F24;

    private static uint ToWin32Modifiers(ModifierKeys modifiers)
    {
        uint result = 0;
        if (modifiers.HasFlag(ModifierKeys.Alt))     result |= User32.MOD_ALT;
        if (modifiers.HasFlag(ModifierKeys.Control)) result |= User32.MOD_CONTROL;
        if (modifiers.HasFlag(ModifierKeys.Shift))   result |= User32.MOD_SHIFT;
        if (modifiers.HasFlag(ModifierKeys.Windows)) result |= User32.MOD_WIN;
        return result;
    }

    private void OnActivated(object? sender, EventArgs e) => Register();
    private void OnDeactivated(object? sender, EventArgs e) => Unregister();

    private bool EnsureHook()
    {
        if (_source is not null) return true;

        _hwnd = new WindowInteropHelper(_window).Handle;
        if (_hwnd == IntPtr.Zero) return false;

        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        return _source is not null;
    }

    private void Register()
    {
        if (_disposed || !EnsureHook()) return;

        foreach (var b in _bindings)
        {
            if (!b.Enabled) continue;
            if (!_live.Add(b.Id)) continue;

            // A clash means another app holds the gesture. That is not fatal:
            // the in-app InputBinding still covers the case where WPF has focus.
            if (!User32.RegisterHotKey(_hwnd, b.Id, b.Modifiers, b.VirtualKey))
            {
                _live.Remove(b.Id);
                Log.Debug("Hotkey unavailable while another app holds it: {Label}", b.Label);
            }
        }
    }

    private void Unregister()
    {
        if (_hwnd == IntPtr.Zero) return;

        foreach (var id in _live) User32.UnregisterHotKey(_hwnd, id);
        _live.Clear();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != User32.WM_HOTKEY) return IntPtr.Zero;

        var id = wParam.ToInt32();
        var binding = _bindings.FirstOrDefault(b => b.Id == id);
        if (binding is null) return IntPtr.Zero;

        handled = true;
        try { binding.Action(); }
        catch (Exception ex) { Log.Error(ex, "Hotkey handler failed: {Label}", binding.Label); }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _window.Activated -= OnActivated;
        _window.Deactivated -= OnDeactivated;
        Unregister();
        _source?.RemoveHook(WndProc);
        _source = null;
    }
}
