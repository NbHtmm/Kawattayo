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
        Assert.Equal("制御", preferences.Aliases["tcp"]);
        Assert.Equal("sample.exe", Assert.Single(preferences.Groups["試験"]));
    }

    [Fact]
    public void Save_RoundTripsDisplaySettingsWithoutDroppingGroups()
    {
        using var temporary = new SettingsFixture();
        var preferences = new CommunicationMapPreferences
        {
            Display = new(6, false, true, false, false, AlwaysObserve: true, PreferStraightLinks: false),
            Groups = new() { ["試験"] = ["sample.exe"] }
        };
        CommunicationMapSettings.Save(preferences, temporary.Path);
        var reloaded = CommunicationMapSettings.Load(temporary.Path);
        Assert.Equal(preferences.Display, reloaded.Display);
        Assert.Equal("sample.exe", Assert.Single(reloaded.Groups["試験"]));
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

    private sealed class SettingsFixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("Kawattayo-MapSettings-");
        internal string Path => System.IO.Path.Combine(_directory.FullName, "communication-map.json");

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
