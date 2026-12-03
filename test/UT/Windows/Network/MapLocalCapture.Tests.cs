using System.Text;
using Xunit;

namespace ShareFileWatch;

public sealed class MapLocalCaptureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wfp_SavesRawEtlAndStopsOnlyItsOwnSession(bool owners)
    {
        using var root = new TempRoot();
        var runner = new WfpRunner(root.Pending);
        var session = await MapCaptureSelection.Start(MapCaptureMethod.Wfp, runner, root.Pending, new(), owners);
        Assert.False(session.CanReplay);
        session.RequestStop();
        Assert.Contains(await session.Save(root.Saved), a => a.Relative == MapWfpCapture.FileName);
        Assert.Equal(2, runner.Scripts.Count);
        Assert.Contains("IPv4Inbound,IPv6Inbound", runner.Scripts[0]);
        Assert.Contains("'127.0.0.1','::1'", runner.Scripts[0]);
        Assert.Contains(Path.GetFileName(root.Path).Replace("'", "''"), runner.Scripts[0]);
        Assert.Equal(owners, runner.Scripts[0].Contains("Add-NetEventProvider"));
        string name = runner.Scripts[0].Split('\'')[3];
        Assert.StartsWith("Kawattayo-WFP-", name);
        Assert.Contains($"Name -ceq '{name}'", runner.Scripts[1]);
        Assert.Contains($"Remove-NetEventSession -Name '{name}'", runner.Scripts[1]);
        Assert.DoesNotContain("Remove-NetEventWFPCaptureProvider", runner.Scripts[1]);
    }

    [Fact]
    public async Task Wfp_FailedStartCleansUpNamedSessionWithoutFallingBack()
    {
        using var root = new TempRoot();
        var runner = new WfpRunner(root.Pending) { Fail = true };
        var result = await Assert.ThrowsAsync<IOException>(() => MapCaptureSelection.Start(
            MapCaptureMethod.Wfp, runner, root.Pending, new(), false));
        Assert.Contains("in use", result.Message);
        Assert.Equal(2, runner.Scripts.Count);
        Assert.Contains("Kawattayo-WFP-", runner.Scripts[1]);
        Assert.Contains("Remove-NetEventSession", runner.Scripts[1]);
        Assert.False(Directory.Exists(root.Saved));
    }

    [Fact]
    public void Npcap_LoopbackPcapPreservesEndpointsTimeAndPayload()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        byte[] frame = Convert.FromHexString("020000004500001D00000000401100007F0000017F0000019C401F900009000041");
        MapNpcapCapture.WriteHeader(writer, 0);
        MapNpcapCapture.WritePacket(writer, 1, 2, (uint)frame.Length, frame);
        stream.Position = 0;
        var packet = Assert.Single(MapReplayPcapReader.Read(stream, CancellationToken.None).Packets);
        Assert.Equal("UDP", packet.Protocol);
        Assert.Equal("127.0.0.1:40000", packet.Source?.ToString());
        Assert.Equal("127.0.0.1:8080", packet.Destination?.ToString());
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(1).AddTicks(20), packet.Time);
        Assert.Equal(new byte[] { 0x41 }, packet.PayloadPreview);
    }

    private sealed class TempRoot : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("WFP-'試験-").FullName;
        internal string Pending => System.IO.Path.Combine(Path, "pending");
        internal string Saved => System.IO.Path.Combine(Path, "saved");
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private sealed class WfpRunner(string pending) : ICommandRunner
    {
        internal List<string> Scripts { get; } = [];
        internal bool Fail { get; init; }

        public Task<CommandResult> RunAsync(ProcessCommand command, TimeSpan timeout, CancellationToken stop,
            bool captureOutput, int maxOutputCharacters, bool stopProcessOnCancellation)
        {
            Assert.Equal("powershell.exe", Path.GetFileName(command.Executable));
            Assert.Equal("-EncodedCommand", command.Arguments[^2]);
            string script = Encoding.Unicode.GetString(Convert.FromBase64String(command.Arguments[^1]));
            Scripts.Add(script);
            if (Scripts.Count == 1)
            {
                if (Fail)
                {
                    return Task.FromResult(new CommandResult(1, "", "WFP is in use."));
                }
                File.WriteAllBytes(Path.Combine(pending, MapWfpCapture.FileName), [1]);
            }
            return Task.FromResult(new CommandResult(0, "", ""));
        }

        public void Launch(ProcessCommand command) => throw new NotSupportedException();
    }
}
