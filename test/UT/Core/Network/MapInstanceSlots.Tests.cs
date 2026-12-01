using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MapInstanceSlotsTests
{
    private const string Path = @"C:\Demo\Worker.exe";
    private static readonly MapProcess First = new(90, "Worker.exe", Path, 1);
    private static readonly MapProcess Second = new(10, "Worker.exe", Path.ToLowerInvariant(), 2);

    [Fact]
    public void Update_KeepsSurvivorInItsSlotAndReusesVacancyOnlyForNewInstance()
    {
        var slots = new MapInstanceSlots();
        Update(slots, Second, First);
        Assert.Equal(0, slots.GetSlot(Path, First));
        Assert.Equal(1, slots.GetSlot(Path, Second));

        Update(slots, Second);
        Assert.Equal(1, slots.GetSlot(Path, Second));

        var reusedPid = First with { Started = 3 };
        Update(slots, Second, reusedPid);
        Assert.Equal(0, slots.GetSlot(Path, reusedPid));
        Assert.Equal(1, slots.GetSlot(Path, Second));
    }

    [Fact]
    public void Update_RestartsInitialOrderAfterAllInstancesExit()
    {
        var slots = new MapInstanceSlots();
        Update(slots, First, Second);
        Update(slots);
        var restarted = Second with { Started = 4 };
        Update(slots, restarted);
        Assert.Equal(0, slots.GetSlot(Path, restarted));
    }

    [Fact]
    public void Update_TemporaryMissingExecutablePathDoesNotReleaseLiveIdentity()
    {
        var slots = new MapInstanceSlots();
        Update(slots, First, Second);
        var third = new MapProcess(100, First.Name, Path, 3);
        Update(slots, First, Second with { Path = null }, third);
        Update(slots, First, Second, third);
        Assert.Equal(1, slots.GetSlot(Path, Second));
        Assert.Equal(2, slots.GetSlot(Path, third));
    }

    private static void Update(MapInstanceSlots slots, params MapProcess[] processes) =>
        slots.Update([Path], processes.ToDictionary(process => process.Pid));
}
