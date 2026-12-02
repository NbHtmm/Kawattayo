using Xunit;

namespace ShareFileWatch;

public sealed class MapReplayCaptureCacheTests
{
    [Fact]
    public void Cache_UsesContentRatherThanFilenameAndCannotReplaceOriginal()
    {
        var root = Directory.CreateTempSubdirectory("kw-capture-cache-test-");
        try
        {
            string source = Path.Combine(root.FullName, "capture.etl");
            File.WriteAllBytes(source, [1, 2]);
            var originalTime = File.GetLastWriteTimeUtc(source);
            var token = TestContext.Current.CancellationToken;
            var kind = MapReplayEtlOwners.PacketKind.Pktmon;
            var path = MapReplayCaptureCache.GetPath(source, kind, token);
            Assert.NotNull(path);
            Assert.False(MapReplayCaptureCache.IsUsable(path));
            string derived = Path.Combine(root.FullName, "derived.temp");
            File.WriteAllBytes(derived, Convert.FromHexString("0A0D0D0A1C0000004D3C2B1A01000000FFFFFFFFFFFFFFFF1C000000"));
            MapReplayCaptureCache.TryStore(path, derived);
            Assert.True(MapReplayCaptureCache.IsUsable(path));
            File.WriteAllBytes(path, File.ReadAllBytes(path)[..^4]);
            Assert.False(MapReplayCaptureCache.IsUsable(path));
            MapReplayCaptureCache.TryStore(path, derived);
            Assert.True(MapReplayCaptureCache.IsUsable(path));
            Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(source));
            File.WriteAllBytes(source, [1, 3]);
            File.SetLastWriteTimeUtc(source, originalTime);
            Assert.NotEqual(path, MapReplayCaptureCache.GetPath(source, kind, token));
        }
        finally { root.Delete(recursive: true); }
    }
}
