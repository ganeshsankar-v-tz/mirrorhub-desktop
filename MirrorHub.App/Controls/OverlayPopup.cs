using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using MirrorHub.App.Interop;

namespace MirrorHub.App.Controls;

/// <summary>Which corner of the anchor an <see cref="OverlayPopup"/> sits in.</summary>
public enum OverlayAnchor
{
    /// <summary>Centred along the bottom edge — the tile control pill.</summary>
    BottomCenter,

    /// <summary>Bottom-right — the floating fullscreen bar and the toasts.</summary>
    BottomRight,
}

/// <summary>
/// An overlay that is actually on top of the mirrors.
///
/// Every mirror is an scrcpy window owned by another process, embedded through
/// <see cref="MirrorHost"/>'s <c>HwndHost</c>. A child HWND is composited by
/// the window manager *above* everything WPF draws in the same window — the
/// airspace rule — so WPF content placed over a mirror is not merely behind it,
/// it is unreachable: invisible, and not hit-testable either.
///
/// That is what made the record, pause and timer controls impossible to use.
/// The tile's control pill and the floating fullscreen bar were both plain WPF
/// elements sitting over the video, so from the moment scrcpy's window
/// appeared, pressing them was not something the user could do. In fullscreen
/// it was worse than a nuisance: the toolbar and sidebar are hidden there, so
/// the floating bar was the only remaining way to stop a recording, and it was
/// underneath the very thing it floated over.
///
/// A <see cref="Popup"/> is the one WPF construct that escapes this, because it
/// is hosted in its own top-level window rather than in the owner's client
/// area. The rest of this class is the bookkeeping that a separate window
/// implies: it has to be told to follow the thing it is anchored to, and to get
/// out of the way when that thing is off-screen or the application is not in
/// front — none of which a plain in-tree overlay ever had to think about.
/// </summary>
public sealed class OverlayPopup : Popup
{
    public static readonly DependencyProperty AnchorProperty =
        DependencyProperty.Register(
            nameof(Anchor), typeof(OverlayAnchor), typeof(OverlayPopup),
            new PropertyMetadata(OverlayAnchor.BottomCenter, OnPlacementChanged));

    public static readonly DependencyProperty AnchorMarginProperty =
        DependencyProperty.Register(
            nameof(AnchorMargin), typeof(double), typeof(OverlayPopup),
            new PropertyMetadata(10.0, OnPlacementChanged));

    public static readonly DependencyProperty ShowOverlayProperty =
        DependencyProperty.Register(
            nameof(ShowOverlay), typeof(bool), typeof(OverlayPopup),
            new PropertyMetadata(false, OnShowOverlayChanged));

    /// <summary>Which edge of <see cref="Popup.PlacementTarget"/> to sit against.</summary>
    public OverlayAnchor Anchor
    {
        get => (OverlayAnchor)GetValue(AnchorProperty);
        set => SetValue(AnchorProperty, value);
    }

    /// <summary>
    /// Gap between the popup window and the anchored edges, in device-independent
    /// pixels. Content that casts a shadow needs slack around it so the shadow is
    /// not clipped by the popup window, and that slack is part of the popup —
    /// so such content sets a negative margin here to cancel it out.
    /// </summary>
    public double AnchorMargin
    {
        get => (double)GetValue(AnchorMarginProperty);
        set => SetValue(AnchorMarginProperty, value);
    }

    /// <summary>
    /// Whether the caller wants this overlay shown. Distinct from
    /// <see cref="Popup.IsOpen"/>, which also reflects whether showing it right
    /// now would make sense — the window may be minimised, behind another
    /// application, or the anchor scrolled out of sight.
    /// </summary>
    public bool ShowOverlay
    {
        get => (bool)GetValue(ShowOverlayProperty);
        set => SetValue(ShowOverlayProperty, value);
    }

    private Window? _window;
    private FrameworkElement? _target;
    private bool _tracking;
    private Point _lastOrigin = new(double.NaN, double.NaN);

