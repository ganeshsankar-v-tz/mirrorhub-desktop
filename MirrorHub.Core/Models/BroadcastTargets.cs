using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace MirrorHub.Core.Models;

/// <summary>How a broadcast went for one device.</summary>
public enum SendOutcome
{
    /// <summary>Not attempted — either not selected, or not sent yet.</summary>
    None,

    Sending,
    Succeeded,
    Failed,
}

/// <summary>
/// One device a broadcast can go to, and what happened to it.
///
/// Mutable and observable because the dialog binds to it: the point of this
/// task is that the target set is visible and editable rather than implied.
/// </summary>
public sealed class BroadcastTarget : INotifyPropertyChanged
{
    public BroadcastTarget(string serial, string name)
    {
        Serial = serial;
        Name = name;
    }

    public string Serial { get; }
    public string Name { get; }

    private bool _isSelected = true;
    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; Raise(); }
    }

    private SendOutcome _outcome = SendOutcome.None;
    public SendOutcome Outcome
    {
        get => _outcome;
        set { _outcome = value; Raise(); Raise(nameof(Detail)); }
    }

    private string? _error;

    /// <summary>
    /// The per-device result line. "Sent", or the actual failure.
    ///
    /// The dialog used to report "Sent to 3 device(s), 1 failed" and stop
    /// there, which tells you a device failed but not which one — so the only
    /// way to find out was to try them one at a time.
    /// </summary>
    public string Detail => Outcome switch
    {
        SendOutcome.Sending => "Sending…",
        SendOutcome.Succeeded => "Sent",
        SendOutcome.Failed => _error is { Length: > 0 } ? _error : "Failed",
        _ => string.Empty,
    };

    public void Fail(string? error)
    {
        _error = error;
        Outcome = SendOutcome.Failed;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// The devices a broadcast will go to.
///
/// The dialog used to send to every mirroring device, with no way to see the
/// list and no way to change it — the only clue was a count in a sentence
/// after the fact. Typing into every phone at once is not an action to take
/// with an invisible target set.
/// </summary>
public sealed class BroadcastTargets
{
    public ObservableCollection<BroadcastTarget> Items { get; } = new();

    /// <summary>Rebuilds the list, keeping any choice the user has already made.</summary>
    public void Reconcile(IEnumerable<(string Serial, string Name)> devices)
    {
        var deselected = Items
            .Where(t => !t.IsSelected)
            .Select(t => t.Serial)
            .ToHashSet();

        Items.Clear();

        foreach (var (serial, name) in devices)
            Items.Add(new BroadcastTarget(serial, name)
            {
                // Default on: the common case is "all of them". A device the
                // user has deliberately excluded stays excluded across a
                // refresh, or every new device would silently re-enable it.
                IsSelected = !deselected.Contains(serial),
            });
    }

    public IReadOnlyList<BroadcastTarget> Selected =>
        Items.Where(t => t.IsSelected).ToList();

    public int SelectedCount => Items.Count(t => t.IsSelected);

    public void SetAll(bool selected)
    {
        foreach (var t in Items) t.IsSelected = selected;
    }

    /// <summary>Clears results, so an old outcome is never read as a new one.</summary>
    public void ClearOutcomes()
    {
        foreach (var t in Items) t.Outcome = SendOutcome.None;
    }
}
