using Xunit;

namespace ShareFileWatch;

public sealed class KeyedWorkTests
{
    [Fact]
    public void ClaimsOnlyIdleKeysUsingSameComparerAndKeepsInputsInOrder()
    {
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "slow" };
        (string Key, int Order)[] items = [("SLOW", 1), ("fast", 2), ("FAST", 3), ("ready", 4)];
        var groups = KeyedWork.Claim(items, item => item.Key, active);
        Assert.Equal(new[] { "fast", "ready" }, groups.Select(g => g.Key));
        Assert.Equal(new[] { 2, 3 }, groups[0].Select(i => i.Order));
        Assert.Empty(KeyedWork.Claim(items, item => item.Key, active));
        active.Remove("slow");
        Assert.Equal("SLOW", Assert.Single(KeyedWork.Claim(items, item => item.Key, active)).Key);
    }
}
