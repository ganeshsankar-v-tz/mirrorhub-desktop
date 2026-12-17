using System.Collections.ObjectModel;
using System.ComponentModel;

namespace MirrorHub.Core.Notifications;

/// <summary>One toast as it currently stands, with its count and its deadline.</summary>
public sealed class ToastEntry : INotifyPropertyChanged
{
    public ToastEntry(Toast toast, DateTimeOffset now)
    {
        Toast = toast;
        CreatedAt = now;
        ExpiresAt = toast.Dwell is { } d ? now + d : null;
    }

    public Toast Toast { get; private set; }
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Null for a sticky toast, and while the dwell is paused.</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }

    public int Count { get; private set; } = 1;

    public string Title =>
        Count > 1 && Toast.CountedTitleFormat is { } format
            ? string.Format(format, Count)
            : Toast.Title;

    public string? Detail => Toast.Detail;
    public ToastKind Kind => Toast.Kind;
    public string? ActionLabel => Toast.ActionLabel;

    /// <summary>Paused while the pointer or the keyboard is on it.</summary>
    public bool IsPaused { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Changed(params string[] names)
    {
        foreach (var n in names)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    /// <summary>A repeat arrived: bump the count and give it the full dwell again.</summary>
    internal void Absorb(Toast repeat, DateTimeOffset now)
    {
        Count++;
        // Keep the newest detail: "Galaxy S23" then "Pixel 8 Pro" should end up
        // reading as the most recent, not the first.
        Toast = repeat with { CoalesceKey = Toast.CoalesceKey, CountedTitleFormat = Toast.CountedTitleFormat };
        ExpiresAt = repeat.Dwell is { } d ? now + d : null;
        IsPaused = false;
        Changed(nameof(Count), nameof(Title), nameof(Detail));
    }

    internal void Pause()
    {
        if (IsPaused || ExpiresAt is null) return;
        _remaining = ExpiresAt - DateTimeOffset.UtcNow;
        ExpiresAt = null;
        IsPaused = true;
        Changed(nameof(IsPaused));
    }

    internal void Resume(DateTimeOffset now)
    {
        if (!IsPaused) return;
        ExpiresAt = _remaining is { } r && r > TimeSpan.Zero ? now + r : now;
        IsPaused = false;
        Changed(nameof(IsPaused));
    }

    private TimeSpan? _remaining;

    internal bool HasExpired(DateTimeOffset now) => ExpiresAt is { } at && at <= now;
}

/// <summary>
/// The rules the toast stack follows, separated from the drawing of it.
///
/// Coalesce, never queue. A queue means the user waits to be told something
/// that already happened, and a batch of twelve devices would spend a minute
/// flashing notifications at them.
/// </summary>
public sealed class ToastStack
{
    private readonly List<ToastEntry> _all = new();
    private readonly int _maxVisible;

    /// <summary>How long a repeat still counts as part of the same event.</summary>
    private readonly TimeSpan _coalesceWindow;

    public ToastStack(int maxVisible = 3, TimeSpan? coalesceWindow = null)
    {
        if (maxVisible < 1) throw new ArgumentOutOfRangeException(nameof(maxVisible));
        _maxVisible = maxVisible;
        _coalesceWindow = coalesceWindow ?? TimeSpan.FromSeconds(5);
    }

    /// <summary>What the host renders: newest last, so the stack grows upward.</summary>
    public ObservableCollection<ToastEntry> Visible { get; } = new();

    /// <summary>How many are held back, for the "+n more" affordance.</summary>
    public int Hidden => Math.Max(0, _all.Count - Visible.Count);

    public IReadOnlyList<ToastEntry> All => _all;

    /// <summary>
    /// Shows a toast, or folds it into the matching one already on screen.
    /// Returns the entry that ended up representing it.
    /// </summary>
    public ToastEntry Show(Toast toast, DateTimeOffset now)
    {
        if (toast.CoalesceKey is { } key)
        {
            var existing = _all.LastOrDefault(e =>
                e.Toast.CoalesceKey == key &&
                now - e.CreatedAt <= _coalesceWindow);

            if (existing is not null)
            {
                existing.Absorb(toast, now);
                Promote(existing);
                return existing;
            }
        }

        var entry = new ToastEntry(toast, now);
        _all.Add(entry);
        Rebuild();
        return entry;
    }

    /// <summary>Removes everything whose dwell has run out. Returns what went.</summary>
    public IReadOnlyList<ToastEntry> Prune(DateTimeOffset now)
    {
        var gone = _all.Where(e => e.HasExpired(now)).ToList();
        if (gone.Count == 0) return gone;

        foreach (var e in gone) _all.Remove(e);
        Rebuild();
        return gone;
    }

    public void Dismiss(ToastEntry entry)
    {
        if (_all.Remove(entry)) Rebuild();
    }

    /// <summary>Dismisses everything, including sticky errors.</summary>
    public void DismissAll()
    {
        _all.Clear();
        Rebuild();
    }

    public void Pause(ToastEntry entry) => entry.Pause();

    public void Resume(ToastEntry entry, DateTimeOffset now) => entry.Resume(now);

    /// <summary>
    /// A toast that absorbed a repeat is news again, so it comes back into
    /// view even if it had been pushed out by newer ones.
    /// </summary>
    private void Promote(ToastEntry entry)
    {
        _all.Remove(entry);
        _all.Add(entry);
        Rebuild();
    }

    private void Rebuild()
    {
        // Newest last. Sticky errors are never the ones pushed out: the stack
        // drops the oldest transient before it drops something the user has to
        // read.
        var keep = _all
            .OrderBy(e => e.IsSticky() ? 1 : 0)   // transients are dropped first
            .ThenBy(e => e.CreatedAt)
            .TakeLast(_maxVisible)
            .OrderBy(e => e.CreatedAt)
            .ToList();

        Visible.Clear();
        foreach (var e in keep) Visible.Add(e);
    }
}

internal static class ToastEntryExtensions
{
    internal static bool IsSticky(this ToastEntry e) => e.Toast.IsSticky;
}
