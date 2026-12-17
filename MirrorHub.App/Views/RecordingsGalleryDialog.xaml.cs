using MirrorHub.Core.Models;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MirrorHub.App.Views;

public partial class RecordingsGalleryDialog : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly ObservableCollection<RecordingFileItem> _recordings = new();
    private bool _isUserSeeking = false;
    private bool _isPlaying = false;
    private bool _isMuted = false;

    /// <summary>
    /// Search is applied on a short delay rather than per keystroke: reloading
    /// the list re-selects, and re-selecting used to reload the player, so
    /// typing a filter restarted the preview on every letter.
    /// </summary>
    private readonly DispatcherTimer _searchDebounce =
        new() { Interval = TimeSpan.FromMilliseconds(300) };

    public RecordingsGalleryDialog()
    {
        InitializeComponent();

        VideoListBox.ItemsSource = _recordings;

        _timer.Tick += OnTimerTick;
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            LoadRecordings();
        };

        Closed += (_, _) =>
        {
            _timer.Stop();
            _searchDebounce.Stop();
            MediaPlayer.Close();
        };

        Loaded += (_, _) => LoadRecordings();
    }

    /// <summary>
    /// Sets the transport button's glyph, label and accessible name together.
    /// These used to be emoji baked into the button text, which sat
    /// oddly beside the icon font the rest of the app uses and gave a screen
    /// reader a pictograph to read out.
    /// </summary>
    private void SetPlayPause(bool playing)
    {
        PlayPauseIcon.Text = (string)FindResource(playing ? "IconPause" : "IconPlay");
        PlayPauseLabel.Text = playing ? "Pause" : "Play";
        System.Windows.Automation.AutomationProperties.SetName(
            PlayPauseBtn, playing ? "Pause" : "Play");
    }

    private void SetMuteButton()
    {
        MuteIcon.Text = (string)FindResource(_isMuted ? "IconMute" : "IconSpeaker");
        MuteLabel.Text = _isMuted ? "Unmute" : "Mute";
        System.Windows.Automation.AutomationProperties.SetName(
            MuteBtn, _isMuted ? "Unmute" : "Mute");
    }

    private string GetTargetDirectory()
    {
        var folder = App.MainVm.Settings.Recording.OutputFolder;
        return string.IsNullOrWhiteSpace(folder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "MirrorHub")
            : folder;
    }

    /// <summary>
    /// Reloads the list, keeping the user on the same recording when it is
    /// still there. <paramref name="selectPath"/> overrides that (used after a
    /// rename, where the file the user was on now has a different name).
    /// </summary>
    private void LoadRecordings(string? selectPath = null)
    {
        var keepPath = selectPath
            ?? (VideoListBox.SelectedItem as RecordingFileItem)?.FilePath;

        _recordings.Clear();
        var dir = GetTargetDirectory();
        if (!Directory.Exists(dir))
        {
            // Not an error the user caused. The folder is created when the
            // first recording is saved, so before that it simply is not there
            // — and "Recordings directory not found" sounds like a fault.
            ShowState(Controls.BlockKind.Empty,
                "No recordings yet",
                $"Recordings are saved to {dir}, which is created with the first one. " +
                "Press Record on a device to make one.",
                actionLabel: string.Empty);

            DestinationText.Text = dir;
            ItemCountText.Text = "No recordings";
            ClearPlayer();
            return;
        }

        var filter = SearchBox?.Text?.Trim() ?? "";
        var files = Directory.GetFiles(dir, "*.mp4")
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.LastWriteTime);

        var matching = files
            .Where(fi => string.IsNullOrWhiteSpace(filter)
                         || fi.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // One row per recording, not one per file.
        //
        // Pausing ends the scrcpy process and starts a new one, so a paused
        // session lands on disk as name.mp4, name_part2.mp4, name_part3.mp4.
        // Those listed as three unrelated recordings of unrelated lengths,
        // which is a confusing way to be told you paused twice.
        var byName = matching.ToDictionary(fi => fi.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var group in RecordingSegments.Group(matching.Select(fi => fi.Name)))
        {
            var infos = group.Segments
                .Select(seg => byName[seg.FileName])
                .ToList();

            _recordings.Add(new RecordingFileItem
            {
                // The first segment is what plays when the row is chosen.
                FilePath = infos[0].FullName,
                FileName = group.Title,
                FileLength = infos.Sum(fi => fi.Length),
                CreationTime = infos[0].LastWriteTime,
                SegmentPaths = infos.Select(fi => fi.FullName).ToList(),
            });
        }

        var count = _recordings.Count;

        if (count == 0)
        {
            // Two different nothings. "Nothing here yet" and "nothing matches
            // what you typed" need different next steps, and the list showed
            // the same blank space for both.
            if (string.IsNullOrWhiteSpace(filter))
                ShowState(Controls.BlockKind.Empty,
                    "No recordings yet",
                    "Press Record on a device, or Record All to capture the whole grid " +
                    "into one video.",
                    actionLabel: string.Empty);
            else
                ShowState(Controls.BlockKind.Empty,
                    $"Nothing matches \"{filter}\"",
                    "Recordings are named after the device and the time they started.",
                    actionLabel: "Clear search");
        }
        else
        {
            HideState();
        }

        // The destination, stated rather than implied by a folder icon. "Where
        // did that go" is the first question after a recording finishes.
        DestinationText.Text = dir;
        ItemCountText.Text = count == 1 ? "1 recording" : $"{count} recordings";

        if (_recordings.Count == 0)
        {
            ClearPlayer();
            return;
        }

        // Restore the previous row rather than snapping back to the newest one.
        var keep = keepPath is null
            ? null
            : _recordings.FirstOrDefault(r =>
                string.Equals(r.FilePath, keepPath, StringComparison.OrdinalIgnoreCase));

        if (keep is not null) VideoListBox.SelectedItem = keep;
        else if (VideoListBox.SelectedIndex < 0) VideoListBox.SelectedIndex = 0;
    }

    private void OnVideoSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VideoListBox.SelectedItem is RecordingFileItem item && File.Exists(item.FilePath))
        {
            SelectedTitleText.Text = item.FileName;
            SelectedDetailsText.Text = $"{item.FormattedDate} • {item.FormattedSize}";
            NoSelectionPlaceholder.Visibility = Visibility.Collapsed;

            RenameBtn.IsEnabled = true;
            ShowExplorerBtn.IsEnabled = true;
            DeleteBtn.IsEnabled = true;
            PlayPauseBtn.IsEnabled = true;
            StopMediaBtn.IsEnabled = true;
            MuteBtn.IsEnabled = true;

            // Loaded paused, not played. Selecting a row used to start playback
            // with sound — including on open, and again on every keystroke in
            // the search box. ScrubbingEnabled renders the first frame so the
            // preview still shows what the recording is.
            MediaPlayer.Source = new Uri(item.FilePath);
            MediaPlayer.Pause();
            MediaPlayer.Position = TimeSpan.Zero;
            _isPlaying = false;
            SetPlayPause(playing: false);
            _timer.Stop();
            TimelineSlider.Value = 0;
            CurrentTimeText.Text = "00:00";
        }
        else
        {
            ClearPlayer();
        }
    }

    private void ClearPlayer()
    {
        _timer.Stop();
        MediaPlayer.Close();
        MediaPlayer.Source = null;
        _isPlaying = false;
        NoSelectionPlaceholder.Visibility = Visibility.Visible;
        SelectedTitleText.Text = "Select a video to preview";
        SelectedDetailsText.Text = "";
        SetPlayPause(playing: false);
        PlayPauseBtn.IsEnabled = false;
        StopMediaBtn.IsEnabled = false;
        MuteBtn.IsEnabled = false;
        RenameBtn.IsEnabled = false;
        ShowExplorerBtn.IsEnabled = false;
        DeleteBtn.IsEnabled = false;
        TimelineSlider.Value = 0;
        CurrentTimeText.Text = "00:00";
        TotalTimeText.Text = "00:00";
    }

    private void OnMediaOpened(object sender, RoutedEventArgs e)
    {
        if (MediaPlayer.NaturalDuration.HasTimeSpan)
        {
            var ts = MediaPlayer.NaturalDuration.TimeSpan;
            TimelineSlider.Maximum = ts.TotalSeconds;
            TotalTimeText.Text = ts.ToString(@"mm\:ss");
        }
    }

    private void OnMediaEnded(object sender, RoutedEventArgs e)
    {
        _isPlaying = false;
        SetPlayPause(playing: false);
        _timer.Stop();
        TimelineSlider.Value = 0;
        CurrentTimeText.Text = "00:00";
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (!_isUserSeeking && MediaPlayer.NaturalDuration.HasTimeSpan)
        {
            TimelineSlider.Value = MediaPlayer.Position.TotalSeconds;
            CurrentTimeText.Text = MediaPlayer.Position.ToString(@"mm\:ss");
        }
    }

    /// <summary>
    /// The player keys every video player has.
    ///
    /// Reviewing a recording means scrubbing back a few seconds over and over,
    /// and doing that by dragging a slider with the mouse is slow and
    /// imprecise. Space, arrows and Home are what people already know.
    ///
    /// Handled on preview so they work wherever focus is in the dialog, except
    /// while typing in the search box — Space belongs to a text box that has
    /// focus, and stealing it would make the filter unusable.
    /// </summary>
    private void ShowState(Controls.BlockKind kind, string title, string body, string actionLabel)
    {
        RecordingsEmpty.Kind = kind;
        RecordingsEmpty.Title = title;
        RecordingsEmpty.Body = body;
        RecordingsEmpty.ActionLabel = actionLabel;

        RecordingsEmpty.Visibility = Visibility.Visible;
        VideoListBox.Visibility = Visibility.Collapsed;
    }

    private void HideState()
    {
        RecordingsEmpty.Visibility = Visibility.Collapsed;
        VideoListBox.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// The only state here that has an action is the one where the user typed
    /// something; the rest are waiting on a recording that does not exist yet,
    /// and inventing a button for that would be inventing a way to make one.
    /// </summary>
    private void OnEmptyAction(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        SearchBox.Focus();
    }

    private void OnPlayerKeyDown(object sender, KeyEventArgs e)
    {
        if (SearchBox.IsKeyboardFocusWithin) return;
        if (MediaPlayer.Source is null) return;

        switch (e.Key)
        {
            case Key.Space:
                OnPlayPauseClick(this, new RoutedEventArgs());
                break;

            case Key.Left:
                Seek(TimeSpan.FromSeconds(-5));
                break;

            case Key.Right:
                Seek(TimeSpan.FromSeconds(5));
                break;

            case Key.Home:
                MediaPlayer.Position = TimeSpan.Zero;
                break;

            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>
    /// Moves the playhead, clamped to the clip.
    ///
    /// Without the clamp, seeking back from two seconds in gives a negative
    /// position, which MediaElement accepts and then behaves unpredictably
    /// about.
    /// </summary>
    private void Seek(TimeSpan delta)
    {
        var target = MediaPlayer.Position + delta;

        if (target < TimeSpan.Zero) target = TimeSpan.Zero;

        if (MediaPlayer.NaturalDuration.HasTimeSpan
            && target > MediaPlayer.NaturalDuration.TimeSpan)
            target = MediaPlayer.NaturalDuration.TimeSpan;

        MediaPlayer.Position = target;
    }

    private void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        if (MediaPlayer.Source == null) return;

        if (_isPlaying)
        {
            MediaPlayer.Pause();
            _isPlaying = false;
            SetPlayPause(playing: false);
            _timer.Stop();
        }
        else
        {
            MediaPlayer.Play();
            _isPlaying = true;
            SetPlayPause(playing: true);
            _timer.Start();
        }
    }

    private void OnStopClick(object sender, RoutedEventArgs e)
    {
        if (MediaPlayer.Source == null) return;
        MediaPlayer.Stop();
        _isPlaying = false;
        SetPlayPause(playing: false);
        _timer.Stop();
        TimelineSlider.Value = 0;
        CurrentTimeText.Text = "00:00";
    }

    private void OnMuteClick(object sender, RoutedEventArgs e)
    {
        _isMuted = !_isMuted;
        MediaPlayer.IsMuted = _isMuted;
        SetMuteButton();
    }

    private void OnTimelineSliderMouseDown(object sender, MouseButtonEventArgs e)
    {
        _isUserSeeking = true;
    }

    private void OnTimelineSliderMouseUp(object sender, MouseButtonEventArgs e)
    {
        _isUserSeeking = false;
        MediaPlayer.Position = TimeSpan.FromSeconds(TimelineSlider.Value);
    }

    private void OnTimelineSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUserSeeking)
        {
            CurrentTimeText.Text = TimeSpan.FromSeconds(TimelineSlider.Value).ToString(@"mm\:ss");
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        LoadRecordings();
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        var dir = GetTargetDirectory();
        Directory.CreateDirectory(dir);
        Process.Start("explorer.exe", dir);
    }

    private void OnShowExplorerClick(object sender, RoutedEventArgs e)
    {
        if (VideoListBox.SelectedItem is RecordingFileItem item && File.Exists(item.FilePath))
        {
            Process.Start("explorer.exe", $"/select,\"{item.FilePath}\"");
        }
    }

    private void OnRenameClick(object sender, RoutedEventArgs e)
    {
        if (VideoListBox.SelectedItem is not RecordingFileItem item || !File.Exists(item.FilePath))
            return;

        var oldNameWithoutExt = Path.GetFileNameWithoutExtension(item.FilePath);

        // The app's own dialog rather than VisualBasic's InputBox: that one is
        // an unthemed Win32 box in an otherwise dark app, and it validated
        // nothing. This one rejects empty and invalid names up front.
        var files = item.EveryFile;

        // The base name, without any _partN: renaming "Pixel · 3 segments"
        // renames the recording, and the segment numbering is how it is
        // stored rather than part of its name.
        var (baseName, _) = RecordingSegments.Identify(Path.GetFileName(files[0]));

        var dlg = new RenameRecordingDialog(baseName, segmentCount: files.Count) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        var newName = dlg.NewBaseName;
        if (newName == baseName) return;

        var dir = Path.GetDirectoryName(item.FilePath)!;

        // Worked out up front so a collision is found before anything moves.
        // Renaming two of three files and then failing leaves a recording
        // split across two names, which is worse than not renaming it.
        var moves = new List<(string From, string To)>();

        foreach (var from in files)
        {
            var (_, part) = RecordingSegments.Identify(Path.GetFileName(from));
            var stem = part <= 1 ? newName : $"{newName}_part{part}";
            moves.Add((from, Path.Combine(dir, stem + Path.GetExtension(from))));
        }

        try
        {
            foreach (var (_, to) in moves)
                if (File.Exists(to))
                    throw new IOException($"A recording named {Path.GetFileName(to)} already exists.");

            // Release the file first — the player holds it open.
            MediaPlayer.Close();
            MediaPlayer.Source = null;

            foreach (var (from, to) in moves) File.Move(from, to);

            LoadRecordings(selectPath: moves[0].To);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Failed to rename recording:\n\n{ex.Message}", "Rename Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
            LoadRecordings(selectPath: item.FilePath);
        }
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (VideoListBox.SelectedItem is not RecordingFileItem item || !File.Exists(item.FilePath))
            return;

        var res = MessageBox.Show(this,
            $"Move this recording to the Recycle Bin?\n\n{item.FileName}\n{item.FormattedSize}",
            "Delete recording",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (res != MessageBoxResult.Yes) return;

        try
        {
            MediaPlayer.Close();
            MediaPlayer.Source = null;

            // Every segment, not just the first.
            //
            // A paused recording is several files shown as one row, and the
            // row says so - "Pixel · 3 segments". Deleting one of the three
            // while the dialog said "this recording" would leave orphans on
            // disk that reappear in the list as a shorter recording of the
            // same name.
            //
            // Recycle Bin rather than File.Delete: a recording can be an hour
            // of work that cannot be reproduced, and a permanent delete gives
            // no way back from a misclick.
            foreach (var path in item.EveryFile)
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                    path,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);

            LoadRecordings();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Failed to delete recording:\n\n{ex.Message}", "Delete Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

public sealed class RecordingFileItem
{
    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public required long FileLength { get; init; }
    public required DateTime CreationTime { get; init; }

    /// <summary>
    /// Every file this recording is made of, in playing order. One entry for
    /// an unpaused recording.
    /// </summary>
    public IReadOnlyList<string> SegmentPaths { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Every file this recording is made of, never empty. Falls back to the
    /// single path so an item built without segments still deletes itself.
    /// </summary>
    public IReadOnlyList<string> EveryFile =>
        SegmentPaths.Count > 0 ? SegmentPaths : new[] { FilePath };

    public string FormattedSize =>
        RecordingSegments.DescribeSize(FileLength, SegmentPaths.Count);

    public string FormattedDate => CreationTime.ToString("yyyy-MM-dd HH:mm");
}
