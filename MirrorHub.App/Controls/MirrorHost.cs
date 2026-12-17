using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MirrorHub.App.Interop;
using MirrorHub.Core.Scrcpy;
using Serilog;

namespace MirrorHub.App.Controls;

/// <summary>
/// Hosts an external scrcpy window inside a WPF layout.
///
/// Architecture: we create our OWN persistent native container window
/// (a Win32 STATIC child) and hand its HWND to WPF's HwndHost. WPF then
/// always has a valid HWND to render/size, regardless of scrcpy's state.
/// scrcpy's window is reparented as a grandchild of the container and
/// resized to fit it; when scrcpy dies or is swapped, the container stays
/// alive so WPF never sees an invalid handle.
/// </summary>
public sealed class MirrorHost : ContentControl
{
    private readonly HwndHostImpl _host;
    private ScrcpyProcess? _process;

    public MirrorHost()
    {
        _host = new HwndHostImpl();
        Content = _host;
    }

    public void Attach(ScrcpyProcess process)
    {
        Detach();
        _process = process;

        // Subscribe first, then check the handle: doing it the other way round
        // loses the window when it becomes ready between the check and the
        // subscription (likely with "Mirror all", where the UI thread is busy
        // laying out several tiles). SetChild is idempotent, so a double call
        // caused by winning both paths is harmless.
        _host.Label = process.Serial;
        process.WindowReady += OnWindowReady;
        if (process.WindowHandle != IntPtr.Zero)
            _host.SetChild(process.WindowHandle);
    }

    public void Detach()
    {
        if (_process is not null)
            _process.WindowReady -= OnWindowReady;
        _host.SetChild(IntPtr.Zero);
        _process = null;
    }

    private void OnWindowReady(IntPtr hwnd)
    {
        try
        {
            Dispatcher.BeginInvoke(new Action(() => _host.SetChild(hwnd)));
        }
        catch { /* dispatcher shut down */ }
    }

    private sealed class HwndHostImpl : HwndHost
    {
        // Custom Win32 class with a BLACK background brush. We use this instead
        // of "STATIC" so that any pixels not covered by the embedded scrcpy
        // child (during rotation transitions, brief resize races, or SDL's
        // internal letterboxing) render as black — matching the surrounding
        // video body — rather than the light-gray STATIC default.
        private const string ContainerClassName = "MirrorHubHostContainer";
        private static readonly object _classLock = new();
        private static bool _classRegistered;
        // Kept alive for the lifetime of the class registration so the delegate
        // marshaller doesn't collect it and leave the class with a dangling proc.
        private static User32.WndProcDelegate? _classWndProc;

        /// <summary>Device serial, for log correlation only.</summary>
        public string Label = "?";

        // Never hand scrcpy a near-zero client area: SDL reacts by rebuilding
        // its D3D swapchain, and a failure there takes the whole process down.
        // WPF legitimately reports 0 while a tile is collapsed or mid-layout.
        private const int MinEmbedSize = 16;

        private IntPtr _container;
        private IntPtr _child;
        // scrcpy resizes its own SDL window on device rotation (see
        // resize_for_content in scrcpy/app/src/screen.c). We can't observe that
        // from WPF, so a lightweight timer re-asserts our size after any drift.
        private DispatcherTimer? _watchdog;

        public void SetChild(IntPtr child)
        {
            if (child == _child && child != IntPtr.Zero)
            {
                // Already embedded (both Attach paths can race to the same
                // handle) — just make sure it is still parented and sized.
                EmbedChild();
                return;
            }

            // Detach previous — hidden first, so the window being swapped out
            // (e.g. a resolution change restarting scrcpy) can't pop onto the
            // desktop during the moment it has no parent.
            if (_child != IntPtr.Zero && _child != child && User32.IsWindow(_child))
            {
                try
                {
                    User32.ShowWindow(_child, User32.SW_HIDE);
                    User32.SetParent(_child, IntPtr.Zero);
                }
                catch { }
            }

            _child = child;
            if (_child != IntPtr.Zero && !User32.IsWindow(_child)) _child = IntPtr.Zero;
            EmbedChild();
        }

        /// <summary>
        /// Parents <see cref="_child"/> into the container and sizes it. Safe to
        /// call repeatedly and before the container exists — the pending handle
        /// is re-embedded from <see cref="BuildWindowCore"/>.
        /// </summary>
        private void EmbedChild()
        {
            if (_child == IntPtr.Zero || _container == IntPtr.Zero || !User32.IsWindow(_child))
            {
                StopWatchdog();
                return;
            }

            try
            {
                // Force child style so it can be embedded. This must happen on
                // every embed, not just the first: WPF destroys and rebuilds the
                // HwndHost whenever the tile moves in the visual tree (tab
                // switch, fullscreen), and an un-styled popup reparented into
                // the container renders as a blank/clipped area.
                var style = User32.GetWindowLong(_child, User32.GWL_STYLE);
                style &= ~(User32.WS_POPUP | User32.WS_CAPTION | User32.WS_THICKFRAME);
                style |= User32.WS_CHILD | User32.WS_VISIBLE;
                User32.SetWindowLong(_child, User32.GWL_STYLE, style);

                User32.SetParent(_child, _container);
                ResizeChild(force: true);
                User32.ShowWindow(_child, User32.SW_SHOW);
                StartWatchdog();
                User32.GetClientRect(_container, out var applied);
                Log.Information(
                    "MirrorHost[{Label}] embedded child={Child} in container={Container} size={W}x{H}px",
                    Label, _child, _container, applied.Width, applied.Height);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "MirrorHost[{Label}] embed failed child={Child}", Label, _child);
            }
        }

