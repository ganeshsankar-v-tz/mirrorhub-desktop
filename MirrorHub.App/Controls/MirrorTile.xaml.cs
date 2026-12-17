using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MirrorHub.Core.Models;
using MirrorHub.Core.Access;
using MirrorHub.Core.Scrcpy;

namespace MirrorHub.App.Controls;

/// <summary>
/// Why a tile is asking to be closed. The two cases are handled differently:
/// a user pressing the close button on a recording tile is worth a confirm,
/// whereas scrcpy dying on its own is not something to interrogate them about.
/// </summary>
/// <summary>
/// What a tile is currently showing, beneath whatever overlays are up.
///
/// These were implicit before: each failure path set a headline, a colour and
/// a dot by hand, and no two agreed on what recovery looked like. Naming them
/// is what makes "every state has a way out" checkable rather than aspirational.
/// </summary>
public enum TileState
{
    /// <summary>scrcpy has been launched; no video yet.</summary>
    Starting,

    /// <summary>Video is on screen. The only state with no panel at all.</summary>
    Live,

    /// <summary>Started, but has taken long enough that something is wrong.</summary>
    Stalled,

    /// <summary>It failed, and there is a reason worth reading.</summary>
    Failed,

    /// <summary>The mirror ended on its own, with nothing to report.</summary>
    Disconnected,
}

/// <summary>
/// Why a tile is going away.
///
/// There is exactly one reason, and that is the point. This enum used to have
/// a second, ProcessExited, raised when scrcpy quit on its own with nothing to
/// report - which meant a mirror dying (cable pulled, device locked, scrcpy
/// gone quietly) deleted its own tile, and the grid lost a device with nothing
/// left on screen to say what had happened.
///
/// A tile is now removed only because someone asked for it to be. Adding a
/// member here is the visible act of reintroducing that behaviour, and
/// ATileIsOnlyEverClosedBecauseSomeoneAskedFor it fails when you do.
/// </summary>
public enum TileCloseReason
{
    /// <summary>The user pressed the tile's close button.</summary>
    UserRequested,
}

public partial class MirrorTile : UserControl
{
    // Android KeyEvent codes.
    private const int KEYCODE_HOME       = 3;
    private const int KEYCODE_BACK       = 4;
    private const int KEYCODE_VOLUME_UP  = 24;
    private const int KEYCODE_VOLUME_DN  = 25;
    private const int KEYCODE_POWER      = 26;
    private const int KEYCODE_APP_SWITCH = 187;

    public string Serial { get; }
    private readonly string? _model;
    public event Action<MirrorTile, TileCloseReason>? CloseRequested;

    /// <summary>The user asked to start this mirror again from a failed tile.</summary>
    public event Action<MirrorTile>? RetryRequested;

    /// <summary>
    /// Set once this tile is on its way out, so a process exiting as a result
    /// of the user's own close does not repaint the tile as a failure on the
    /// way past.
    /// </summary>
    private bool _closing;

    /// <summary>What the tile is showing. See <see cref="ShowState"/>.</summary>
    public TileState State { get; private set; } = TileState.Starting;
    public event Action<MirrorTile>? FullscreenToggleRequested;

    private ScrcpyProcess? _process;
    private Action<IntPtr>? _onWindowReady;
    private Action<string>? _onErrorReceived;
    private Action? _onExited;
    private Action? _onWindowTimedOut;
    private bool _windowReady;

    public MirrorTile(string serial, string title)
    {
        InitializeComponent();
        Serial = serial;
        _model = title;
        TitleText.Text = title;
        SubtitleText.Text = serial;

        // The pill anchors to the video, not to the tile: the header is chrome
        // the pill should never sit over.
        PillPopup.PlacementTarget = VideoBody;

        ApplyIdentity();
        UpdateAudioButton();
        UpdateViewOnlyButton();
        UpdateUiForState();

        // Subtle fade+slide entrance so newly added tiles feel placed, not dropped.
        Loaded += PlayEntranceAnimation;
        SizeChanged += OnTileSizeChanged;

        // Held as a field so the same delegate can be unsubscribed: a tile is
        // unloaded and reloaded every time it moves between the grid, a tab and
        // the fullscreen host.
        _pointerHandler = OnPointerMoved;
        Loaded += (_, _) => PointerWatch.Subscribe(_pointerHandler);
        Unloaded += (_, _) =>
        {
            PointerWatch.Unsubscribe(_pointerHandler);
            _pointerInside = false;
            UpdateControlPill();
        };
    }

    private readonly Action<Point> _pointerHandler;

    private void PlayEntranceAnimation(object sender, RoutedEventArgs e)
    {
        Loaded -= PlayEntranceAnimation;
        var translate = new TranslateTransform(0, 8);
        RenderTransform = translate;
        Opacity = 0;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        // Through Motion, which applies the destination when motion is off.
        // Opacity was being set to 0 above and then animated back up, so
        // skipping the animation naively would have left every tile invisible.
        Motion.Animate(this, OpacityProperty, 0, 1, Motion.Fast, ease);
        Motion.Animate(translate, TranslateTransform.YProperty, 8, 0, Motion.Normal, ease);
    }

