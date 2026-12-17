using MirrorHub.Core.Adb;
using MirrorHub.Core.Models;
using MirrorHub.Core.Settings;
using MirrorHub.UI.Avalonia.ViewModels;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// Expanding one tile to fill the stage, with more than one device present.
/// </summary>
/// <remarks>
/// This is the case a single-device check cannot reach. Every tile shares one
/// gesture handler, so the question "which tile did that come from" only has a
/// wrong answer once there are two.
/// </remarks>
public class StageTests : IDisposable
{
    private readonly string _settingsPath = Path.Combine(
        Path.GetTempPath(), "mirrorhub-fs-" + Guid.NewGuid().ToString("N") + ".json");

    public void Dispose()
    {
        try { File.Delete(_settingsPath); } catch { }
    }

    private MainViewModel NewViewModel()
    {
        // A settings file of its own. Sharing the real one would make the
        // result depend on whichever view mode the developer last chose, and
        // saving a preference here would quietly rewrite it.
        //
        // Start() is what reaches outside the process — an adb poll and an HTTP
        // request. Constructing without it is the whole point of the split.
        var adb = new AdbService("adb");
        return new MainViewModel(adb, new SettingsStore(_settingsPath));
    }

    private static MirrorTileViewModel Tile(string serial, string model)
        => new(
            new AndroidDevice(serial, DeviceState.Online, DeviceTransport.Tcp, model, model),
            new AdbService("adb"),
            "adb",
            "scrcpy-server");

    [Fact]
    public void ExpandingActsOnTheTileItWasAskedFor()
    {
        var vm = NewViewModel();
        var a = Tile("a", "Pixel");
        var b = Tile("b", "Galaxy");
        vm.Tiles.Add(a);
        vm.Tiles.Add(b);

        vm.ToggleFullscreen(b);

        Assert.Same(b, vm.FullscreenTile);
        Assert.True(vm.IsFullscreen);
    }

    [Fact]
    public void ExpandingTheAlreadyExpandedTileReturnsToTheGrid()
    {
        var vm = NewViewModel();
        var a = Tile("a", "Pixel");
        vm.Tiles.Add(a);

        vm.ToggleFullscreen(a);
        vm.ToggleFullscreen(a);

        Assert.Null(vm.FullscreenTile);
        Assert.False(vm.IsFullscreen);
    }

    [Fact]
    public void ExpandingADifferentTileSwapsRatherThanClosing()
    {
        var vm = NewViewModel();
        var a = Tile("a", "Pixel");
        var b = Tile("b", "Galaxy");
        vm.Tiles.Add(a);
        vm.Tiles.Add(b);

        vm.ToggleFullscreen(a);
        vm.ToggleFullscreen(b);

        Assert.Same(b, vm.FullscreenTile);
    }

    [Fact]
    public void TheStageShowsExactlyOneThing()
    {
        var vm = NewViewModel();
        var a = Tile("a", "Pixel");
        vm.Tiles.Add(a);

        // Grid by default.
        Assert.True(vm.IsGridView);
        Assert.False(vm.IsTabsView);
        Assert.False(vm.IsFullscreen);

        vm.ToggleFullscreen(a);

        // Expanding hides both of the others, or the stage would stack them.
        Assert.True(vm.IsFullscreen);
        Assert.False(vm.IsGridView);
        Assert.False(vm.IsTabsView);
    }

    [Fact]
    public void TabsModeAlsoYieldsToTheExpandedTile()
    {
        var vm = NewViewModel();
        var a = Tile("a", "Pixel");
        vm.Tiles.Add(a);

        vm.ViewMode = ViewMode.Tabs;
        Assert.True(vm.IsTabsView);

        vm.ToggleFullscreen(a);

        Assert.False(vm.IsTabsView);
        Assert.True(vm.IsFullscreen);
    }

    [Fact]
    public async Task ClosingTheExpandedTileReturnsToTheGrid()
    {
        var vm = NewViewModel();
        var a = Tile("a", "Pixel");
        var b = Tile("b", "Galaxy");
        vm.Tiles.Add(a);
        vm.Tiles.Add(b);

        vm.ToggleFullscreen(a);
        await vm.CloseAsync(a);

        // Otherwise the stage shows a tile that is no longer mirroring, with no
        // obvious way back.
        Assert.Null(vm.FullscreenTile);
        Assert.False(vm.IsFullscreen);
        Assert.True(vm.IsGridView);
    }

