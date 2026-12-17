using System.Collections.ObjectModel;
using System.Collections.Specialized;
using MirrorHub.Core.Models;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// The point of DeviceListSync is that untouched devices keep their identity,
/// because WPF drops the ListBox selection whenever the selected item is
/// replaced or the collection is reset. These tests assert that directly:
/// same instance, and no Reset notification.
/// </summary>
public class DeviceListSyncTests
{
    private static AndroidDevice Dev(string serial, DeviceState state = DeviceState.Online,
        string? model = "Pixel")
        => new(serial, state, DeviceTransport.Usb, model, null);

    private static (ObservableCollection<AndroidDevice> List, List<NotifyCollectionChangedAction> Events)
        Track(params AndroidDevice[] initial)
    {
        var list = new ObservableCollection<AndroidDevice>(initial);
        var events = new List<NotifyCollectionChangedAction>();
        list.CollectionChanged += (_, e) => events.Add(e.Action);
        return (list, events);
    }

    [Fact]
    public void UnchangedList_RaisesNothing()
    {
        var (list, events) = Track(Dev("A"), Dev("B"));

        DeviceListSync.Apply(list, new[] { Dev("A"), Dev("B") });

        Assert.Empty(events);
    }

    [Fact]
    public void AddingADevice_KeepsTheExistingInstances()
    {
        var a = Dev("A");
        var (list, events) = Track(a);

        DeviceListSync.Apply(list, new[] { a, Dev("B") });

        Assert.Equal(new[] { "A", "B" }, list.Select(d => d.Serial));
        // The selected device must survive as the same object, or WPF clears it.
        Assert.Same(a, list[0]);
        Assert.Equal(new[] { NotifyCollectionChangedAction.Add }, events);
    }

    [Fact]
    public void RemovingADevice_LeavesTheOthersAlone()
    {
        var a = Dev("A");
        var (list, events) = Track(a, Dev("B"));

        DeviceListSync.Apply(list, new[] { a });

        Assert.Same(a, Assert.Single(list));
        Assert.Equal(new[] { NotifyCollectionChangedAction.Remove }, events);
    }

    [Fact]
    public void StateChange_ReplacesOnlyThatRow()
    {
        var a = Dev("A");
        var (list, events) = Track(a, Dev("B", DeviceState.Unauthorized));

        DeviceListSync.Apply(list, new[] { a, Dev("B", DeviceState.Online) });

        Assert.Same(a, list[0]);                       // untouched neighbour
        Assert.Equal(DeviceState.Online, list[1].State);
        Assert.Equal(new[] { NotifyCollectionChangedAction.Replace }, events);
    }

    [Fact]
    public void ModelAppearingLater_UpdatesInPlace()
    {
        // adb reports a bare serial first and fills in `model:` a poll later.
        var (list, _) = Track(Dev("A", model: null));

        DeviceListSync.Apply(list, new[] { Dev("A", model: "SM_G991B") });

        Assert.Equal("SM_G991B", Assert.Single(list).Model);
    }

    [Fact]
    public void Reordering_MovesInsteadOfRebuilding()
    {
        var a = Dev("A");
        var b = Dev("B");
        var (list, events) = Track(a, b);

        DeviceListSync.Apply(list, new[] { b, a });

        Assert.Equal(new[] { "B", "A" }, list.Select(d => d.Serial));
        Assert.Same(b, list[0]);
        Assert.Same(a, list[1]);
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, events);
    }

    [Fact]
    public void EmptyFreshList_ClearsEverything()
    {
        var (list, _) = Track(Dev("A"), Dev("B"));

        DeviceListSync.Apply(list, Array.Empty<AndroidDevice>());

        Assert.Empty(list);
    }

    [Fact]
    public void FullSwap_EndsWithExactlyTheFreshList()
    {
        var (list, _) = Track(Dev("A"), Dev("B"));

        DeviceListSync.Apply(list, new[] { Dev("C"), Dev("D"), Dev("E") });

        Assert.Equal(new[] { "C", "D", "E" }, list.Select(d => d.Serial));
    }
}