    public void Attach(ScrcpyProcess process)
    {
        Detach();
        _process = process;
        _windowReady = false;
        Host.Attach(process);

        _onWindowReady = _ => Dispatcher.Invoke(MarkWindowReady);
        _onErrorReceived = line => Dispatcher.Invoke(() =>
        {
            // scrcpy logs its progress (INFO lines) on stderr too, so keep the
            // placeholder as a progress readout but don't downgrade a tile that
            // is already showing video.
            if (_windowReady) return;

            // Only genuine trouble changes the headline and the status dot.
            // Everything else stays "Starting mirror…" with the raw line as a
            // quiet subtitle — a normal start emits half a dozen INFO lines,
            // and showing each one in amber made every launch look broken.
            var isProblem = LooksLikeProblem(line);

            PlaceholderDetail.Text = line;
            PlaceholderDetail.Visibility = Visibility.Visible;

            // A problem reported while starting is not yet a failure: scrcpy
            // recovers from plenty of them. Stalled says "something is wrong"
            // and offers the way out, without claiming the start is over.
            ShowState(
                isProblem ? TileState.Stalled : TileState.Starting,
                isProblem ? "Problem starting mirror" : "Starting mirror…",
                line);
        });
        _onWindowTimedOut = () => Dispatcher.Invoke(() =>
        {
            if (_windowReady) return;
            // This used to end with "Close this tile and start the mirror
            // again", which is a button's job, not a sentence's.
            ShowState(
                TileState.Stalled,
                "scrcpy is running, but its window never appeared",
                "Retrying usually clears this.");
        });
        _onExited = () => Dispatcher.Invoke(() =>
        {
            // The user is already on their way out; do not repaint the tile
            // as a failure on the way past.
            if (_closing) return;

            var reason = SummariseExit(process);

            if (reason is null)
            {
                // This used to close the tile. A mirror that dies on its own -
                // cable pulled, device locked, scrcpy gone quietly - would
                // make its tile evaporate, and the grid silently lost a device
                // with nothing left to say what had happened or to start it
                // again. The tile stays and offers Retry.
                ShowState(
                    TileState.Disconnected,
                    "The mirror stopped",
                    "scrcpy exited without reporting a reason.");
                return;
            }

            ShowState(TileState.Failed, "The mirror could not start", reason);
        });

        // Subscribe before probing the handle so a window that becomes ready
        // right now can't slip through the gap and leave the tile stuck on its
        // placeholder forever.
        process.WindowReady += _onWindowReady;
        process.ErrorReceived += _onErrorReceived;
        process.Exited += _onExited;
        process.WindowSearchTimedOut += _onWindowTimedOut;

        if (process.WindowHandle != IntPtr.Zero) MarkWindowReady();
    }

    private void MarkWindowReady()
    {
        _windowReady = true;
        ShowState(TileState.Live);
    }

    /// <summary>
    /// The single place a tile's state is applied.
    ///
    /// Each failure path used to set its own headline, colour and dot by hand,
    /// and they did not agree: one told the user to close the tile and start
    /// again, another offered nothing at all, and a third closed the tile out
    /// from under them. Routing every one through here is what makes the rule
    /// "every state has a way out, and the tile never vanishes on failure"
    /// something the code enforces rather than something the comments claim.
    /// </summary>
    /// <param name="detail">
    /// Secondary line. scrcpy's own chatter during a start, the exit reason
    /// afterwards. Quiet and monospaced: it is evidence, not the headline.
    /// </param>
    private void ShowState(TileState state, string? headline = null, string? detail = null)
    {
        State = state;

        if (state == TileState.Live)
        {
            PlaceholderPanel.Visibility = Visibility.Collapsed;
            StateActions.Visibility = Visibility.Collapsed;
            StatusDot.Fill = (Brush)FindResource("StatusSuccessIndicator");
            ApplyIdentity();
            return;
        }

        PlaceholderPanel.Visibility = Visibility.Visible;

        var (dot, glyph, spins, canRetry, fallback) = state switch
        {
            TileState.Starting     => ("Fg2",    "IconSync",    true,  false, "Starting mirror…"),
            TileState.Stalled      => ("Warn",   "IconWarning", false, true,  "This is taking longer than it should"),
            TileState.Failed       => ("Danger", "IconWarning", false, true,  "The mirror could not start"),
            TileState.Disconnected => ("Fg2",    "IconPhone",   false, true,  "The mirror stopped"),
            _                      => ("Fg2",    "IconSync",    true,  false, "Starting mirror…"),
        };

        StatusDot.Fill = (Brush)FindResource(dot);
        StateGlyph.Text = (string)FindResource(glyph);
        StateGlyph.Foreground = (Brush)FindResource(state == TileState.Starting ? "Muted" : dot);

        Placeholder.Text = headline ?? fallback;
        Placeholder.Foreground = (Brush)FindResource(
            state == TileState.Starting ? "Fg2" : dot);

        if (string.IsNullOrWhiteSpace(detail))
        {
            PlaceholderDetail.Visibility = Visibility.Collapsed;
        }
        else
        {
            PlaceholderDetail.Text = detail;
            PlaceholderDetail.Visibility = Visibility.Visible;
        }

        StateActions.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;

        // Spinning while nothing is happening is a lie about progress.
        if (spins) StartSpin(); else StopSpin();

        // The state belongs in the announcement, not only in the colour of a
        // 7px dot. A screen reader gets no other signal that this tile failed.
        ApplyIdentity();
    }

    /// <summary>The word for a state. Never the colour alone.</summary>
    private static string StateWord(TileState state) => state switch
    {
        TileState.Starting => "starting",
        TileState.Live => "mirroring",
        TileState.Stalled => "stalled",
        TileState.Failed => "failed",
        TileState.Disconnected => "stopped",
        _ => "unknown",
    };

    /// <summary>
    /// Spins the waiting glyph.
    ///
    /// The RotateTransform has been sitting in this control's markup since it
    /// was written, and nothing ever animated it: the "spinner" was a static
    /// glyph. It also rotated about (0,0), the glyph's top-left corner, which
    /// would have swung it in a circle rather than spun it in place.
    /// </summary>
    private void StartSpin()
    {
        // Slow enough to read as "working", not as "frantic"; still when the
        // user has asked for no motion, which is why the placeholder also says
        // what it is doing in words.
        Motion.Spin(SpinTransform);
    }