    [Fact]
    public async Task StoppingEverythingLeavesTheExpandedView()
    {
        var vm = NewViewModel();
        vm.Tiles.Add(Tile("a", "Pixel"));
        vm.ToggleFullscreen(vm.Tiles[0]);

        await vm.StopAllCommand.ExecuteAsync(null);

        Assert.Null(vm.FullscreenTile);
        Assert.Empty(vm.Tiles);
    }

    [Fact]
    public void ExitingWithNothingExpandedIsHarmless()
    {
        var vm = NewViewModel();

        vm.ExitStageCommand.Execute(null);

        Assert.Null(vm.FullscreenTile);
    }

    // --- Reordering ---------------------------------------------------------

    [Fact]
    public void DraggingATileMovesItInTheGrid()
    {
        var vm = NewViewModel();
        foreach (var serial in new[] { "a", "b", "c" })
            vm.Tiles.Add(Tile(serial, serial.ToUpperInvariant()));

        vm.ReorderTiles("c", "a");

        Assert.Equal(["c", "a", "b"], vm.Tiles.Select(t => t.Serial));
    }

    [Fact]
    public void DraggingRightwardsLandsAfterTheTarget()
    {
        // The off-by-one case: with the tile still in the list, an index taken
        // before the removal is one short for every move to the right.
        var vm = NewViewModel();
        foreach (var serial in new[] { "a", "b", "c" })
            vm.Tiles.Add(Tile(serial, serial.ToUpperInvariant()));

        vm.ReorderTiles("a", "c");

        Assert.Equal(["b", "c", "a"], vm.Tiles.Select(t => t.Serial));
    }

    [Fact]
    public void ReorderingKeepsEveryTile()
    {
        var vm = NewViewModel();
        foreach (var serial in new[] { "a", "b", "c", "d" })
            vm.Tiles.Add(Tile(serial, serial.ToUpperInvariant()));

        vm.ReorderTiles("d", "b");

        Assert.Equal(4, vm.Tiles.Count);
        Assert.Equal(["a", "b", "c", "d"], vm.Tiles.Select(t => t.Serial).OrderBy(s => s));
    }

    [Fact]
    public void DroppingATileOnItselfChangesNothing()
    {
        var vm = NewViewModel();
        foreach (var serial in new[] { "a", "b" })
            vm.Tiles.Add(Tile(serial, serial.ToUpperInvariant()));

        vm.ReorderTiles("a", "a");

        Assert.Equal(["a", "b"], vm.Tiles.Select(t => t.Serial));
    }

    [Fact]
    public void TheArrangementSurvivesReopening()
    {
        // The point of remembering it: adb returns devices in its own order,
        // which changes as things are plugged and unplugged.
        var vm = NewViewModel();
        foreach (var serial in new[] { "a", "b", "c" })
            vm.Tiles.Add(Tile(serial, serial.ToUpperInvariant()));

        vm.ReorderTiles("c", "a");

        var saved = new SettingsStore(_settingsPath).Load().Ui.TileOrder;

        Assert.Equal(["c", "a", "b"], saved);
    }

    // --- Focus mode, and how it composes with fullscreen --------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SwitchingLayoutsExitsFocusAndKeepsBothTiles(bool grid)
    {
        var vm = NewViewModel();
        var first = Tile("a", "Pixel");
        var second = Tile("b", "Galaxy");
        vm.Tiles.Add(first);
        vm.Tiles.Add(second);
        vm.SelectedDevice = second.Device;
        Assert.True(second.IsSelected);
        Assert.False(first.IsSelected);
        vm.ToggleFocusOnSelectionCommand.Execute(null);
        Assert.Same(second, vm.FocusedTile);

        if (grid) vm.ShowGridCommand.Execute(null);
        else vm.ShowTabsCommand.Execute(null);

        Assert.False(vm.IsFocusMode);
        Assert.Equal(grid, vm.IsGridView);
        Assert.Equal(!grid, vm.IsTabsView);
        Assert.Equal([first, second], vm.Tiles);
    }

    [Fact]
    public void FocusPutsOneDeviceOnTheStageAndTheRestInTheFilmstrip()
    {
        var vm = NewViewModel();
        var a = Tile("a", "Pixel");
        var b = Tile("b", "Galaxy");
        var c = Tile("c", "Xperia");
        vm.Tiles.Add(a); vm.Tiles.Add(b); vm.Tiles.Add(c);

        vm.ToggleFocus(b);

        Assert.True(vm.IsFocusMode);
        Assert.Same(b, vm.FocusedTile);
        Assert.Equal([a, c], vm.Filmstrip);
    }

