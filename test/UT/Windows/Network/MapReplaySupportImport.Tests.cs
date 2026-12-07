using System.Net;
using Xunit;

namespace ShareFileWatch;

public sealed class MapReplaySupportImportTests
{
    [Fact]
    public async Task Load_ConvertsOnlyPacketFilesAndKeepsOriginalsAcrossTwoMachines()
    {
        var temp = Directory.CreateTempSubdirectory("kw-replay-import-test-");
        try
        {
            string a = Directory.CreateDirectory(Path.Combine(temp.FullName, "PC-A")).FullName;
            string b = Directory.CreateDirectory(Path.Combine(temp.FullName, "PC-B")).FullName;
            string netsh = Path.Combine(a, "任意A.etl");
            string pktmon = Path.Combine(b, "任意B.etl");
            File.WriteAllBytes(netsh, [1, 2]);
            File.WriteAllBytes(pktmon, [3, 4]);
            string valid = Path.Combine(a, "renamed-owners.etl");
            File.WriteAllBytes(valid, [5]);
            File.WriteAllBytes(Path.Combine(a, "broken.etl"), [0]);
            var utc = DateTimeOffset.UnixEpoch;
            var traffic = new MapTraffic(utc, 35, "UDP", new(IPAddress.Loopback, 1234),
                new(IPAddress.Loopback, 5678), true, 1);
            var groups = MapReplaySupportImport.Discover([temp.FullName], TestContext.Current.CancellationToken, inspect: (path, _) =>
            {
                if (path == netsh) return new(MapReplayEtlOwners.PacketKind.Ndis, [traffic], [], false);
                if (path == pktmon) return new(MapReplayEtlOwners.PacketKind.Pktmon, [], [], false);
                if (path == valid) return new(MapReplayEtlOwners.PacketKind.None, [],
                    [new(35, DateTimeOffset.UnixEpoch.UtcTicks, null, "Demo.exe", null)], false);
                throw new InvalidDataException("broken file");
            });
            Assert.Equal(2, groups.Length);
            Assert.All(groups, group => Assert.Single(group.PacketFiles));
            var runner = new Conversion();
            var direct = new List<string>();
            // netsh の ETL は外部コマンドを使わず、直接読み取った結果として既知の1件を返す。
            int ReadNdis(string source, string output, CancellationToken _)
            {
                direct.Add(source);
                File.WriteAllBytes(output, Conversion.Demo);
                return 1;
            }
            var capture = await MapReplaySupportImport.Load(groups, runner, CancellationToken.None, ReadNdis);
            Assert.Equal(new[] { "任意A.etl", "任意B.etl" }, capture.Rows.Select(row => row.File).Order());
            Assert.Equal(2, capture.Rows.Select(row => row.Machine).Distinct().Count());
            Assert.Contains(capture.ImportWarnings, warning => warning.Contains("broken.etl", StringComparison.Ordinal));
            Assert.Equal("Demo.exe", capture.Rows.Single(row => row.File == "任意A.etl").SourceOwner?.Name);
            Assert.Contains(runner.Commands, command => command.Executable.EndsWith("pktmon.exe", StringComparison.Ordinal));
            Assert.Equal([netsh], direct);
            Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(netsh));
            Assert.Equal(new byte[] { 3, 4 }, File.ReadAllBytes(pktmon));
            Assert.Single(runner.Commands);
            Assert.All(runner.Commands, command => Assert.False(File.Exists(command.Arguments[^1])));
            Assert.All(groups, group => Assert.Single(Directory.GetFiles(Path.Combine(group.Path,
                MapReplayCaptureCache.FolderName), "*.pcapng")));
            var secondRunner = new Conversion();
            var repeated = await MapReplaySupportImport.Load(groups, secondRunner, TestContext.Current.CancellationToken, ReadNdis);
            Assert.Equal(capture.Rows.Select(row => row.File), repeated.Rows.Select(row => row.File));
            Assert.Empty(secondRunner.Commands);
            Assert.Single(direct);
        }
        finally { temp.Delete(recursive: true); }
    }

    [Fact]
    public void Discover_ReportsRenamedWfpTraceWithoutTreatingItAsConvertiblePacketFile()
    {
        using var root = TempFolder.Create();
        string path = Path.Combine(root.Path, "renamed.etl");
        File.WriteAllBytes(path, [1]);
        var folders = MapReplaySupportImport.Discover([path], TestContext.Current.CancellationToken,
            (_, _) => new(MapReplayEtlOwners.PacketKind.None, [], [], false, HasWfpTransport: true));
        var folder = Assert.Single(folders);
        Assert.Empty(folder.PacketFiles);
        Assert.Contains("Windows WFP", Assert.Single(folder.Warnings));
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(path));
    }

    [Fact]
    public void Discover_RejectsTooManyDeviceFoldersInsteadOfSilentlySkippingCaptures()
    {
        using var root = TempFolder.Create();
        for (int index = 0; index < 130; index++)
        {
            Directory.CreateDirectory(Path.Combine(root.Path, $"PC-{index:D3}"));
        }
        File.WriteAllBytes(Path.Combine(root.Path, "local.pcap"), [1]);
        var error = Assert.Throws<InvalidDataException>(() => MapReplaySupportImport.Discover(
            [root.Path], TestContext.Current.CancellationToken));
        Assert.Contains("機器フォルダ", error.Message);
    }

    [Fact]
    public void Discover_IgnoresCacheWhenExactly128DeviceFoldersExist()
    {
        using var root = TempFolder.Create();
        Directory.CreateDirectory(Path.Combine(root.Path, MapReplayCaptureCache.FolderName));
        for (int index = 0; index < 128; index++)
        {
            var device = Directory.CreateDirectory(Path.Combine(root.Path, $"PC-{index:D3}"));
            File.WriteAllBytes(Path.Combine(device.FullName, "same-name.pcap"), [1]);
        }
        var machines = MapReplaySupportImport.Discover([root.Path], TestContext.Current.CancellationToken);
        Assert.Equal(128, machines.Length);
        Assert.Equal(128, machines.Select(machine => machine.Machine).Distinct().Count());
    }

    /// @brief テストが作ったフォルダだけを片付ける。
    private sealed class TempFolder : IDisposable
    {
        internal static TempFolder Create() => new();
        internal string Path { get; } = Directory.CreateTempSubdirectory("kw-replay-devices-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private sealed class Conversion : ICommandRunner
    {
        internal List<ProcessCommand> Commands { get; } = [];
        public Task<CommandResult> RunAsync(ProcessCommand command, TimeSpan timeout, CancellationToken stop,
            bool captureOutput = true, int maxOutputCharacters = 32768, bool stopProcessOnCancellation = true)
        {
            Commands.Add(command);
            File.WriteAllBytes(command.Arguments[^1], Demo);
            return Task.FromResult(new CommandResult(0, "", ""));
        }
        public void Launch(ProcessCommand command) => throw new NotSupportedException();

        /// @brief 既知のEthernet / IPv4 / UDP 1件。変換結果の代わりに使う。
        internal static byte[] Demo { get; } = Convert.FromHexString(
                "0A0D0D0A1C0000004D3C2B1A01000000FFFFFFFFFFFFFFFF1C000000" +
                "010000001400000001000000FFFF000014000000" +
                "060000004C0000000000000000000000010000002B0000002B000000" +
                "00000000000000000000000008004500001D00000000401100007F0000017F00000104D2162E0009000041004C000000");
    }
}