    private void StopSpin()
    {
        Motion.StopSpin(SpinTransform);
    }

    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        ShowState(TileState.Starting, "Starting mirror…");
        RetryRequested?.Invoke(this);
    }

    /// <summary>
    /// Builds a readable reason for a scrcpy exit, or null when there is
    /// nothing worth showing. Both streams are consulted — scrcpy puts most of
    /// its own diagnostics on stdout — and pure progress noise (the adb server
    /// push, the banner) is dropped so the tile shows the actual cause.
    /// </summary>
    private string? SummariseExit(ScrcpyProcess process)
    {
        var lines = (process.StdErr + "\n" + process.StdOut)
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !IsExitNoise(l))
            .ToList();

        var notable = lines.Where(l =>
            l.Contains("ERROR", StringComparison.OrdinalIgnoreCase) ||
            l.Contains("WARN", StringComparison.OrdinalIgnoreCase) ||
            l.Contains("Exception", StringComparison.Ordinal)).ToList();
        var detail = string.Join("\n", (notable.Count > 0 ? notable : lines).TakeLast(6));

        var code = process.ExitCode;
        var header = _windowReady
            ? $"Mirroring ended — scrcpy exited{CodeSuffix(code)}."
            : $"scrcpy exited before the screen appeared{CodeSuffix(code)}.";

        if (detail.Length == 0)
            return _windowReady ? header : null;

        return header + "\n\n" + detail;
    }

    private static string CodeSuffix(int? code)
        => code is null ? "" : $" (code {code})";

    /// <summary>
    /// Whether a scrcpy output line is something the user should worry about.
    /// scrcpy tags its own severity, so this trusts that rather than guessing.
    /// </summary>
    private static bool LooksLikeProblem(string line)
        => line.Contains("ERROR", StringComparison.OrdinalIgnoreCase)
        || line.Contains("WARN", StringComparison.OrdinalIgnoreCase)
        || line.Contains("Exception", StringComparison.Ordinal)
        || line.Contains("failed", StringComparison.OrdinalIgnoreCase);

    private static bool IsExitNoise(string line)
        => line.Contains("file pushed", StringComparison.Ordinal)
        || line.Contains("files pushed", StringComparison.Ordinal)
        || line.StartsWith("scrcpy ", StringComparison.Ordinal)
        || line.StartsWith("INFO: ADB device found", StringComparison.Ordinal)
        || line.StartsWith("-->", StringComparison.Ordinal);

    public void Detach()
    {
        if (_process is not null)
        {
            if (_onWindowReady is not null) _process.WindowReady -= _onWindowReady;
            if (_onErrorReceived is not null) _process.ErrorReceived -= _onErrorReceived;
            if (_onExited is not null) _process.Exited -= _onExited;
            if (_onWindowTimedOut is not null) _process.WindowSearchTimedOut -= _onWindowTimedOut;
        }
        _onWindowReady = null;
        _onErrorReceived = null;
        _onExited = null;
        _onWindowTimedOut = null;
        _windowReady = false;

        Host.Detach();
        _process = null;
    }

    /// <summary>
    /// Shows a message over the video area — used to explain what the tile is
    /// waiting for (e.g. a restart) instead of leaving raw scrcpy output there.
    /// </summary>
    public void ShowPlaceholder(string text, bool warn)
    {
        Placeholder.Text = text;
        Placeholder.Foreground = (Brush)FindResource(warn ? "Warn" : "Fg2");
        // Stale scrcpy chatter from the previous attempt would be misleading
        // next to a fresh message.
        PlaceholderDetail.Visibility = Visibility.Collapsed;
        PlaceholderPanel.Visibility = Visibility.Visible;
        StatusDot.Fill = (Brush)FindResource(warn ? "Warn" : "Fg2");
    }

    /// <summary>Header text currently shown: alias, else model, else serial.</summary>
    public string Title => TitleText.Text;

    /// <summary>Refresh the header text (e.g. after a device alias changes).</summary>
    public void SetTitle(string title) => TitleText.Text = title;

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        _closing = true;
        CloseRequested?.Invoke(this, TileCloseReason.UserRequested);
    }

    private void OnFullscreenClick(object sender, RoutedEventArgs e)
        => FullscreenToggleRequested?.Invoke(this);

    private void OnBodyMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            FullscreenToggleRequested?.Invoke(this);
            e.Handled = true;
        }
    }

    /// <summary>Called by MainWindow to keep the button's icon in sync.</summary>
    public void SetFullscreenIcon(bool isFullscreen)
    {
        FullscreenBtn.Content = FindResource(isFullscreen ? "IconExitFullscreen" : "IconFullscreen");
        FullscreenBtn.ToolTip = isFullscreen ? "Restore (Esc)" : "Expand (double-click video)";
    }

    // --- Toolbar handlers ---

    /// <summary>The window hosting this tile, when it is the main one.</summary>
    private Views.MainWindow? HostWindow => Window.GetWindow(this) as Views.MainWindow;

    private async void OnScreenshot(object sender, RoutedEventArgs e)
    {
        var path = App.MainVm.BuildScreenshotPath(Serial, _model);
        try
        {
            await App.MainVm.ScreenshotAsync(Serial, path);

            // Reported in the status bar with a reveal button rather than
            // opening Explorer outright: screenshotting four devices used to
            // throw four windows in front of the mirrors.
            HostWindow?.NotifyFileSaved(
                $"Screenshot saved: {Path.GetFileName(path)}", path);
        }
        catch (Exception ex)
        {
            // Previously swallowed, so a failed screenshot looked identical to
            // a successful one that simply hadn't opened a window yet.
            Serilog.Log.Warning(ex, "Screenshot failed for {Serial}", Serial);
            HostWindow?.NotifyFailure($"Screenshot failed: {ex.Message}");
        }
    }

    // ----- Narrow-tile overflow -----

    /// <summary>
    /// Below this width the second toolbar row moves into the overflow menu.
    /// Row 2 holds six controls plus a separator at ~30px each, and the tile's
    /// own margins take another 24 — so under roughly this width they stop
    /// being comfortably clickable.
    ///
    /// The tile's MinWidth was lowered to 240 to let this engage at all: at a
    /// fixed six columns on a 1080p display each tile gets about 270px, and a
    /// 300px minimum simply clipped them instead of letting them adapt.
    /// </summary>
    private const double NavRowMinWidth = 300;

    private void OnTileSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        ApplyCompactLayout(e.NewSize.Width);
    }

    private void ApplyCompactLayout(double width)
    {
        var compact = width > 0 && width < NavRowMinWidth;

        // The defined collapse order. Group 2 - the device's own keys - folds
        // into the overflow menu first, because every one of them has a
        // hardware equivalent the user can still press. Group 1 never
        // collapses: losing the way to stop a recording you started is not a
        // trade worth making for a narrower tile.
        NavRow.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        NavSeparator.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        OverflowBtn.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// The header is one line now, so the serial is no longer drawn. It is
    /// still the tooltip and still part of the tile's accessible name: an
    /// opaque string nobody reads twice, one hover away rather than occupying
    /// a permanent row on every tile in the grid.
    /// </summary>
    private void ApplyIdentity()
    {
        var title = TitleText.Text;
        var detail = SubtitleText.Text;

        var full = string.IsNullOrWhiteSpace(detail) ? title : $"{title} - {detail}";

        // A failed tile is red and nothing else. The word goes in the name so
        // it survives greyscale, forced colours and having no eyes on it.
        if (State != TileState.Live) full += $", {StateWord(State)}";

        TitleText.ToolTip = full;
        AutomationProperties.SetName(this, full);
    }

    // ----- The pill's reveal -------------------------------------------------

    /// <summary>
    /// True while something in this tile must stay visible regardless of the
    /// pointer - currently, a recording in progress.
    ///
    /// A recording indicator that hides itself is how people end up with an
    /// hour of footage they did not know they were taking.
    /// </summary>
    private bool _pinned;

    /// <summary>
    /// True while the pointer or the keyboard is on the pill itself.
    ///
    /// The pill is in its own window now, so moving the pointer from the tile
    /// onto the pill takes it *out* of the tile as far as WPF is concerned:
    /// the tile's IsMouseOver goes false at the same moment the pill's goes
    /// true. Tracking both and re-evaluating once, after the dust settles, is
    /// what stops the pill from closing underneath the hand reaching for it.
    /// </summary>
    private bool _pillHovered;
    private bool _pillFocused;

    /// <summary>
    /// True while the pointer is within this tile according to the OS.
    ///
    /// Not the same question as IsMouseOver, and the difference is the whole
    /// reason the pill needed fixing twice. The mirror is another process's
    /// window sitting inside this one, and it swallows every mouse message that
    /// reaches it — so moving onto the video, the gesture that is supposed to
    /// bring the controls up, is exactly when WPF stops believing the pointer
    /// is here at all.
    /// </summary>
    private bool _pointerInside;

    /// <summary>Set while a re-evaluation is already queued for this tick.</summary>
    private bool _pillUpdateQueued;

    /// <summary>
    /// Shows or hides the control pill.
    ///
    /// Driven by the pointer <i>or</i> keyboard focus. Hover alone would make
    /// every control in here mouse-only, which is a worse defect than the
    /// clutter the pill was built to remove.
    /// </summary>
    private void UpdateControlPill()
    {
        // Deferred to the end of the current batch of input events. Crossing
        // the boundary between the tile and the pill raises a leave and an
        // enter, and acting on the first of those alone hides the pill mid-
        // gesture.
        if (_pillUpdateQueued) return;
        _pillUpdateQueued = true;

        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            _pillUpdateQueued = false;
            PillPopup.ShowOverlay = _pinned
                || _pointerInside || _pillHovered || _pillFocused
                || IsMouseOver || IsKeyboardFocusWithin;
        }));
    }

    private void OnTileMouseEnter(object sender, MouseEventArgs e) => UpdateControlPill();
    private void OnTileMouseLeave(object sender, MouseEventArgs e) => UpdateControlPill();

    /// <summary>
    /// Re-answers "is the pointer on this tile" from the OS position, because
    /// the mirror in the middle of it will not say.
    /// </summary>
    private void OnPointerMoved(Point screenPoint)
    {
        bool inside;
        try
        {
            var local = PointFromScreen(screenPoint);
            inside = local.X >= 0 && local.Y >= 0
                     && local.X <= ActualWidth && local.Y <= ActualHeight;
        }
        catch (InvalidOperationException)
        {
            // Not attached to a window right now — mid-reparent between the
            // grid, a tab and the fullscreen host.
            inside = false;
        }

        if (inside == _pointerInside) return;
        _pointerInside = inside;
        UpdateControlPill();
    }

    private void OnPillMouseEnter(object sender, MouseEventArgs e)
    {
        _pillHovered = true;
        UpdateControlPill();
    }

    private void OnPillMouseLeave(object sender, MouseEventArgs e)
    {
        _pillHovered = false;
        UpdateControlPill();
    }

    private void OnPillFocusChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // Raised both by the tile (header buttons) and by the pill. Only the
        // pill's own answer is worth remembering; the tile's is read live.
        if (ReferenceEquals(sender, ControlPill)) _pillFocused = ControlPill.IsKeyboardFocusWithin;
        UpdateControlPill();
    }

    // ----- Reaching the pill from the keyboard ------------------------------

    /// <summary>
    /// The pill's controls, in the order Tab should visit them.
    ///
    /// A popup lives in its own window, and Tab does not cross from one window
    /// into another — so without this the pill would open for a keyboard user
    /// and then refuse to be entered. Only what is actually on screen counts:
    /// the device keys fold into the overflow button on a narrow tile, and a
    /// hidden control is not a tab stop.
    /// </summary>
    private Control[] PillStops()
    {
        var all = new Control[]
        {
            RecordBtn, PauseBtn, ScreenshotBtn, ViewOnlyBtn, AudioBtn, ResolutionBtn,
            HomeBtn, BackBtn, RecentsBtn, VolDownBtn, VolUpBtn, PowerBtn, OverflowBtn,
        };

        return all.Where(c => c.IsVisible && c.IsEnabled).ToArray();
    }

    /// <summary>Tab off the last header control steps into the pill.</summary>
    private void OnHeaderPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        if (!PillPopup.IsOpen) return;

        var stops = PillStops();
        if (stops.Length == 0) return;

        stops[0].Focus();
        e.Handled = true;
    }

    /// <summary>
    /// Tab within the pill, and back out of it at either end.
    ///
    /// Leaving is the part that matters: a set of controls Tab can enter but
    /// not leave is a keyboard trap, which is worse than the unreachable pill
    /// this replaced. Both ends hand focus back to the tile's own close button
    /// — forwards, by asking it for whatever follows it.
    /// </summary>
    private void OnPillPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab) return;

        var stops = PillStops();
        var index = Array.FindIndex(stops, c => c.IsKeyboardFocusWithin);
        if (index < 0) return;

        var back = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var next = index + (back ? -1 : 1);

        if (next >= 0 && next < stops.Length) stops[next].Focus();
        else if (back) CloseBtn.Focus();
        else CloseBtn.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));

        e.Handled = true;
    }

    private void OnOverflowClick(object sender, RoutedEventArgs e)
    {
        if (OverflowBtn.ContextMenu is null) return;
        OverflowBtn.ContextMenu.PlacementTarget = OverflowBtn;
        OverflowBtn.ContextMenu.IsOpen = true;
    }

    // ----- View-only (input lock) -----

    /// <summary>
    /// Stops this tile passing clicks and keys to the phone, by restarting the
    /// mirror with scrcpy's --no-control. Useful when a device is mid-test or
    /// on display and a stray click would interfere — previously the only way
    /// to get that was to not touch the tile and hope.
    /// </summary>
    private void OnViewOnlyToggle(object sender, RoutedEventArgs e)
    {
        var controlEnabled = !App.MainVm.IsControlEnabled(Serial);
        App.MainVm.SetSessionControl(Serial, controlEnabled);
        UpdateViewOnlyButton();

        try
        {
            Detach();
            ShowPlaceholder(controlEnabled
                ? "Restarting with input enabled…"
                : "Restarting as view-only…", warn: false);
            Attach(App.MainVm.RestartMirror(Serial));
        }
        catch (Exception ex)
        {
            ShowPlaceholder("Could not change input mode: " + ex.Message, warn: true);
        }
    }

    private void UpdateViewOnlyButton()
    {
        var controlEnabled = App.MainVm.IsControlEnabled(Serial);

        // Locked is the state worth shouting about, so it gets the warning
        // colour: a tile that silently ignores clicks is otherwise
        // indistinguishable from a frozen one.
        ViewOnlyBtn.Content = FindResource(controlEnabled ? "IconUnlock" : "IconLock");
        ViewOnlyBtn.Foreground = (Brush)FindResource(controlEnabled ? "Fg" : "Warn");
        ViewOnlyBtn.ToolTip = controlEnabled
            ? "View only — ignore clicks and keys (restarts the mirror)"
            : "Allow input again (restarts the mirror)";
        System.Windows.Automation.AutomationProperties.SetName(
            ViewOnlyBtn,
            controlEnabled ? "Lock input to this device" : "Unlock input to this device");

        SubtitleText.Text = controlEnabled ? Serial : Serial + "  ·  view only";
        ApplyIdentity();
    }

    // ----- Per-device audio -----

    /// <summary>
    /// Mutes or unmutes this device. scrcpy fixes audio forwarding when the
    /// session starts, so this restarts the mirror — the same trade the
    /// resolution picker below makes, and the tooltip says so.
    ///
    /// Without it, the only audio control was global: mirroring four phones
    /// meant four simultaneous audio streams and no way to silence one.
    /// </summary>
    private void OnAudioToggle(object sender, RoutedEventArgs e)
    {
        var enabled = !App.MainVm.IsAudioEnabled(Serial);
        App.MainVm.SetSessionAudio(Serial, enabled);
        UpdateAudioButton();

        try
        {
            Detach();
            ShowPlaceholder(enabled ? "Restarting with audio…" : "Restarting muted…", warn: false);
            Attach(App.MainVm.RestartMirror(Serial));
        }
        catch (Exception ex)
        {
            ShowPlaceholder("Could not change audio: " + ex.Message, warn: true);
        }
    }

    private void UpdateAudioButton()
    {
        var enabled = App.MainVm.IsAudioEnabled(Serial);

        AudioBtn.Content = FindResource(enabled ? "IconSpeaker" : "IconMute");
        AudioBtn.Foreground = (Brush)FindResource(enabled ? "Fg" : "Muted");
        AudioBtn.ToolTip = enabled
            ? "Mute this device (restarts the mirror)"
            : "Unmute this device (restarts the mirror)";
        System.Windows.Automation.AutomationProperties.SetName(
            AudioBtn, enabled ? "Mute this device" : "Unmute this device");
    }

    private void OnResolutionClick(object sender, RoutedEventArgs e)
    {
        if (ResolutionBtn.ContextMenu is null) return;
        ResolutionBtn.ContextMenu.PlacementTarget = ResolutionBtn;
        ResolutionBtn.ContextMenu.IsOpen = true;
    }

    private void OnResolutionPick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem mi) return;
        var maxSize = mi.Tag as string ?? "";

        // Skip the restart if we're already at the chosen size.
        var current = App.MainVm.GetSessionMaxSize(Serial) ?? "";
        if (string.Equals(current, maxSize, StringComparison.Ordinal))
            return;

        try
        {
            App.MainVm.SetSessionMaxSize(Serial, string.IsNullOrEmpty(maxSize) ? null : maxSize);

            // Detach so tile's event handlers unsubscribe from the doomed
            // process before it dies, then re-attach to the freshly started one.
            Detach();

            var proc = App.MainVm.RestartMirror(Serial);

            Placeholder.Text = string.IsNullOrEmpty(maxSize)
                ? "Restarting at device native…"
                : $"Restarting at {maxSize} px…";
            Placeholder.Foreground = (Brush)FindResource("TextSecondary");
            PlaceholderPanel.Visibility = Visibility.Visible;
            StatusDot.Fill = (Brush)FindResource("StatusWarningFg");

            Attach(proc);
        }
        catch (Exception ex)
        {
            Placeholder.Text = "Resolution change failed: " + ex.Message;
            Placeholder.Foreground = (Brush)FindResource("StatusDangerFg");
            PlaceholderPanel.Visibility = Visibility.Visible;
        }
    }

    private void OnPower(object sender, RoutedEventArgs e)   => SendKey(KEYCODE_POWER);
    private void OnHome(object sender, RoutedEventArgs e)    => SendKey(KEYCODE_HOME);
    private void OnBack(object sender, RoutedEventArgs e)    => SendKey(KEYCODE_BACK);
    private void OnRecents(object sender, RoutedEventArgs e) => SendKey(KEYCODE_APP_SWITCH);
    private void OnVolUp(object sender, RoutedEventArgs e)   => SendKey(KEYCODE_VOLUME_UP);
    private void OnVolDown(object sender, RoutedEventArgs e) => SendKey(KEYCODE_VOLUME_DN);

    /// <summary>
    /// Sends a device key from outside the tile — the Ctrl+Alt family, which
    /// is registered with the OS so it survives the phone having the keyboard.
    ///
    /// Routed through the same SendKey the pill's buttons use, so it honours
    /// Sync Controls: with that on, one press reaches every mirrored device,
    /// exactly as pressing the button does.
    /// </summary>
    public void SendKeycode(int keyCode) => SendKey(keyCode);

    private async void SendKey(int keyCode)
    {
        try
        {
            if (App.MainVm.SyncControlsEnabled)
            {
                await App.MainVm.BroadcastKeyEventAsync(keyCode);
            }
            else
            {
                await App.MainVm.KeyEventAsync(Serial, keyCode);
            }
        }
        catch { /* transient adb error, ignored */ }
    }

    // --- Recording session state ---

    private enum RecState { Idle, Recording, Paused }
    private RecState _recState = RecState.Idle;

    private DispatcherTimer? _timer;
    private DateTime _segmentStartUtc;
    private TimeSpan _accumulated = TimeSpan.Zero;
    private readonly List<string> _segments = new();
    private int _segmentIndex;

    private void OnRecordToggle(object sender, RoutedEventArgs e)
    {
        switch (_recState)
        {
            case RecState.Idle:
                StartRecording(freshSession: true);
                break;
            case RecState.Recording:
            case RecState.Paused:
                FinishSession();
                break;
        }
    }

    private void OnPauseResume(object sender, RoutedEventArgs e)
    {
        switch (_recState)
        {
            case RecState.Recording:
                // Pause: stop current segment; keep session
                StopCurrentSegment();
                _accumulated += DateTime.UtcNow - _segmentStartUtc;
                _timer?.Stop();
                _recState = RecState.Paused;
                UpdateUiForState();
                break;
            case RecState.Paused:
                // Resume: start a new segment
                StartRecording(freshSession: false);
                break;
        }
    }

    private void StartRecording(bool freshSession)
    {
        try
        {
            if (freshSession)
            {
                _segments.Clear();
                _segmentIndex = 0;
                _accumulated = TimeSpan.Zero;
            }
            _segmentIndex++;

            var basePath = App.MainVm.BuildRecordingPath(Serial, _model);
            var path = _segmentIndex == 1 && freshSession
                ? basePath
                : InsertPartSuffix(basePath, _segmentIndex);

            var rec = App.MainVm.StartRecording(Serial, path);
            _segments.Add(path);

            rec.Exited += () => Dispatcher.Invoke(() =>
            {
                // If exit was unexpected (not caused by us pausing/stopping),
                // finalize the whole session.
                if (_recState == RecState.Recording)
                    FinishSession();
            });

            _segmentStartUtc = DateTime.UtcNow;
            _timer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250),
                DispatcherPriority.Background, OnTimerTick, Dispatcher);
            _timer.Start();

            _recState = RecState.Recording;
            UpdateUiForState();
        }
        catch (Exception ex)
        {
            Placeholder.Text = "Recording failed: " + ex.Message;
            Placeholder.Foreground = (Brush)FindResource("StatusDangerFg");
            PlaceholderPanel.Visibility = Visibility.Visible;
            _recState = RecState.Idle;
            UpdateUiForState();
        }
    }

    private void StopCurrentSegment() => App.MainVm.StopRecording(Serial);

    /// <summary>True while this tile owns a recording session, running or paused.</summary>
    public bool IsRecording => _recState != RecState.Idle;

    /// <summary>
    /// Finalises an in-flight recording and waits for scrcpy to write the MP4
    /// trailer. Called when the tile is going away — closing it used to leave
    /// the headless recorder running with no timer, no stop button and no way
    /// to name the file, because the recorder is a separate process from the
    /// mirror that the tile was actually tearing down.
    ///
    /// Returns the files that make up the finished session, empty when nothing
    /// was recording.
    /// </summary>
    public async Task<IReadOnlyList<string>> FinishRecordingAsync()
    {
        if (_recState == RecState.Idle) return Array.Empty<string>();

        if (_recState == RecState.Recording)
            _accumulated += DateTime.UtcNow - _segmentStartUtc;

        _timer?.Stop();
        _recState = RecState.Idle;
        UpdateUiForState();

        // Awaited rather than fire-and-forget: the caller is about to remove
        // this tile (or close the app), and an unfinalised MP4 is unplayable.
        await App.MainVm.StopRecordingAsync(Serial);

        RememberSession();
        return _lastSessionFiles;
    }

    private void FinishSession()
    {
        if (_recState == RecState.Recording)
            _accumulated += DateTime.UtcNow - _segmentStartUtc;

        StopCurrentSegment();
        _timer?.Stop();
        _recState = RecState.Idle;
        UpdateUiForState();
        RememberSession();

        var firstExisting = _segments.FirstOrDefault(File.Exists);
        if (!string.IsNullOrEmpty(firstExisting))
        {
            var extra = _segments.Count > 1
            ? $" (+{_segments.Count - 1} more {(_segments.Count == 2 ? "segment" : "segments")})"
            : "";
            HostWindow?.NotifyFileSaved(
                $"Recording saved: {Path.GetFileName(firstExisting)}{extra}", firstExisting);
        }
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        var elapsed = _accumulated;
        if (_recState == RecState.Recording)
            elapsed += DateTime.UtcNow - _segmentStartUtc;
        TimerText.Text = elapsed.TotalHours >= 1
            ? elapsed.ToString(@"h\:mm\:ss")
            : elapsed.ToString(@"mm\:ss");
    }


    private void UpdateUiForState()
    {
        var recording = _recState == RecState.Recording;
        var paused    = _recState == RecState.Paused;
        var active    = recording || paused;


        RecordBtn.Content = FindResource(active ? "IconStop" : "IconRecord");
        RecordBtn.ToolTip = active
            ? "Stop recording"
                : "Start recording (saves MP4 to Videos\\MirrorHub)";
        RecordBtn.Foreground = active
            ? (Brush)FindResource("TextPrimary")
            : (Brush)FindResource("StatusDangerFg");

        PauseBtn.Visibility     = active ? Visibility.Visible : Visibility.Collapsed;
        TimerText.Visibility    = active ? Visibility.Visible : Visibility.Collapsed;
        RecordSeparator.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

        // While recording, the pill stops being a hover affordance. A
        // recording indicator you have to go looking for is how people end up
        // with an hour of footage they did not know they were taking.
        _pinned = active;
        UpdateControlPill();

        PauseBtn.Content = FindResource(paused ? "IconPlay" : "IconPause");
        PauseBtn.ToolTip = paused
            ? "Resume recording (new segment)"
            : "Pause recording (splits into segments)";
        TimerText.Foreground = paused
            ? (Brush)FindResource("TextSecondary")
            : (Brush)FindResource("StatusDangerFg");

        if (!active) TimerText.Text = "00:00";

        // The context menu is the same three controls without a pointer. It is
        // kept in step here rather than when it opens, so what it offers is
        // never a tick behind what the pill shows.
        RecordMenu.Header = active ? "Stop recording" : "Start recording";
        RecordMenu.IsEnabled = RecordBtn.IsEnabled;
        PauseMenu.Header = paused ? "Resume recording" : "Pause recording";
        PauseMenu.IsEnabled = active;
    }

    private static string InsertPartSuffix(string path, int part)
    {
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        return Path.Combine(dir, $"{name}_part{part}{ext}");
    }

    // ----- Tile reorder drag source -----

    public const string TileDragFormat = "MirrorHub.TileSerial";

    private Point? _dragStart;

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
    }

    private void OnHeaderMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is null || e.LeftButton != MouseButtonState.Pressed) return;

        var pos = e.GetPosition(this);
        var dx = Math.Abs(pos.X - _dragStart.Value.X);
        var dy = Math.Abs(pos.Y - _dragStart.Value.Y);
        if (dx < SystemParameters.MinimumHorizontalDragDistance &&
            dy < SystemParameters.MinimumVerticalDragDistance) return;

        _dragStart = null;
        var data = new DataObject(TileDragFormat, Serial);
        try { DragDrop.DoDragDrop(this, data, DragDropEffects.Move); }
        catch { /* drag can throw if window is closing */ }
    }

    // ----- APK drag-and-drop install -----

    /// <summary>
    /// What a dropped file will do: an .apk is installed, anything else is
    /// copied to the device's Downloads folder.
    /// </summary>
    /// <summary>
    /// Classifies a drag payload.
    /// </summary>
    /// <remarks>
    /// The rules live in <see cref="FileDrop"/> so the Avalonia shell decides
    /// the same way. Only unwrapping the WPF data object belongs here.
    /// </remarks>
    internal static DropAction ClassifyDrop(IDataObject data, out string path)
    {
        path = "";

        if (!data.GetDataPresent(DataFormats.FileDrop)) return DropAction.None;
        if (data.GetData(DataFormats.FileDrop) is not string[] files) return DropAction.None;

        return FileDrop.Classify(
            files,
            true,
            out path);
    }

    public event Action<string, string>? TileReorderRequested; // (draggedSerial, targetSerial)

    private static bool IsTileDrag(DragEventArgs e, out string serial)
    {
        serial = "";
        if (!e.Data.GetDataPresent(TileDragFormat)) return false;
        serial = e.Data.GetData(TileDragFormat) as string ?? "";
        return !string.IsNullOrEmpty(serial);
    }

    private void OnDragEnter(object sender, DragEventArgs e)
    {
        if (IsTileDrag(e, out var src))
        {
            if (src == Serial) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
            DropText.Text = "Move here";
            DropOverlay.Visibility = Visibility.Visible;
            e.Effects = DragDropEffects.Move;
        }
        else
        {
            var action = ClassifyDrop(e.Data, out var file);
            if (action != DropAction.None)
            {
                DropText.Text = action == DropAction.Install
                    ? "Install " + Path.GetFileName(file)
                    : "Copy " + Path.GetFileName(file) + " to device";
                DropOverlay.Visibility = Visibility.Visible;
                e.Effects = DragDropEffects.Copy;
            }
            else e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (IsTileDrag(e, out var src))
            e.Effects = src == Serial ? DragDropEffects.None : DragDropEffects.Move;
        else
            e.Effects = ClassifyDrop(e.Data, out _) != DropAction.None
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;

        if (IsTileDrag(e, out var src))
        {
            if (src != Serial) TileReorderRequested?.Invoke(src, Serial);
            e.Handled = true;
            return;
        }

        var action = ClassifyDrop(e.Data, out var file);
        if (action == DropAction.None)
        {
            // Left unhandled so the main window explains the refusal — the tile
            // has no status line of its own to say it in.
            return;
        }

        if (action == DropAction.Install) await InstallAsync(file);
        else                              await PushAsync(file);
        e.Handled = true;
    }

    /// <summary>
    /// Copies a file to the device's Downloads folder, with the same overlay
    /// the APK install uses.
    /// </summary>
    public async Task PushAsync(string localPath)
    {
        InstallText.Text = "Copying " + Path.GetFileName(localPath) + "…";
        InstallOverlay.Visibility = Visibility.Visible;
        try
        {
            var (ok, output) = await App.MainVm.PushFileAsync(Serial, localPath);
            InstallText.Text = ok
                ? "Copied to " + output
                : "Copy failed:\n" + Truncate(output, 200);
            if (ok) HostWindow?.NotifyDeviceFileCopied(
                App.MainVm.DisplayNameFor(Serial), Path.GetFileName(localPath), output);
            await Task.Delay(ok ? 1200 : 2500);
        }
        catch (Exception ex)
        {
            InstallText.Text = "Copy error: " + ex.Message;
            await Task.Delay(2500);
        }
        finally
        {
            InstallOverlay.Visibility = Visibility.Collapsed;
        }
    }

    public async Task InstallAsync(string apkPath)
    {
        InstallText.Text = "Installing " + Path.GetFileName(apkPath) + "…";
        InstallOverlay.Visibility = Visibility.Visible;
        try
        {
            var (ok, output) = await App.MainVm.InstallApkAsync(Serial, apkPath);
            InstallText.Text = ok ? "Installed ✓" : "Install failed:\n" + Truncate(output, 200);
            await Task.Delay(ok ? 900 : 2500);
        }
        catch (Exception ex)
        {
            InstallText.Text = "Install error: " + ex.Message;
            await Task.Delay(2500);
        }
        finally
        {
            InstallOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    // ----- Rename last recording session -----

    private List<string> _lastSessionFiles = new();

    private void RememberSession()
    {
        _lastSessionFiles = _segments.Where(File.Exists).ToList();
        RenameLastRecordingMenu.IsEnabled = _lastSessionFiles.Count > 0;
    }

    private void OnRenameLastRecording(object sender, RoutedEventArgs e)
    {
        if (_lastSessionFiles.Count == 0) return;

        var first = _lastSessionFiles[0];
        var dir = Path.GetDirectoryName(first)!;
        var ext = Path.GetExtension(first);

        // Derive base name: strip trailing "_partN" if segmented
        var baseName = Path.GetFileNameWithoutExtension(first);
        var underscoreIdx = baseName.LastIndexOf("_part", StringComparison.OrdinalIgnoreCase);
        if (underscoreIdx > 0 && int.TryParse(baseName[(underscoreIdx + 5)..], out _))
            baseName = baseName[..underscoreIdx];

        var owner = Window.GetWindow(this);
        var dlg = new Views.RenameRecordingDialog(baseName, _lastSessionFiles.Count) { Owner = owner };
        if (dlg.ShowDialog() != true) return;

        var newBase = dlg.NewBaseName;
        try
        {
            var renamed = new List<string>();
            for (var i = 0; i < _lastSessionFiles.Count; i++)
            {
                var src = _lastSessionFiles[i];
                if (!File.Exists(src)) continue;
                var target = _lastSessionFiles.Count == 1
                    ? Path.Combine(dir, newBase + ext)
                    : Path.Combine(dir, $"{newBase}_part{i + 1}{ext}");
                if (string.Equals(src, target, StringComparison.OrdinalIgnoreCase)) { renamed.Add(src); continue; }
                if (File.Exists(target))
                    throw new IOException($"Target already exists: {Path.GetFileName(target)}");
                File.Move(src, target);
                renamed.Add(target);
            }
            _lastSessionFiles = renamed;

            if (renamed.Count > 0)
                HostWindow?.NotifyFileSaved($"Renamed to {Path.GetFileName(renamed[0])}", renamed[0]);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, "Rename failed:\n\n" + ex.Message,
                "MirrorHub", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnOpenRecordingsFolder(object sender, RoutedEventArgs e)
        => Views.MainWindow.RevealInExplorer(
            _lastSessionFiles.FirstOrDefault(File.Exists)
            ?? App.MainVm.BuildRecordingPath(Serial, null));

    private void OnOpenRecordingsGallery(object sender, RoutedEventArgs e)
    {
        var parentWin = Window.GetWindow(this);
        var dlg = new MirrorHub.App.Views.RecordingsGalleryDialog { Owner = parentWin };
        dlg.ShowDialog();
    }
}
