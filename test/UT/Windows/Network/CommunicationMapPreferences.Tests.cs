using Xunit;

namespace ShareFileWatch.Tests;

public sealed class CommunicationMapPreferencesTests
{
    [Fact]
    public void Load_OldSettingsKeepAliasesAndUseDisplayDefaults()
    {
        using var temporary = new SettingsFixture();
        File.WriteAllText(temporary.Path, """{"Aliases":{"tcp":"制御"},"Groups":{"試験":["sample.exe"]}}""");
        var preferences = CommunicationMapSettings.Load(temporary.Path);
        Assert.Equal(new MapDisplayPreferences(), preferences.Display);
        Assert.Equal(new MapReplayPaneLayout(), preferences.ReplayPanes);
        Assert.Equal("制御", preferences.Aliases["tcp"]);
        Assert.Equal("sample.exe", Assert.Single(preferences.Groups["試験"]));
    }

    [Theory]
    [InlineData("horizontal", 0.3, "horizontal", 0.3)]
    [InlineData("vertical", 0.4, "vertical", 0.4)]
    [InlineData("tabs", 0.6, "tabs", 0.6)]
    [InlineData("invalid", 2.0, "horizontal", 0.85)]
    public void ReplayPanes_RoundTripsIndependentlyFromSetData(string mode, double ratio, string expectedMode, double expectedRatio)
    {
        using var temporary = new SettingsFixture();
        CommunicationMapSettings.Save(new()
        {
            ReplayPanes = new(mode, true, ratio, true),
            Groups = new() { ["試験"] = ["sample.exe"] },
            MapBoundary = 450
        }, temporary.Path);
        var loaded = CommunicationMapSettings.Load(temporary.Path);
        Assert.Equal(new MapReplayPaneLayout(expectedMode, true, expectedRatio, true), loaded.ReplayPanes);
        Assert.Equal(450, loaded.MapBoundary);
        Assert.Equal("sample.exe", Assert.Single(loaded.Groups["試験"]));
    }

    [Fact]
    public void Save_RoundTripsDisplaySettingsWithoutDroppingGroups()
    {
        using var temporary = new SettingsFixture();
        var preferences = new CommunicationMapPreferences
        {
            Display = new(6, false, true, false, false, AlwaysObserve: true, TraceVisibleHosts: true, PreferStraightLinks: false, TraceRefreshSeconds: 180),
            Groups = new() { ["試験"] = ["sample.exe"] }
        };
        CommunicationMapSettings.Save(preferences, temporary.Path);
        var reloaded = CommunicationMapSettings.Load(temporary.Path);
        Assert.Equal(preferences.Display, reloaded.Display);
        Assert.Equal("sample.exe", Assert.Single(reloaded.Groups["試験"]));
    }

    [Fact]
    public void Load_DoesNotWidenAnOptInThatOnlyCoveredRegisteredAddresses()
    {
        using var temporary = new SettingsFixture();
        File.WriteAllText(temporary.Path, """{"Aliases":{},"Groups":{},"Display":{"AutoTrace":true,"TraceTargets":"192.0.2.1","AlwaysObserve":true}}""");
        var display = CommunicationMapSettings.Load(temporary.Path).Display;
        Assert.False(display.TraceVisibleHosts);
        Assert.True(display.AlwaysObserve);
        Assert.Equal(300, display.TraceRefreshSeconds);
    }

