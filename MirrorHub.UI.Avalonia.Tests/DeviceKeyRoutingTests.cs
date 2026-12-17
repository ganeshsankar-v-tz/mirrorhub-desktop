using MirrorHub.Core.Adb;
using MirrorHub.Core.Models;
using MirrorHub.Core.Settings;
using MirrorHub.UI.Avalonia.ViewModels;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// Which device a Ctrl+Alt chord reaches.
/// </summary>
/// <remarks>
/// The matching rules are tested in Core. What is here is the routing, and the
/// case that matters is the one where there is no obvious answer: a Power sent
/// to the wrong phone is not a small mistake.
/// </remarks>
public class DeviceKeyRoutingTests : IDisposable
{
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(), "mirrorhub-devicekeys-" + Guid.NewGuid().ToString("N"));

    public DeviceKeyRoutingTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { }
    }

    private MainViewModel New()
        => new(new AdbService("adb"), new SettingsStore(Path.Combine(_folder, "settings.json")));

    private static MirrorTileViewModel Tile(string serial, string model)
        => new(new AndroidDevice(serial, DeviceState.Online, DeviceTransport.Usb, model, null),
               new AdbService("adb"), "adb", "server");

    [Fact]
    public void AChordWithNoDeviceKeyIsNotClaimed()
    {
        // Or the window would swallow every Ctrl+Alt combination.
        var vm = New();
        vm.Tiles.Add(Tile("a", "Pixel"));

        Assert.False(vm.TrySendDeviceKey("Z", primary: true, alt: true, shift: false));
    }

    [Fact]
    public void ABareKeyIsNotClaimed()
    {
        // Typing "h" into a mirror has to reach the mirror.
        var vm = New();
        vm.Tiles.Add(Tile("a", "Pixel"));

        Assert.False(vm.TrySendDeviceKey("H", primary: false, alt: false, shift: false));
    }

    [Fact]
    public void WithNothingMirroredNothingIsSent()
    {
        // Not claimed either, so the keystroke is still free to do whatever
        // else it might mean.
        var vm = New();

        Assert.False(vm.TrySendDeviceKey("H", primary: true, alt: true, shift: false));
    }

    [Fact]
    public void ItGoesToTheFocusedDevice()
    {
        var vm = New();
        var a = Tile("a", "Pixel");
        var b = Tile("b", "Galaxy");
        vm.Tiles.Add(a);
        vm.Tiles.Add(b);

        vm.SelectedTile = a;
        vm.ToggleFocus(b);

        Assert.True(vm.TrySendDeviceKey("H", primary: true, alt: true, shift: false));

        // Named in the status line, because a key that goes to one of six
        // phones should say which.
        Assert.Contains("Galaxy", vm.StatusMessage);
        Assert.Contains("Home", vm.StatusMessage);
    }

    [Fact]
    public void WithNothingFocusedItGoesToTheSelection()
    {
        var vm = New();
        var a = Tile("a", "Pixel");
        vm.Tiles.Add(a);
        vm.SelectedTile = a;

        Assert.True(vm.TrySendDeviceKey("B", primary: true, alt: true, shift: false));
        Assert.Contains("Pixel", vm.StatusMessage);
    }

    [Fact]
    public void FullscreenWinsOverFocus()
    {
        // Whatever is filling the window is the device being driven.
        var vm = New();
        var a = Tile("a", "Pixel");
        var b = Tile("b", "Galaxy");
        vm.Tiles.Add(a);
        vm.Tiles.Add(b);

        vm.ToggleFocus(a);
        vm.ToggleFullscreen(b);

        Assert.True(vm.TrySendDeviceKey("H", primary: true, alt: true, shift: false));
        Assert.Contains("Galaxy", vm.StatusMessage);
    }

    [Fact]
    public void MirroredButNeitherFocusedNorSelectedSendsNothing()
    {
        // Rather than picking one. A Power sent to the wrong phone is not a
        // small mistake.
        var vm = New();
        vm.Tiles.Add(Tile("a", "Pixel"));
        vm.Tiles.Add(Tile("b", "Galaxy"));

        Assert.False(vm.TrySendDeviceKey("P", primary: true, alt: true, shift: false));
    }
}
