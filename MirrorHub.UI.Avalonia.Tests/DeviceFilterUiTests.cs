using MirrorHub.Core.Adb;
using MirrorHub.Core.Models;
using MirrorHub.Core.Settings;
using MirrorHub.UI.Avalonia.ViewModels;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// The device filter, as the shell uses it.
/// </summary>
/// <remarks>
/// The matching rules are tested in Core. What is tested here is the part that
/// only exists once there is a list and a selection: that filtering hides rows
/// without changing what the fleet is, and that a selection which the filter
/// has hidden does not stay selected.
/// </remarks>
public class DeviceFilterUiTests : IDisposable
{
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(), "mirrorhub-filter-" + Guid.NewGuid().ToString("N"));

    public DeviceFilterUiTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { }
    }

    private MainViewModel New()
        => new(new AdbService("adb"), new SettingsStore(Path.Combine(_folder, "settings.json")));

    private static AndroidDevice Device(string serial, string model)
        => new(serial, DeviceState.Online, DeviceTransport.Usb, model, null);

    /// <summary>
    /// Fills the list the way the device watcher would.
    /// </summary>
    /// <remarks>
    /// Nothing else is needed: the view model filters off the collection's own
    /// change notification, so adding to it is the whole of what the watcher
    /// does that matters here.
    /// </remarks>
    private static MainViewModel WithDevices(MainViewModel vm, params AndroidDevice[] devices)
    {
        foreach (var device in devices) vm.Devices.Add(device);
        return vm;
    }

    [Fact]
    public void WithNoQueryEveryDeviceIsVisible()
    {
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"), Device("B2", "Galaxy S21"));

        Assert.Equal(2, vm.VisibleDevices.Count);
        Assert.False(vm.IsFiltering);
    }

    [Fact]
    public void AQueryHidesTheRestWithoutChangingTheFleet()
    {
        // "Mirror all online" means all of them, not all the ones matching
        // whatever is in the search box.
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"), Device("B2", "Galaxy S21"));

        vm.DeviceQuery = "pixel";

        Assert.Single(vm.VisibleDevices);
        Assert.Equal(2, vm.Devices.Count);
        Assert.True(vm.IsFiltering);
    }

    [Fact]
    public void ASelectionTheFilterHidesDoesNotStaySelected()
    {
        // Acting on a device that is no longer on screen is how the wrong
        // phone gets mirrored.
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"), Device("B2", "Galaxy S21"));

        vm.SelectedDevice = vm.Devices.Single(d => d.Serial == "B2");
        vm.DeviceQuery = "pixel";

        Assert.NotEqual("B2", vm.SelectedDevice?.Serial);
    }

    [Fact]
    public void ASelectionThatSurvivesTheFilterIsKept()
    {
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"), Device("B2", "Galaxy S21"));

        vm.SelectedDevice = vm.Devices.Single(d => d.Serial == "A1");
        vm.DeviceQuery = "pixel";

        Assert.Equal("A1", vm.SelectedDevice?.Serial);
    }

    [Fact]
    public void ClearingTheFilterBringsEverythingBack()
    {
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"), Device("B2", "Galaxy S21"));

        vm.DeviceQuery = "pixel";
        vm.ClearDeviceQueryCommand.Execute(null);

        Assert.Equal(2, vm.VisibleDevices.Count);
        Assert.Null(vm.DeviceQuery);
        Assert.False(vm.IsFiltering);
    }

    [Fact]
    public void AnEmptyResultSaysWhichCaseItIs()
    {
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"));

        vm.DeviceQuery = "nothing-like-this";

        Assert.Empty(vm.VisibleDevices);
        Assert.Contains("nothing-like-this", vm.EmptyDeviceListMessage);
        Assert.DoesNotContain("Plug one in", vm.EmptyDeviceListMessage);
    }

    [Fact]
    public void AnEmptyFleetStillAsksForADevice()
    {
        var vm = New();

        Assert.Contains("Plug one in", vm.EmptyDeviceListMessage);
    }

    [Fact]
    public void ANewDeviceArrivingWhileFilteringObeysTheFilter()
    {
        // A device arriving while a query is set is the case where a filter
        // quietly stops applying. It cannot here: the filter hangs off the
        // collection's own notification rather than off whoever rebuilt it.
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"));
        vm.DeviceQuery = "pixel";

        vm.Devices.Add(Device("B2", "Galaxy S21"));

        Assert.Single(vm.VisibleDevices);
        Assert.Equal("A1", vm.VisibleDevices[0].Serial);
    }

    [Fact]
    public void ADeviceUnpluggedWhileFilteringLeavesTheVisibleList()
    {
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"), Device("A2", "Pixel 6"));
        vm.DeviceQuery = "pixel";

        Assert.Equal(2, vm.VisibleDevices.Count);

        vm.Devices.Remove(vm.Devices.Single(d => d.Serial == "A2"));

        Assert.Single(vm.VisibleDevices);
    }

    // --- Groups ---------------------------------------------------------------

    [Fact]
    public void SavingAGroupNamesWhateverTheListIsShowing()
    {
        // The tedious half of making a group is picking the devices, and the
        // filter has just done it.
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"), Device("B2", "Galaxy S21"), Device("C3", "Pixel 6"));

        vm.DeviceQuery = "pixel";
        vm.NewGroupName = "Pixels";
        vm.SaveGroupCommand.Execute(null);

        var group = Assert.Single(vm.Groups);
        Assert.Equal("Pixels", group.Name);
        Assert.Equal(["A1", "C3"], group.Group.Serials);
    }

    [Fact]
    public void AGroupWithNoNameIsNotSaved()
    {
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"));

        vm.NewGroupName = "   ";

        Assert.False(vm.SaveGroupCommand.CanExecute(null));
        Assert.Empty(vm.Groups);
    }

    [Fact]
    public void AGroupCannotBeSavedWithNothingVisible()
    {
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"));

        vm.DeviceQuery = "nothing-like-this";
        vm.NewGroupName = "Empty";

        Assert.False(vm.SaveGroupCommand.CanExecute(null));
    }

    [Fact]
    public void SelectingAGroupNarrowsTheListWithoutChangingTheFleet()
    {
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"), Device("B2", "Galaxy S21"));

        vm.DeviceQuery = "pixel";
        vm.NewGroupName = "Pixels";
        vm.SaveGroupCommand.Execute(null);
        vm.DeviceQuery = null;

        vm.SelectedGroup = vm.Groups.Single();

        Assert.Single(vm.VisibleDevices);
        Assert.Equal(2, vm.Devices.Count);
        Assert.True(vm.IsFiltering);
    }

    [Fact]
    public void AGroupAndTheTextFilterNarrowTogether()
    {
        // "The tablets, the one called Bench 3" is an ordinary thing to want.
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"), Device("A2", "Pixel 6"), Device("B2", "Galaxy"));

        vm.DeviceQuery = "pixel";
        vm.NewGroupName = "Pixels";
        vm.SaveGroupCommand.Execute(null);

        vm.SelectedGroup = vm.Groups.Single();
        vm.DeviceQuery = "8";

        Assert.Equal("A1", Assert.Single(vm.VisibleDevices).Serial);
    }

    [Fact]
    public void AGroupSaysHowMuchOfItIsHere()
    {
        // A group of three showing one means two are unplugged, and a user who
        // cannot see that concludes the group is broken.
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"), Device("A2", "Pixel 6"));

        vm.DeviceQuery = "pixel";
        vm.NewGroupName = "Pixels";
        vm.SaveGroupCommand.Execute(null);

        Assert.Contains("2 devices", vm.Groups.Single().Description);

        vm.Devices.Remove(vm.Devices.Single(d => d.Serial == "A2"));

        Assert.Contains("1 of 2 here", vm.Groups.Single().Description);
    }

    [Fact]
    public void DeletingAGroupReturnsToTheWholeFleet()
    {
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"), Device("B2", "Galaxy"));

        vm.DeviceQuery = "pixel";
        vm.NewGroupName = "Pixels";
        vm.SaveGroupCommand.Execute(null);
        vm.DeviceQuery = null;

        vm.DeleteGroupCommand.Execute(null);

        Assert.Empty(vm.Groups);
        Assert.Null(vm.SelectedGroup);
        Assert.Equal(2, vm.VisibleDevices.Count);
    }

    [Fact]
    public void GroupsSurviveARestart()
    {
        // They are settings, not view state — that is the whole reason they
        // are not just the filter box.
        var vm = New();
        WithDevices(vm, Device("A1", "Pixel 8"));
        vm.NewGroupName = "Pixels";
        vm.SaveGroupCommand.Execute(null);

        var reopened = New();
        WithDevices(reopened, Device("A1", "Pixel 8"));

        Assert.Equal("Pixels", Assert.Single(reopened.Groups).Name);
    }
}
