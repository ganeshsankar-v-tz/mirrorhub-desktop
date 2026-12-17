using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MirrorHub.Core.Notifications;

namespace MirrorHub.UI.Avalonia.ViewModels;

/// <summary>
/// The toast stack, wired to a clock and to the window.
/// </summary>
/// <remarks>
/// <para>
/// The rules — coalescing, what is sticky, what gets pushed out first — are
/// <see cref="ToastStack"/> in Core, shared with the WPF build and tested
/// there. This adds the two things a stack cannot have on its own: something
/// to tell it the time, and somewhere to be drawn.
/// </para>
/// <para>
/// A toast is a receipt, not a result. Anything the user might need later has
/// to exist somewhere durable as well, which is why the status line still says
/// everything these do.
/// </para>
/// </remarks>
public sealed partial class ToastsViewModel : ObservableObject, IDisposable
{
    private readonly ToastStack _stack;
    private DispatcherTimer? _clock;
    private bool _disposed;

    /// <summary>What the host draws: newest last, so the stack grows upward.</summary>
    public IReadOnlyList<ToastEntry> Visible => _stack.Visible;

    [ObservableProperty] private bool _hasAny;

    /// <summary>How many are held back, for the "and n more" line.</summary>
    [ObservableProperty] private int _hidden;

    public ToastsViewModel(int maxVisible = 3)
    {
        _stack = new ToastStack(maxVisible);
        _stack.Visible.CollectionChanged += (_, _) => Refresh();
    }

    /// <summary>
    /// Starts the clock that retires expired toasts.
    /// </summary>
    /// <remarks>
    /// Separate from the constructor for the same reason
    /// <see cref="MainViewModel.Start"/> is, and the reason is sharper here.
    /// A <see cref="DispatcherTimer"/> binds Avalonia's dispatcher to whatever
    /// thread creates it, so building this type off the UI thread — which any
    /// test constructing a view model does — claims the dispatcher and makes
    /// the next headless setup fail with "a different thread owns it". That
    /// is a race, and it passed on two platforms before macOS lost it.
    ///
    /// Nothing else needs the clock: a toast still shows, coalesces and can be
    /// dismissed without one. It only stops expiring on its own.
    /// </remarks>
    public void Start()
    {
        if (_clock is not null || _disposed) return;

        // Twice a second. A toast's dwell is measured in seconds, so a faster
        // tick buys nothing, and this runs for as long as the window is open.
        _clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _clock.Tick += (_, _) => Prune();
        _clock.Start();
    }

    /// <summary>Shows a toast, or folds it into a matching one already up.</summary>
    public ToastEntry Show(Toast toast) => _stack.Show(toast, DateTimeOffset.UtcNow);

    /// <summary>Something worked.</summary>
    public void Success(string title, string? detail = null, string? coalesceKey = null, string? countedFormat = null)
        => Show(new Toast(ToastKind.Success, title, detail)
        {
            CoalesceKey = coalesceKey,
            CountedTitleFormat = countedFormat,
        });

    /// <summary>Something happened.</summary>
    public void Info(string title, string? detail = null, string? coalesceKey = null, string? countedFormat = null)
        => Show(new Toast(ToastKind.Info, title, detail)
        {
            CoalesceKey = coalesceKey,
            CountedTitleFormat = countedFormat,
        });

    /// <summary>It partly worked.</summary>
    public void Warning(string title, string? detail = null)
        => Show(new Toast(ToastKind.Warning, title, detail));

    /// <summary>
    /// It failed. Stays until dismissed.
    /// </summary>
    /// <remarks>
    /// The one notification a user most needs to read is the one they are most
    /// likely to miss, so an error does not time out.
    /// </remarks>
    public void Error(string title, string? detail = null)
        => Show(new Toast(ToastKind.Error, title, detail));

    [RelayCommand]
    private void Dismiss(ToastEntry? entry)
    {
        if (entry is not null) _stack.Dismiss(entry);
    }

    /// <summary>Dismisses everything, including sticky errors.</summary>
    [RelayCommand]
    private void DismissAll() => _stack.DismissAll();

    /// <summary>
    /// Holds a toast's countdown while the pointer is on it.
    /// </summary>
    /// <remarks>
    /// Reading a notification that disappears while being read is the
    /// complaint toasts always attract, and a pointer resting on one is the
    /// clearest possible signal that it is being read.
    /// </remarks>
    public void Pause(ToastEntry entry) => _stack.Pause(entry);

    public void Resume(ToastEntry entry) => _stack.Resume(entry, DateTimeOffset.UtcNow);

    private void Prune()
    {
        if (_stack.Prune(DateTimeOffset.UtcNow).Count > 0) Refresh();
    }

    private void Refresh()
    {
        HasAny = _stack.Visible.Count > 0;
        Hidden = _stack.Hidden;
        OnPropertyChanged(nameof(Visible));
    }

    public void Dispose()
    {
        if (_disposed) return;

        _clock?.Stop();
        _clock = null;
        _disposed = true;
    }
}