        protected override HandleRef BuildWindowCore(HandleRef hwndParent)
        {
            EnsureContainerClassRegistered();

            _container = User32.CreateWindowEx(
                dwExStyle: 0,
                lpClassName: ContainerClassName,
                lpWindowName: null,
                dwStyle: User32.WS_CHILD | User32.WS_VISIBLE | User32.WS_CLIPCHILDREN,
                X: 0, Y: 0, nWidth: 100, nHeight: 100,
                hWndParent: hwndParent.Handle,
                hMenu: IntPtr.Zero, hInstance: IntPtr.Zero, lpParam: IntPtr.Zero);

            if (_container == IntPtr.Zero)
                throw new InvalidOperationException(
                    $"CreateWindowEx failed: {Marshal.GetLastWin32Error()}");

            Log.Information("MirrorHost[{Label}] container built {Container} (pendingChild={Child})",
                Label, _container, _child);

            // Re-embed if the child arrived before this container existed, or if
            // WPF tore the host down and rebuilt it (tab switch / fullscreen).
            EmbedChild();

            return new HandleRef(this, _container);
        }

        protected override void DestroyWindowCore(HandleRef hwnd)
        {
            StopWatchdog();
            Log.Information("MirrorHost[{Label}] container destroyed {Container} (child={Child} kept)",
                Label, _container, _child);

            // Detach scrcpy first so its process is not killed alongside our
            // window. _child is deliberately kept: WPF also destroys the host
            // when the tile merely moves in the visual tree, and BuildWindowCore
            // re-embeds the same window afterwards. Hide it while it is
            // parentless so it can't flash onto the desktop as a stray window.
            try
            {
                if (_child != IntPtr.Zero && User32.IsWindow(_child))
                {
                    User32.ShowWindow(_child, User32.SW_HIDE);
                    User32.SetParent(_child, IntPtr.Zero);
                }
            }
            catch { }

            try
            {
                if (_container != IntPtr.Zero)
                    User32.DestroyWindow(_container);
            }
            catch { }
            _container = IntPtr.Zero;
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            ResizeChild(force: true);
        }

        private void ResizeChild(bool force)
        {
            if (_container == IntPtr.Zero) return;
            if (_child == IntPtr.Zero || !User32.IsWindow(_child)) return;

            // Size from the container's own client rect, not ActualWidth/Height:
            // WPF reports those in device-independent units, so on a scaled
            // display (this is common — 125% / 150%) the embedded window came
            // out proportionally too small and the tile showed black bars.
            // The container HWND is already in physical pixels.
            int w, h;
            if (User32.GetClientRect(_container, out var cr) && cr.Width > 0 && cr.Height > 0)
            {
                w = cr.Width;
                h = cr.Height;
            }
            else
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                w = (int)Math.Round(ActualWidth * dpi.DpiScaleX);
                h = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
            }

            if (w < MinEmbedSize || h < MinEmbedSize)
            {
                // Mid-layout or collapsed: leave the child at its current size
                // rather than collapsing it to ~nothing. The watchdog re-asserts
                // the real size as soon as WPF reports one.
                Log.Debug("MirrorHost[{Label}] skipped resize to {W}x{H}", Label, w, h);
                return;
            }

            if (!force && User32.GetWindowRect(_child, out var r))
            {
                // The child's rect is in screen coords, but width/height are
                // what we care about — no drift means nothing to do.
                if (r.Width == w && r.Height == h) return;
            }

            try
            {
                User32.SetWindowPos(_child, IntPtr.Zero, 0, 0, w, h,
                    User32.SWP_NOZORDER | User32.SWP_NOACTIVATE);
            }
            catch { }
        }

        private void StartWatchdog()
        {
            if (_watchdog is not null) return;
            _watchdog = new DispatcherTimer(
                TimeSpan.FromMilliseconds(250),
                DispatcherPriority.Background,
                (_, _) => ResizeChild(force: false),
                Dispatcher);
            _watchdog.Start();
        }

        private void StopWatchdog()
        {
            _watchdog?.Stop();
            _watchdog = null;
        }

        private static void EnsureContainerClassRegistered()
        {
            lock (_classLock)
            {
                if (_classRegistered) return;

                _classWndProc = User32.DefWindowProc;
                var wc = new User32.WNDCLASSEX
                {
                    cbSize        = (uint)Marshal.SizeOf<User32.WNDCLASSEX>(),
                    style         = 0,
                    lpfnWndProc   = _classWndProc,
                    hInstance     = User32.GetModuleHandle(null),
                    hbrBackground = User32.GetStockObject(User32.BLACK_BRUSH),
                    lpszClassName = ContainerClassName,
                };
                User32.RegisterClassEx(ref wc);
                // If registration failed (e.g. class already exists from a
                // previous app lifetime in the same process), CreateWindowEx
                // will still succeed with the existing class — treat as ok.
                _classRegistered = true;
            }
        }
    }
}