    [Fact]
    public void ProcessDisplayName_RoundTripsByFullPathAndSharesNameAcrossPids()
    {
        using var temporary = new SettingsFixture();
        var preferences = new CommunicationMapPreferences();
        preferences.ProcessNames[@"C:\BenchA\Worker.exe"] = "データ受信";
        CommunicationMapSettings.Save(preferences, temporary.Path);
        var reloaded = CommunicationMapSettings.Load(temporary.Path);

        Assert.Equal("データ受信", reloaded.ProcessDisplayName(new(1, "Worker.exe", @"C:\BenchA\Worker.exe", 10)));
        Assert.Equal("データ受信", reloaded.ProcessDisplayName(new(2, "Worker.exe", @"c:\bencha\worker.exe", 20)));
        Assert.Equal("Worker.exe", reloaded.ProcessDisplayName(new(3, "Worker.exe", @"C:\BenchB\Worker.exe", 30)));
        Assert.Equal("Worker.exe", reloaded.ProcessDisplayName(new(4, "Worker.exe", null, 40)));
        Assert.True(reloaded.ProcessNames.Remove(@"c:\BENCHA\worker.exe"));
        Assert.Equal("Worker.exe", reloaded.ProcessDisplayName(new(1, "Worker.exe", @"C:\BenchA\Worker.exe", 10)));
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(900, 15)]
    public void Load_ClampsRefreshIntervalOutsideSupportedRange(int requested, int expected)
    {
        using var temporary = new SettingsFixture();
        CommunicationMapSettings.Save(new() { Display = new(requested) }, temporary.Path);
        Assert.Equal(expected, CommunicationMapSettings.Load(temporary.Path).Display.RefreshSeconds);
    }

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 12)]
    public void SnapshotRefreshSeconds_UsesTheFixedCadenceOnlyForContinuousEtw(bool always, int expected)
    {
        var display = new MapDisplayPreferences(12, AlwaysObserve: always);
        Assert.Equal(expected, display.SnapshotRefreshSeconds);
        Assert.Equal(12, display.RefreshSeconds);
    }

    [Theory]
    [InlineData(0, 30)]
    [InlineData(6000, 3600)]
    public void Normalize_ClampsRouteCheckInterval(int value, int expected) =>
        Assert.Equal(expected, new MapDisplayPreferences(TraceRefreshSeconds: value).Normalize().TraceRefreshSeconds);

    [Fact]
    public void Save_RoundTripsIndependentSetPositionsBoundaryAndBundling()
    {
        using var temporary = new SettingsFixture();
        var preferences = new CommunicationMapPreferences { MapBoundary = 710, Display = new(BundleByAddress: true) };
        const string path = @"C:\Bench\Worker.exe";
        foreach (var (group, x, y, boundary) in new[] { ("A", 120, 80, 550), ("B", 240, 160, 650) })
        {
            preferences.Groups[group] = [path];
            preferences.SetLayouts[group] = new() { Boundary = boundary };
            preferences.SetLayouts[group].Positions.Add(MapSetLayout.Key(path, 0), new(x, y));
            preferences.SetLayouts[group].Sizes.Add(MapSetLayout.Key(path, 0), new(x + 100, y));
        }
        CommunicationMapSettings.Save(preferences, temporary.Path);
        var actual = CommunicationMapSettings.Load(temporary.Path);
        Assert.Equal(710, actual.MapBoundary);
        Assert.True(actual.Display.BundleByAddress);
        Assert.Equal(550, actual.SetLayouts["A"].Boundary);
        Assert.Equal(650, actual.SetLayouts["B"].Boundary);
        Assert.Equal(new MapPoint(120, 80), actual.SetLayouts["A"].Positions[MapSetLayout.Key(path, 0)]);
        Assert.Equal(new MapPoint(240, 160), actual.SetLayouts["B"].Positions[MapSetLayout.Key(path, 0)]);
        Assert.Equal(new MapBoxSize(220, 80), actual.SetLayouts["A"].Sizes[MapSetLayout.Key(path, 0)]);
        Assert.Equal(new MapBoxSize(340, 160), actual.SetLayouts["B"].Sizes[MapSetLayout.Key(path, 0)]);
    }

    [Fact]
    public void Load_RestoresOnlyRegisteredLocalAndExternalLayouts()
    {
        using var temporary = new SettingsFixture();
        const string host = "remote:192.0.2.20", other = "remote:192.0.2.21";
        const string app = "sample.exe";
        string appSlot = MapSetLayout.Key(app, 1);
        var preferences = new CommunicationMapPreferences { Groups = new() { ["A"] = [app, host] } };
        preferences.SetLayouts[""] = new() { Positions = new() { [other] = new(610, 60) } };
        preferences.SetLayouts["A"] = new()
        {
            Positions = new() { [appSlot] = new(60, 60), [host] = new(620, 80), [other] = new(620, 180) },
            Sizes = new() { [host] = new(150, 90), [other] = new(150, 90) }
        };
        CommunicationMapSettings.Save(preferences, temporary.Path);
        var saved = Assert.Single(CommunicationMapSettings.Load(temporary.Path).SetLayouts).Value;
        Assert.Equal(2, saved.Positions.Count);
        Assert.Equal(new MapPoint(60, 60), saved.Positions[appSlot]);
        Assert.Equal(new MapPoint(620, 80), saved.Positions[host]);
        Assert.Equal(host, Assert.Single(saved.Sizes).Key);
    }

    private sealed class SettingsFixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("Kawattayo-MapSettings-");
        internal string Path => System.IO.Path.Combine(_directory.FullName, "communication-map.json");

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