    public OverlayPopup()
    {
        // AllowsTransparency is what makes the popup window layered, so the
        // rounded corners and the shadow read as an overlay rather than as a
        // rectangle of theme colour pasted over the video.
        AllowsTransparency = true;

        // Never dismissed by clicking elsewhere: this is chrome, not a menu.
        StaysOpen = true;

        // A separate window that takes focus would pull the keyboard away from
        // whichever mirror the user is typing into, every time it appeared.
        Focusable = false;

        PopupAnimation = PopupAnimation.None;
        Placement = PlacementMode.Custom;
        CustomPopupPlacementCallback = Place;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private static void OnShowOverlayChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((OverlayPopup)d).Sync();

    private static void OnPlacementChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((OverlayPopup)d).Reposition();

    // ----- Attaching to the window and the anchor ---------------------------

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Tiles move between the grid, a tab, the filmstrip and the fullscreen
        // host, which unloads and reloads them — so the window and the anchor
        // are resolved on every load rather than once.
        var window = Window.GetWindow(this);
        if (!ReferenceEquals(window, _window))
        {
            DetachWindow();
            _window = window;
            if (_window is not null)
            {
                _window.LocationChanged += OnWindowChanged;
                _window.SizeChanged += OnWindowChanged;
                _window.StateChanged += OnWindowChanged;
                _window.Activated += OnWindowChanged;
                _window.Deactivated += OnWindowChanged;
                _window.Closed += OnWindowChanged;
            }
        }

        if (!ReferenceEquals(PlacementTarget, _target))
        {
            StopTracking();
            if (_target is not null) _target.IsVisibleChanged -= OnTargetVisibilityChanged;
            _target = PlacementTarget as FrameworkElement;
            if (_target is not null) _target.IsVisibleChanged += OnTargetVisibilityChanged;
        }

        Sync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopTracking();
        IsOpen = false;

        // A tile that is closed for good would otherwise leave its handlers on
        // the window. Reparenting also unloads, and OnLoaded hooks again.
        DetachWindow();
    }

    private void DetachWindow()
    {
        if (_window is null) return;
        _window.LocationChanged -= OnWindowChanged;
        _window.SizeChanged -= OnWindowChanged;
        _window.StateChanged -= OnWindowChanged;
        _window.Activated -= OnWindowChanged;
        _window.Deactivated -= OnWindowChanged;
        _window.Closed -= OnWindowChanged;
        _window = null;
    }

    private void OnWindowChanged(object? sender, EventArgs e) => Sync();

    private void OnTargetVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => Sync();

    // ----- Open / close -----------------------------------------------------

    /// <summary>
    /// Opens or closes the popup to match <see cref="ShowOverlay"/> and whether
    /// showing it would currently be right, and re-anchors it when it stays open.
    /// </summary>
    private void Sync()
    {
        var ok = ShowOverlay && IsLoaded && CanShow();

        if (ok)
        {
            if (!IsOpen)
            {
                IsOpen = true;
                StartTracking();
            }
            Reposition();
        }
        else if (IsOpen)
        {
            StopTracking();
            IsOpen = false;
        }
    }

    private bool CanShow()
    {
        if (_target is null || !_target.IsVisible) return false;
        if (_window is null || !_window.IsVisible) return false;
        if (_window.WindowState == WindowState.Minimized) return false;

        return IsAnchorOnScreen() && NothingIsCoveringTheAnchor();
    }

