using System.Windows;
using System.Windows.Threading;
using MirrorHub.App.Interop;

namespace MirrorHub.App.Controls;

/// <summary>
/// Where the pointer is, for the parts of the interface WPF cannot tell.
///
/// A mirror is an scrcpy window owned by another process, embedded as a child
/// HWND. Every mouse message that lands on it is delivered there and nowhere
/// else, so a tile's <c>IsMouseOver</c> turns <em>false</em> the instant the
/// pointer moves onto the video it belongs to. The tile's controls are meant to
/// appear on hover; hovering the one thing the tile is made of was the one
/// gesture that dismissed them.
///
/// Nothing forwards those messages back — the child window belongs to scrcpy,
/// not to us — so the position is polled instead. One timer for the whole
/// application, running only while something is listening, which is cheap
/// enough to be uninteresting next to six live video streams.
/// </summary>
internal static class PointerWatch
{
    /// <summary>
    /// Fast enough that the controls appear as the pointer arrives rather than
    /// after it, slow enough to be free.
    /// </summary>
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);

    private static readonly List<Action<Point>> _listeners = new();
    private static DispatcherTimer? _timer;
    private static Point _last = new(double.NaN, double.NaN);

    /// <summary>Starts reporting the pointer position to <paramref name="listener"/>.</summary>
    public static void Subscribe(Action<Point> listener)
    {
        if (_listeners.Contains(listener)) return;
        _listeners.Add(listener);

        _timer ??= new DispatcherTimer(Interval, DispatcherPriority.Input, OnTick,
            Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher);
        _timer.Start();
    }

    public static void Unsubscribe(Action<Point> listener)
    {
        _listeners.Remove(listener);
        if (_listeners.Count == 0) _timer?.Stop();
    }

    private static void OnTick(object? sender, EventArgs e)
    {
        if (!User32.GetCursorPos(out var p)) return;

        var now = new Point(p.X, p.Y);

        // A pointer that has not moved cannot have changed what it is over.
        if (now == _last) return;
        _last = now;

        // Copied: a listener may unsubscribe from inside its own callback when
        // its tile is being torn down.
        foreach (var listener in _listeners.ToArray()) listener(now);
    }
}
