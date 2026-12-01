using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MapObservationLaunchTests
{
    [Theory]
    [InlineData(true, 0, 0L, true)]
    [InlineData(true, 19, 200L, true)]
    [InlineData(false, 27, 700L, false)]
    public void Arguments_RoundTripOnlyTheObservationRequest(bool auto, int pid, long started, bool dark)
    {
        var expected = new MapObservationLaunch(auto, pid, started, dark, "試験セット A");
        Assert.True(MapObservationLaunch.TryParse(expected.Arguments(), out var parsed));
        Assert.Equal(expected, parsed);
    }

    [Theory]
    [InlineData("manual", "0", "0", "dark")]
    [InlineData("auto", "0", "8", "light")]
    [InlineData("auto", "8", "0", "light")]
    [InlineData("auto", "-8", "1", "light")]
    [InlineData("auto", "8", "1", "--show-collector")]
    [InlineData("full", "8", "1", "dark")]
    public void TryParse_RejectsInvalidRequests(string mode, string pid, string started, string theme)
    {
        Assert.False(MapObservationLaunch.TryParse([MapObservationLaunch.Switch, mode, pid, started, theme, "="], out _));
    }
}