    /// <summary>
    /// Whether MirrorHub is what is actually drawn where this overlay would go.
    ///
    /// A popup window floats above other applications, so it has to stand down
    /// when MirrorHub is behind one. The obvious test — is the window active —
    /// is wrong here: starting a mirror hands the foreground to scrcpy's own
    /// window for the moment before it is reparented into a tile, and the WPF
    /// window is left reporting itself inactive while filling the screen. Every
    /// overlay disappeared at exactly the moment a mirror appeared.
    ///
    /// Asking the window manager what is on top at the point in question
    /// survives that, and answers the real question rather than a proxy for it.
    /// </summary>
    private bool NothingIsCoveringTheAnchor()
    {
        if (_window is null || _target is null) return false;

        try
        {
            var mine = new WindowInteropHelper(_window).Handle;
            if (mine == IntPtr.Zero) return false;

            var centre = _target.PointToScreen(
                new Point(_target.ActualWidth / 2, _target.ActualHeight / 2));
            var probe = new User32.POINT { X = (int)centre.X, Y = (int)centre.Y };

            var hit = User32.WindowFromPoint(probe);
            if (hit == IntPtr.Zero) return false;

            // The embedded scrcpy window is a grandchild of ours, so the root
            // is what matters rather than the window immediately under the
            // point. Our own overlays are separate top-level windows owned by
            // the main one, and count as us.
            var root = User32.GetAncestor(hit, User32.GA_ROOT);
            return root == mine || User32.GetWindow(root, User32.GW_OWNER) == mine;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the anchor is still somewhere the user can see.
    ///
    /// A tile scrolled out of the grid, or sitting on a tab that is not
    /// selected, is laid out but off-stage. Its overlay would otherwise be
    /// drawn at that off-stage position — which, for a popup, means floating
    /// over whatever happens to be next to the window. It matters because a
    /// recording pins the pill open whether or not anyone is pointing at it.
    /// </summary>
    private bool IsAnchorOnScreen()
    {
        if (_target is null || _window is null) return false;
        if (_target.ActualWidth <= 0 || _target.ActualHeight <= 0) return false;

        try
        {
            var transform = _target.TransformToAncestor(_window);
            var bounds = transform.TransformBounds(
                new Rect(0, 0, _target.ActualWidth, _target.ActualHeight));

            var window = new Rect(0, 0, _window.ActualWidth, _window.ActualHeight);
            bounds.Intersect(window);

            // Partly visible is fine; a sliver is not worth an overlay.
            return bounds is { Width: > 40, Height: > 40 };
        }
        catch (InvalidOperationException)
        {
            // Not connected to the window's visual tree (mid-reparent).
            return false;
        }
    }

    // ----- Following the anchor ---------------------------------------------

    /// <summary>
    /// A popup is positioned once, when it opens. Everything that moves the
    /// anchor afterwards — the window being dragged or resized, the grid
    /// scrolling, a tile being reordered — has to push it again, and only
    /// <c>LayoutUpdated</c> covers the last of those. It fires for every layout
    /// pass anywhere in the window, so it is subscribed to only while open and
    /// does nothing unless the anchor has actually moved.
    /// </summary>
    private void StartTracking()
    {
        if (_tracking || _target is null) return;
        _target.LayoutUpdated += OnLayoutUpdated;
        _tracking = true;
        _lastOrigin = new Point(double.NaN, double.NaN);
    }

    private void StopTracking()
    {
        if (!_tracking || _target is null) return;
        _target.LayoutUpdated -= OnLayoutUpdated;
        _tracking = false;
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (!IsOpen || _target is null) return;

        if (!_target.IsVisible || !IsAnchorOnScreen())
        {
            Sync();
            return;
        }

        Point origin;
        try { origin = _target.PointToScreen(new Point(0, 0)); }
        catch (InvalidOperationException) { return; }

        if (origin == _lastOrigin) return;
        _lastOrigin = origin;
        Reposition();
    }

    /// <summary>
    /// Re-runs the placement callback. Nudging an offset is the only public way
    /// to ask a popup to reconsider where it sits; closing and reopening it
    /// flickers and steals the mouse-over that may be keeping it up.
    /// </summary>
    private void Reposition()
    {
        if (!IsOpen) return;
        var offset = HorizontalOffset;
        HorizontalOffset = offset + 1;
        HorizontalOffset = offset;
    }

    private CustomPopupPlacement[] Place(Size popupSize, Size targetSize, Point offset)
    {
        var margin = AnchorMargin;

        var x = Anchor == OverlayAnchor.BottomRight
            ? targetSize.Width - popupSize.Width - margin
            : (targetSize.Width - popupSize.Width) / 2;

        var y = targetSize.Height - popupSize.Height - margin;

        return new[] { new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.None) };
    }
}
