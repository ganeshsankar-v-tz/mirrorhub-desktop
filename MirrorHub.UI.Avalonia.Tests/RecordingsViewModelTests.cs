using MirrorHub.Core.Models;
using MirrorHub.Core.Settings;
using MirrorHub.Streaming.Recording;
using MirrorHub.UI.Avalonia.ViewModels;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// The recordings folder, presented as recordings rather than files.
/// </summary>
/// <remarks>
/// Works against a real temporary folder, because the thing being tested is
/// how a directory listing turns into a list a person can act on — grouping
/// segments, and renaming or deleting every file of a recording together.
/// </remarks>
public class RecordingsViewModelTests : IDisposable
{
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(), "mirrorhub-gallery-" + Guid.NewGuid().ToString("N"));

    private readonly string _settingsPath;

    public RecordingsViewModelTests()
    {
        Directory.CreateDirectory(_folder);
        _settingsPath = Path.Combine(_folder, "settings.json");

        var store = new SettingsStore(_settingsPath);
        var settings = store.Load();
        settings.Recording.OutputFolder = _folder;
        store.Save(settings);
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { }
    }

    private void Write(string name, int bytes = 1024)
        => File.WriteAllBytes(Path.Combine(_folder, name), new byte[bytes]);

    private RecordingsViewModel New() => new(new SettingsStore(_settingsPath));

    [Fact]
    public void AnEmptyFolderSaysSo()
    {
        var vm = New();

        Assert.Empty(vm.Recordings);
        Assert.Contains("No recordings", vm.Status);
    }

    [Fact]
    public void EachFileIsARecording()
    {
        Write("Pixel.mp4");
        Write("Galaxy.mp4");

        var vm = New();

        Assert.Equal(2, vm.Recordings.Count);
    }

    [Fact]
    public void SegmentsOfOneRecordingAreListedOnce()
    {
        // Pausing twice must not look like three unrelated recordings.
        Write("Pixel.mp4");
        Write("Pixel_part2.mp4");
        Write("Pixel_part3.mp4");

        var vm = New();

        var item = Assert.Single(vm.Recordings);
        Assert.True(item.IsSplit);
        Assert.Equal(3, item.Paths.Count);
        Assert.Contains("3 segments", item.Title);
    }

    [Fact]
    public void TheSizeCoversEverySegment()
    {
        // "How big was that recording" should not need three numbers added up.
        Write("Pixel.mp4", 1000);
        Write("Pixel_part2.mp4", 2000);

        var vm = New();

        Assert.Equal(3000, vm.Recordings[0].TotalBytes);
    }

    [Fact]
    public void RenamingMovesEverySegment()
    {
        Write("Pixel.mp4");
        Write("Pixel_part2.mp4");

        var vm = New();
        vm.Selected = vm.Recordings[0];
        vm.RenameTo = "Demo";
        vm.RenameCommand.Execute(null);

        Assert.True(File.Exists(Path.Combine(_folder, "Demo.mp4")));
        Assert.True(File.Exists(Path.Combine(_folder, "Demo_part2.mp4")));
        Assert.False(File.Exists(Path.Combine(_folder, "Pixel.mp4")));

        // And it is still one recording afterwards.
        var item = Assert.Single(vm.Recordings);
        Assert.Equal(2, item.Paths.Count);
    }

    [Fact]
    public void ARenameCollisionMovesNothing()
    {
        Write("Pixel.mp4");
        Write("Pixel_part2.mp4");
        Write("Demo_part2.mp4");      // the second segment's new name is taken

        var vm = New();
        vm.Selected = vm.Recordings.First(r => r.Title.StartsWith("Pixel"));
        vm.RenameTo = "Demo";
        vm.RenameCommand.Execute(null);

        // Half a rename would leave one recording under two names.
        Assert.True(File.Exists(Path.Combine(_folder, "Pixel.mp4")));
        Assert.True(File.Exists(Path.Combine(_folder, "Pixel_part2.mp4")));
        Assert.False(File.Exists(Path.Combine(_folder, "Demo.mp4")));
        Assert.Contains("already exists", vm.Status);
    }

    [Fact]
    public void DeletingRemovesEverySegment()
    {
        Write("Pixel.mp4");
        Write("Pixel_part2.mp4");

        var vm = New();
        vm.Selected = vm.Recordings[0];
        vm.DeleteCommand.Execute(null);

        Assert.Empty(Directory.GetFiles(_folder, "*.mp4"));
        Assert.Empty(vm.Recordings);
    }

    [Fact]
    public void NothingCanBeDoneWithoutASelection()
    {
        Write("Pixel.mp4");

        var vm = New();

        Assert.False(vm.HasSelection);
        Assert.False(vm.DeleteCommand.CanExecute(null));
        Assert.False(vm.RenameCommand.CanExecute(null));
        Assert.False(vm.RevealCommand.CanExecute(null));
    }

    [Fact]
    public void SelectingFillsTheRenameBoxWithTheCurrentName()
    {
        // So renaming is an edit rather than retyping from nothing.
        Write("Pixel_part2.mp4");
        Write("Pixel.mp4");

        var vm = New();
        vm.Selected = vm.Recordings[0];

        Assert.Equal("Pixel", vm.RenameTo);
    }

    // --- Duration, where the build allows it --------------------------------

    [Fact]
    public void ABuildThatCannotReadMp4SaysNothingAboutLength()
    {
        // Rather than a column of "unknown", which is worse than no column.
        // This is what the bundle shipping on Windows does.
        if (RecordingProbe.IsSupported) return;

        Write("Pixel.mp4");

        var item = Assert.Single(New().Recordings);

        Assert.Null(item.Duration);
        Assert.False(item.HasDuration);
    }

    [Fact]
    public void AnUnreadableFileDoesNotStopTheGalleryListingIt()
    {
        // These are zero-filled bytes, not real MP4s. On a build that can read
        // them back, probing one fails — and a recording that cannot be parsed
        // must still appear, with its name, size and date.
        Write("Broken.mp4");

        var item = Assert.Single(New().Recordings);

        Assert.StartsWith("Broken", item.Title);
        Assert.Equal(1024, item.TotalBytes);
    }

    [Fact]
    public void ARecordingsLengthCoversEverySegment()
    {
        // The same rule as its size: the user paused, and that is one
        // recording. Asserted through the shared helper so the wording cannot
        // drift from what the gallery shows.
        var (total, unreadable) = RecordingSegments.SumDurations(
            [TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(45)]);

        Assert.Equal("1:15", RecordingSegments.DescribeDuration(total, unreadable));
    }

    [Fact]
    public void MkvRecordingsAreListedToo()
    {
        Write("Pixel.mkv");

        Assert.Single(New().Recordings);
    }
}
