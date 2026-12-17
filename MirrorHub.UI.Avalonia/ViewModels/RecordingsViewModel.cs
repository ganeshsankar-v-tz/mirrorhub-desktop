using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MirrorHub.Core.Models;
using MirrorHub.Core.Settings;
using MirrorHub.Streaming.Recording;

namespace MirrorHub.UI.Avalonia.ViewModels;

/// <summary>One recording, however many files it is stored as.</summary>
public sealed class RecordingItem
{
    public required string Title { get; init; }
    public required IReadOnlyList<string> Paths { get; init; }
    public required DateTime Recorded { get; init; }
    public required long TotalBytes { get; init; }

    public string FirstPath => Paths[0];
    public bool IsSplit => Paths.Count > 1;

    /// <summary>"12.4 MB" or "12.4 MB across 3 files".</summary>
    public string Size => RecordingSegments.DescribeSize(TotalBytes, Paths.Count);

    public string When => Recorded.ToString("d MMM yyyy, HH:mm");

    /// <summary>
    /// How long it runs, across every segment.
    /// </summary>
    /// <remarks>
    /// Null on a build whose FFmpeg cannot read an MP4 back, where the row
    /// shows a name, a size and a date and simply says nothing about length —
    /// which is better than a column of "unknown".
    /// </remarks>
    public string? Duration { get; init; }

    public bool HasDuration => Duration is not null;
}

/// <summary>
/// The recordings folder, presented as recordings rather than files.
/// </summary>
/// <remarks>
/// <para>
/// Pausing stores one recording as several files, so the listing groups them —
/// otherwise pausing twice looks like three unrelated recordings of unrelated
/// lengths, and "how long was that" needs three numbers added up by hand.
/// </para>
/// <para>
/// Durations depend on which FFmpeg was bundled. scrcpy's has muxers but
/// exactly one demuxer (<c>image2</c>) — it writes these files and cannot read
/// them back — so on that build a row shows a name, a size and a date, and
/// says nothing about length. Saying nothing beats a column of "unknown".
/// </para>
/// </remarks>
public sealed partial class RecordingsViewModel : ObservableObject
{
    private readonly SettingsStore _store;

    public ObservableCollection<RecordingItem> Recordings { get; } = new();

    [ObservableProperty] private RecordingItem? _selected;
    [ObservableProperty] private string? _status;
    [ObservableProperty] private string _renameTo = string.Empty;

    public RecordingsViewModel(SettingsStore store)
    {
        _store = store;
        Refresh();
    }

    public string Folder => RecordingPaths.Folder(_store.Load().Recording);

    public bool HasSelection => Selected is not null;

    partial void OnSelectedChanged(RecordingItem? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        RenameTo = value is null ? string.Empty : RecordingSegments.Identify(Path.GetFileName(value.FirstPath)).BaseName;

        RenameCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        RevealCommand.NotifyCanExecuteChanged();
    }

    partial void OnRenameToChanged(string value) => RenameCommand.NotifyCanExecuteChanged();

    [RelayCommand]
    public void Refresh()
    {
        Recordings.Clear();

        var folder = Folder;
        if (!Directory.Exists(folder))
        {
            Status = "No recordings yet.";
            return;
        }

        try
        {
            var files = Directory.GetFiles(folder, "*.mp4")
                .Concat(Directory.GetFiles(folder, "*.mkv"))
                .ToList();

            // Newest first, by the first segment: a recording belongs where it
            // started, not where it happened to be paused.
            foreach (var group in RecordingSegments.Group(files.Select(Path.GetFileName)!))
            {
                var paths = group.Segments.Select(s => Path.Combine(folder, s.FileName)).ToList();
                var info = paths.Select(p => new FileInfo(p)).ToList();

                Recordings.Add(new RecordingItem
                {
                    Title = group.Title,
                    Paths = paths,
                    Recorded = info.Min(i => i.CreationTime),
                    TotalBytes = info.Sum(i => i.Length),
                    Duration = DurationOf(paths),
                });
            }

            var ordered = Recordings.OrderByDescending(r => r.Recorded).ToList();
            Recordings.Clear();
            foreach (var item in ordered) Recordings.Add(item);

            Status = Recordings.Count == 0
                ? "No recordings yet."
                : $"{StatusLabels.Files(Recordings.Count)} in {folder}";
        }
        catch (Exception ex)
        {
            Status = $"Could not read {folder}: {ex.Message}";
        }
    }

    /// <summary>
    /// The length of a recording, summed across its segments.
    /// </summary>
    /// <remarks>
    /// Reads the container header rather than decoding, so it costs a seek and
    /// a parse per file — which matters, because this runs once per row every
    /// time the gallery opens. A segment that cannot be read is counted rather
    /// than treated as zero, so a recording cut short by a crash reports "or
    /// more" instead of quietly under-reporting.
    /// </remarks>
    private static string? DurationOf(IReadOnlyList<string> paths)
    {
        if (!RecordingProbe.IsSupported) return null;

        var (total, unreadable) = RecordingSegments.SumDurations(
            paths.Select(p => RecordingProbe.Read(p).Duration));

        return RecordingSegments.DescribeDuration(total, unreadable);
    }

    public bool CanActOnSelection => Selected is not null;

    [RelayCommand(CanExecute = nameof(CanActOnSelection))]
    private void Delete()
    {
        if (Selected is not { } item) return;

        var failures = new List<string>();

        foreach (var path in item.Paths)
        {
            try { File.Delete(path); }
            catch (Exception ex) { failures.Add($"{Path.GetFileName(path)}: {ex.Message}"); }
        }

        Refresh();

        Status = failures.Count == 0
            ? $"Deleted {item.Title}."
            : $"Could not delete {string.Join("; ", failures)}";
    }

    public bool CanRename => Selected is not null && !string.IsNullOrWhiteSpace(RenameTo);

    [RelayCommand(CanExecute = nameof(CanRename))]
    private void Rename()
    {
        if (Selected is not { } item) return;

        // Planned and checked before anything moves: renaming two of three
        // segments and then failing leaves one recording split across two
        // names, with no way to tell what the halves were called.
        var plan = RecordingRename.Plan(item.Paths, RenameTo);

        if (plan.Problem is { } problem)
        {
            Status = problem;
            return;
        }

        if (!plan.CanApply)
        {
            Status = "That is already its name.";
            return;
        }

        try
        {
            foreach (var move in plan.Moves) File.Move(move.From, move.To);
            Status = $"Renamed to {RenameTo}.";
        }
        catch (Exception ex)
        {
            Status = $"Could not rename: {ex.Message}";
        }

        Refresh();
    }

    /// <summary>Raised when the view should open the folder in the file manager.</summary>
    public event Action<string>? RevealRequested;

    [RelayCommand(CanExecute = nameof(CanActOnSelection))]
    private void Reveal()
    {
        if (Selected is { } item) RevealRequested?.Invoke(item.FirstPath);
    }

    [RelayCommand]
    private void OpenFolder() => RevealRequested?.Invoke(Folder);
}
