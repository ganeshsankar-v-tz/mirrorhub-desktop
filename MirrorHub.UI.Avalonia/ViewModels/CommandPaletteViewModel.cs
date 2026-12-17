using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MirrorHub.Core.Input;

namespace MirrorHub.UI.Avalonia.ViewModels;

/// <summary>One row of the palette.</summary>
public sealed record CommandRow(string Id, string Description, string? Gesture)
{
    public bool HasGesture => Gesture is not null;
}

/// <summary>
/// Every command by name, from the keyboard.
/// </summary>
/// <remarks>
/// <para>
/// The list is derived from the shortcut catalogue and from what the window
/// actually offers, so it cannot list a command that does nothing, and it
/// cannot quietly stop listing new ones — which is the failure every
/// hand-maintained palette eventually has.
/// </para>
/// <para>
/// Each row shows its shortcut. A palette that only runs commands teaches
/// nothing; one that shows the key beside the name is how people stop needing
/// it.
/// </para>
/// </remarks>
public sealed partial class CommandPaletteViewModel : ObservableObject
{
    private readonly IReadOnlyDictionary<string, ICommand> _commands;
    private readonly string? _platform;

    public ObservableCollection<CommandRow> Results { get; } = new();

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string? _query;
    [ObservableProperty] private int _selectedIndex;

    /// <summary>Raised when the palette wants the caret back in its box.</summary>
    public event Action? FocusRequested;

    public CommandPaletteViewModel(IReadOnlyDictionary<string, ICommand> commands, string? platform = null)
    {
        _commands = commands;
        _platform = platform;
        Refresh();
    }

    public bool HasResults => Results.Count > 0;

    /// <summary>What to show when nothing matched.</summary>
    public string EmptyMessage => $"No command matches “{Query?.Trim()}”.";

    partial void OnQueryChanged(string? value) => Refresh();

    /// <summary>
    /// Opens the palette with an empty query.
    /// </summary>
    /// <remarks>
    /// Cleared rather than restored. A palette that reopens showing the last
    /// search is a palette you have to clear before using, every time.
    /// </remarks>
    [RelayCommand]
    public void Open()
    {
        Query = null;
        Refresh();
        IsOpen = true;
        FocusRequested?.Invoke();
    }

    [RelayCommand]
    public void Close() => IsOpen = false;

    /// <summary>Moves the selection, wrapping at both ends.</summary>
    public void MoveSelection(int delta)
        => SelectedIndex = CommandSearch.Move(SelectedIndex, delta, Results.Count);

    /// <summary>
    /// Runs the selected command and closes.
    /// </summary>
    /// <returns>False when there was nothing to run.</returns>
    /// <remarks>
    /// Closed before the command runs. Several of these open a dialog, and a
    /// palette still floating over it would be on top of the thing it just
    /// opened.
    /// </remarks>
    public bool RunSelected()
    {
        if (SelectedIndex < 0 || SelectedIndex >= Results.Count) return false;

        var row = Results[SelectedIndex];
        if (!_commands.TryGetValue(row.Id, out var command)) return false;

        IsOpen = false;

        if (!command.CanExecute(null)) return false;

        command.Execute(null);
        return true;
    }

    [RelayCommand]
    private void Run(CommandRow? row)
    {
        if (row is null) return;

        SelectedIndex = Results.IndexOf(row);
        RunSelected();
    }

    private void Refresh()
    {
        var found = CommandSearch.Find(Query, _platform, _commands.Keys.ToHashSet());

        Results.Clear();
        foreach (var match in found)
            Results.Add(new CommandRow(match.Id, match.Description, match.Gesture));

        // Back to the top on every keystroke. Keeping the index would leave the
        // highlight on whatever now happens to be in that position, and Enter
        // would run a command the user never looked at.
        SelectedIndex = 0;

        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(EmptyMessage));
    }
}
