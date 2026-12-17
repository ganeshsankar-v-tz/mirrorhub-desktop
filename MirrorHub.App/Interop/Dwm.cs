using System.Runtime.InteropServices;

namespace MirrorHub.App.Interop;

public static class Dwm
{
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(
        IntPtr hwnd, int attribute, out User32.RECT value, int valueSize);

    /// <summary>
    /// The window's *visible* frame, excluding the invisible resize border that
    /// <c>GetWindowRect</c> reports (about 8 px per side on Windows 10/11).
    ///
    /// This is the origin Windows.Graphics.Capture uses for its frames, so any
    /// window-relative crop must be measured from here — using GetWindowRect
    /// shifts the captured region sideways by the border width.
    /// </summary>
    public static bool TryGetVisibleBounds(IntPtr hwnd, out User32.RECT bounds)
    {
        bounds = default;
        try
        {
            var size = Marshal.SizeOf<User32.RECT>();
            return DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out bounds, size) == 0
                && bounds.Width > 0 && bounds.Height > 0;
        }
        catch
        {
            return false;
        }
    }
}
