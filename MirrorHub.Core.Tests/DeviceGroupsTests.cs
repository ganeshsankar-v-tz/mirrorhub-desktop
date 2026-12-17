using MirrorHub.Core.Models;
using MirrorHub.Core.Settings;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// Named sets of devices.
/// </summary>
/// <remarks>
/// A group is a filter someone got tired of retyping. The cases worth pinning
/// down are the ones where the bench has changed since it was saved, which is
/// most of the time.
/// </remarks>
public class DeviceGroupsTests
{
    private static List<DeviceGroup> Groups() => new();

    // --- Saving ---------------------------------------------------------------

    [Fact]
    public void AGroupIsStoredUnderItsName()
    {
        var groups = Groups();

        Assert.True(DeviceGroups.Save(groups, "Tablets", ["a", "b"]));

        var saved = Assert.Single(groups);
        Assert.Equal("Tablets", saved.Name);
        Assert.Equal(["a", "b"], saved.Serials);
    }

    [Fact]
    public void SavingUnderAnExistingNameReplacesIt()
    {
        // "Save this selection as Tablets" means the selection. Quietly
        // keeping a device just removed from it is the more surprising
        // reading.
        var groups = Groups();
        DeviceGroups.Save(groups, "Tablets", ["a", "b"]);
        DeviceGroups.Save(groups, "tablets", ["c"]);

        var saved = Assert.Single(groups);
        Assert.Equal(["c"], saved.Serials);
    }

    [Fact]
    public void AnEmptyGroupIsNotStored()
    {
        // It cannot be selected or mirrored, and in a list it reads as a group
        // whose devices are all unplugged — a different thing entirely.
        var groups = Groups();

        Assert.False(DeviceGroups.Save(groups, "Nothing", []));
        Assert.Empty(groups);
    }

    [Fact]
    public void AGroupWithNoNameIsNotStored()
    {
        var groups = Groups();

        Assert.False(DeviceGroups.Save(groups, null, ["a"]));
        Assert.False(DeviceGroups.Save(groups, "   ", ["a"]));
        Assert.Empty(groups);
    }

    [Fact]
    public void TheNameIsTrimmed()
    {
        var groups = Groups();
        DeviceGroups.Save(groups, "  Tablets  ", ["a"]);

        Assert.Equal("Tablets", groups[0].Name);
    }

    [Fact]
    public void DuplicateSerialsAreStoredOnce()
    {
        var groups = Groups();
        DeviceGroups.Save(groups, "Tablets", ["a", "A", "b"]);

        Assert.Equal(2, groups[0].Serials.Count);
    }

    // --- Finding and deleting -------------------------------------------------

    [Fact]
    public void AGroupIsFoundRegardlessOfCase()
    {
        var groups = Groups();
        DeviceGroups.Save(groups, "Tablets", ["a"]);

        Assert.NotNull(DeviceGroups.Find(groups, "TABLETS"));
        Assert.NotNull(DeviceGroups.Find(groups, " tablets "));
        Assert.Null(DeviceGroups.Find(groups, "Phones"));
    }

    [Fact]
    public void DeletingRemovesJustThatGroup()
    {
        var groups = Groups();
        DeviceGroups.Save(groups, "Tablets", ["a"]);
        DeviceGroups.Save(groups, "Phones", ["b"]);

        Assert.True(DeviceGroups.Delete(groups, "tablets"));

        Assert.Equal("Phones", Assert.Single(groups).Name);
    }

    [Fact]
    public void DeletingSomethingThatIsNotThereIsHarmless()
    {
        var groups = Groups();

        Assert.False(DeviceGroups.Delete(groups, "Tablets"));
        Assert.False(DeviceGroups.Delete(groups, null));
    }

    // --- When the bench has changed -------------------------------------------

    [Fact]
    public void OnlyMembersThatArePresentComeBack()
    {
        // The usual case: the group was saved when six phones were plugged in
        // and two of them are now in someone's pocket.
        var group = new DeviceGroup { Name = "Tablets", Serials = ["a", "b", "c"] };

        Assert.Equal(["a", "c"], DeviceGroups.MembersPresent(group, ["a", "c", "d"]));
    }

    [Fact]
    public void TheOrderIsTheBenchsNotTheGroups()
    {
        // A filtered list should keep the shape the user has learned, rather
        // than being reordered by which group they picked.
        var group = new DeviceGroup { Name = "Tablets", Serials = ["c", "a"] };

        Assert.Equal(["a", "c"], DeviceGroups.MembersPresent(group, ["a", "b", "c"]));
    }

    [Fact]
    public void NoGroupMeansEverything()
    {
        Assert.Equal(["a", "b"], DeviceGroups.MembersPresent(null, ["a", "b"]));
    }

    [Fact]
    public void AGroupWithNoneOfItsDevicesPresentIsEmptyNotEverything()
    {
        // Falling back to the full list would silently ignore the filter.
        var group = new DeviceGroup { Name = "Tablets", Serials = ["x"] };

        Assert.Empty(DeviceGroups.MembersPresent(group, ["a", "b"]));
    }

    // --- How it reads ---------------------------------------------------------

    [Fact]
    public void AWholeGroupIsDescribedByItsSize()
    {
        var group = new DeviceGroup { Name = "Tablets", Serials = ["a", "b"] };

        Assert.Equal("Tablets · 2 devices", DeviceGroups.Describe(group, ["a", "b"]));
    }

    [Fact]
    public void APartlyPresentGroupSaysHowMuchOfItIsHere()
    {
        // Otherwise a user seeing one device concludes the group is broken
        // rather than the bench incomplete.
        var group = new DeviceGroup { Name = "Tablets", Serials = ["a", "b", "c"] };

        Assert.Equal("Tablets · 1 of 3 here", DeviceGroups.Describe(group, ["a"]));
    }

    [Fact]
    public void AGroupWithNothingPresentStillSaysSo()
    {
        var group = new DeviceGroup { Name = "Tablets", Serials = ["a"] };

        Assert.Equal("Tablets · 0 of 1 here", DeviceGroups.Describe(group, []));
    }
}
