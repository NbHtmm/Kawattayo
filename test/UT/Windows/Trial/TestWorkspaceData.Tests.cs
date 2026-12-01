using Xunit;

namespace ShareFileWatch;

public class TestWorkspaceDataTests
{
    [Fact]
    public void PreviewSettingsChangeKeepsGitAndTrialSettings()
    {
        var previous = new TrialPreferences
        {
            GitDirectory = "repo", LastResultPath = "result.csv", LastProject = "legacy",
            EvidenceRoots = ["logs", "trace.txt"], EvidenceRecursive = false, EvidenceExclusions = "*.bak"
        };
        var updated = previous.WithPreviewTypes(".cfg", ".avif");
        Assert.NotSame(previous, updated);
        Assert.Equal(previous.GitDirectory, updated.GitDirectory);
        Assert.Equal(previous.LastResultPath, updated.LastResultPath);
        Assert.Equal(previous.LastProject, updated.LastProject);
        Assert.Equal(previous.EvidenceRoots, updated.EvidenceRoots);
        Assert.False(updated.EvidenceRecursive);
        Assert.Equal(previous.EvidenceExclusions, updated.EvidenceExclusions);
        Assert.Equal(".cfg", updated.TextExtensions);
        Assert.Equal(".avif", updated.ImageExtensions);
        Assert.NotEqual(updated.ImageExtensions, previous.ImageExtensions);
    }

    [Fact]
    public void PacketPreferences_RoundTripAndKeepDefaultsForExistingUsers()
    {
        var schema = TrialJson.Default.TrialPreferences;
        var old = System.Text.Json.JsonSerializer.Deserialize("{}", schema)!;
        Assert.False(old.CaptureAllPackets);
        Assert.Equal(new PacketCaptureOptions(), old.PacketCapture);
        var options = new PacketCaptureOptions(27, 768, "192.0.2.0/24", 443, "TCP");
        var json = System.Text.Json.JsonSerializer.Serialize(new TrialPreferences { PacketCapture = options }, schema);
        Assert.Equal(options, System.Text.Json.JsonSerializer.Deserialize(json, schema)!.PacketCapture);
    }

    [Fact]
    public void Store_RoundTripsAttemptsAndKeepsRevisionsSeparate()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string spec = Path.Combine(directory, "test.csv");
            var old = TestWorkspaceStore.ProjectKey(spec, [1]);
            var current = TestWorkspaceStore.ProjectKey(spec, [2]);
            var store = new TestWorkspaceStore(directory);
            var legacy = new TrialProject { CsvPath = spec, Runs = { ["1-1-1-1"] = [new() { Number = 1, Result = "過去の結果" }, new() { Number = 2, Result = "現在の下書き" }] } };
            using (var db = new InventoryDb(Path.Combine(directory, AppOwnedFiles.TrialDatabase), true))
            {
                db.WriteTestWorkspace(old, System.Text.Json.JsonSerializer.Serialize(legacy, TrialJson.Default.TrialProject));
            }
            Assert.Null(store.Load(current));
            Assert.Equal("過去の結果", store.Load(old)!.Runs["1-1-1-1"][0].Result);
            Assert.Equal("現在の下書き", store.Load(old)!.Runs["1-1-1-1"][1].Result);
            Assert.Throws<IOException>(() => store.LegacyCapturePath("../outside"));
        }
        finally
        {
            File.Delete(Path.Combine(directory, "trial-workspace.sqlite3"));
            Directory.Delete(directory);
        }
    }
}