    [Fact]
    public void FocusKeepsTheChromeAndFullscreenDoesNot()
    {
        // The whole difference between the two. Fullscreen is for watching one
        // device; focus is for working on one while the others stay visible.
        var vm = NewViewModel();
        var a = Tile("a", "Pixel");
        vm.Tiles.Add(a);

        vm.ToggleFocus(a);
        Assert.True(vm.IsChromeVisible);

        vm.ToggleFullscreen(a);
        Assert.False(vm.IsChromeVisible);
    }

    [Fact]
    public void LeavingFullscreenReturnsToFocusModeRatherThanTheGrid()
    {
        // They compose. Dropping two levels on one keypress throws away the
        // arrangement the user was working in.
        var vm = NewViewModel();
        var a = Tile("a", "Pixel");
        var b = Tile("b", "Galaxy");
        vm.Tiles.Add(a); vm.Tiles.Add(b);

        vm.ToggleFocus(a);
        vm.ToggleFullscreen(a);

        vm.ExitStageCommand.Execute(null);

        Assert.False(vm.IsFullscreen);
        Assert.True(vm.IsFocusMode);

        vm.ExitStageCommand.Execute(null);

        Assert.False(vm.IsFocusMode);
        Assert.True(vm.IsGridView);
    }

    [Fact]
    public void TheStageShowsExactlyOneLayoutAtATime()
    {
        var vm = NewViewModel();
        var a = Tile("a", "Pixel");
        vm.Tiles.Add(a);

        foreach (var check in new Action[]
                 {
                     () => { },
                     () => vm.ToggleFocus(a),
                     () => vm.ToggleFullscreen(a),
                 })
        {
            check();

            var showing = new[] { vm.IsGridView, vm.IsTabsView, vm.IsFocusMode, vm.IsFullscreen }
                .Count(on => on);

            Assert.Equal(1, showing);
        }
    }

    [Fact]
    public void SteppingFocusWalksTheBenchAndWraps()
    {
        // So a user can move along the bench without going back to the grid
        // to pick the next one.
        var vm = NewViewModel();
        var a = Tile("a", "Pixel");
        var b = Tile("b", "Galaxy");
        vm.Tiles.Add(a); vm.Tiles.Add(b);

        vm.ToggleFocus(a);

        vm.FocusNext(+1);
        Assert.Same(b, vm.FocusedTile);

        vm.FocusNext(+1);
        Assert.Same(a, vm.FocusedTile);
    }

    [Fact]
    public void SteppingFocusDoesNothingOutsideFocusMode()
    {
        var vm = NewViewModel();
        vm.Tiles.Add(Tile("a", "Pixel"));

        vm.FocusNext(+1);

        Assert.Null(vm.FocusedTile);
        Assert.True(vm.IsGridView);
    }

    [Fact]
    public async Task LosingTheFocusedDeviceMovesFocusRatherThanDroppingToTheGrid()
    {
        // Mid-task, a phone is unplugged. Being thrown back to a grid is worse
        // than being moved to the next device along.
        var vm = NewViewModel();
        var a = Tile("a", "Pixel");
        var b = Tile("b", "Galaxy");
        vm.Tiles.Add(a); vm.Tiles.Add(b);

        vm.ToggleFocus(a);
        await vm.CloseAsync(a);

        Assert.True(vm.IsFocusMode);
        Assert.Same(b, vm.FocusedTile);
    }

    [Fact]
    public async Task LosingTheLastDeviceDoesLeaveFocusMode()
    {
        // There is nothing left to move focus to, so the grid is correct here.
        var vm = NewViewModel();
        var a = Tile("a", "Pixel");
        vm.Tiles.Add(a);

        vm.ToggleFocus(a);
        await vm.CloseAsync(a);

        Assert.False(vm.IsFocusMode);
        Assert.Null(vm.FocusedTile);
        Assert.Empty(vm.Filmstrip);
    }

    [Fact]
    public void AFilmstripIsEmptyWithOnlyOneDevice()
    {
        var vm = NewViewModel();
        var a = Tile("a", "Pixel");
        vm.Tiles.Add(a);

        vm.ToggleFocus(a);

        Assert.Empty(vm.Filmstrip);
    }
}
