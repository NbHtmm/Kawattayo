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
            string netsh = Path.Combine(a, "packets-netsh.etl");
            string pktmon = Path.Combine(b, "packets-pktmon.etl");
            File.WriteAllBytes(netsh, [1, 2]);
            File.WriteAllBytes(pktmon, [3, 4]);
            File.WriteAllBytes(Path.Combine(a, "process-trace.etl"), [0]); // 不正なETLがあってもパケットは残す。
            var groups = MapReplaySupportImport.Discover([temp.FullName]);
            Assert.Equal(2, groups.Length);
            Assert.True(MapReplaySupportImport.NeedsNetshConverter(groups));
            Assert.All(groups, group => Assert.Single(group.PacketFiles));
            var runner = new Conversion();
            var capture = await MapReplaySupportImport.Load(groups, @"C:\Trusted\etl2pcapng.exe", runner, CancellationToken.None);
            Assert.Equal(new[] { "packets-netsh.etl", "packets-pktmon.etl" }, capture.Rows.Select(row => row.File).Order());
            Assert.Equal(2, capture.Rows.Select(row => row.Machine).Distinct().Count());
            Assert.Contains(capture.ImportWarnings, warning => warning.Contains("プロセスETL", StringComparison.Ordinal));
            Assert.Contains(runner.Commands, command => command.Executable.EndsWith("pktmon.exe", StringComparison.Ordinal));
            Assert.Contains(runner.Commands, command => command.Executable == @"C:\Trusted\etl2pcapng.exe");
            Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(netsh));
            Assert.Equal(new byte[] { 3, 4 }, File.ReadAllBytes(pktmon));
            Assert.All(runner.Commands, command => Assert.False(File.Exists(command.Arguments[^1])));
        }
        finally { temp.Delete(recursive: true); }
    }

    private sealed class Conversion : ICommandRunner
    {
        internal List<ProcessCommand> Commands { get; } = [];
        public Task<CommandResult> RunAsync(ProcessCommand command, TimeSpan timeout, CancellationToken stop,
            bool captureOutput = true, int maxOutputCharacters = 32768, bool stopProcessOnCancellation = true)
        {
            Commands.Add(command);
            // 既知のEthernet / IPv4 / UDP 1件を変換結果の代わりに返す。
            byte[] demo = Convert.FromHexString(
                "0A0D0D0A1C0000004D3C2B1A01000000FFFFFFFFFFFFFFFF1C000000" +
                "010000001400000001000000FFFF000014000000" +
                "060000004C0000000000000000000000010000002B0000002B000000" +
                "00000000000000000000000008004500001D00000000401100007F0000017F00000104D2162E0009000041004C000000");
            File.WriteAllBytes(command.Arguments[^1], demo);
            return Task.FromResult(new CommandResult(0, "", ""));
        }
        public void Launch(ProcessCommand command) => throw new NotSupportedException();
    }
}
