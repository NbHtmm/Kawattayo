using Xunit;

namespace ShareFileWatch;

public sealed class TrialPacketCaptureTests
{
    [Fact]
    public void StartArguments_SavesEntirePacketsAcrossComponentsWithoutRingOverwrite()
    {
        var file = @"C:\test files\packets.etl";
        var arguments = TrialPacketCapture.StartArguments(file);
        Assert.Equal(new[] { "start", "--capture", "--comp", "all", "--pkt-size", "0",
            "--file-name", file, "--file-size", "64", "--log-mode", "multi-file" }, arguments);
    }

    [Theory]
    [InlineData("パケット モニターが実行されていません。", true)]
    [InlineData("Packet Monitor is not running.", true)]
    [InlineData("\uFEFFパケット モニターが実行されていません。", true)]
    [InlineData("Packet Monitor is running.", false)]
    [InlineData("", false)]
    public void IsIdle_RequiresRecognizedStoppedMessage(string text, bool recognized)
    {
        Assert.Equal(recognized, TrialPacketCapture.IsIdle(text));
    }

    [Theory]
    [InlineData("パケット フィルターが指定されていません。", true)]
    [InlineData("No packet filters are specified.", true)]
    [InlineData("Packet Filters:\r\n    None", true)]
    [InlineData("パケット フィルター：\r\n    なし", true)]
    [InlineData("Filter #1: TCP", false)]
    [InlineData("", false)]
    public void HasNoFilters_NeverClearsUnknownOrExistingFilters(string text, bool recognized)
    {
        Assert.Equal(recognized, TrialPacketCapture.HasNoFilters(text));
    }

    [Theory]
    [InlineData(@"ログ ファイル名: C:\trial\packets1.etl", true)]
    [InlineData(@"Log file: C:\trial\packets_00002.etl", true)]
    [InlineData(@"Log file: C:\other\packets.etl", false)]
    [InlineData(@"Log file: C:\trial\other.etl", false)]
    public void OwnsLog_RecognizesOnlyTheExactOwnedDirectoryAndName(string text, bool owned)
    {
        Assert.Equal(owned, TrialPacketCapture.OwnsLog(text, @"C:\trial"));
    }

    [Fact]
    public void FilterArguments_FormsOneRuleWithAllConfiguredConditions()
    {
        var options = PacketCaptureOptions.Parse("15", "512", "192.0.2.0/24", "443", "TCP");
        Assert.Equal(new[] { "filter", "add", "kwtest", "-i", "192.0.2.0/24", "-p", "443", "-t", "TCP" },
            TrialPacketCapture.FilterArguments("kwtest", options));
    }

    [Theory]
    [InlineData("192.0.2.20", 443, "192.0.2.10 192.0.2.20 -p 50000 443")]
    [InlineData("192.0.2.10", 443, "192.0.2.10 -p 50000 443")]
    [InlineData("192.0.2.20", 50000, "192.0.2.10 192.0.2.20 -p 50000")]
    public void FlowFilterArguments_UsesOneConstrainedRuleAndAvoidsDuplicateTerms(string host, int port, string terms)
    {
        var flow = PacketCaptureFlow.Create(new(System.Net.IPAddress.Parse("192.0.2.10"), 50000),
            new(System.Net.IPAddress.Parse(host), port), "UDP")!;
        Assert.Equal("filter add kwtest -i " + terms + " -t UDP",
            string.Join(" ", TrialPacketCapture.FlowFilterArguments("kwtest", flow)));
    }

    [Fact]
    public void OnlyOwnedFilter_RejectsUnknownAndMixedSettings()
    {
        const string list = "Packet Filters:\r\n # Name Port\r\n - ---- ----\r\n 1 kwtest 443";
        Assert.True(TrialPacketCapture.OnlyOwnedFilter(list, "kwtest"));
        Assert.False(TrialPacketCapture.OnlyOwnedFilter(list + "\r\n 2 foreign 53", "kwtest"));
        Assert.False(TrialPacketCapture.OnlyOwnedFilter(list, "kwtes"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FilteredCapture_NeverRemovesAForeignRule(bool addForeignRule)
    {
        string root = Directory.CreateTempSubdirectory("trial-packet-").FullName;
        try
        {
            var runner = new FakeRunner { ForeignOnStop = addForeignRule };
            var capture = await TrialPacketCapture.Start(runner, root, CancellationToken.None,
                new(30, 256, "192.0.2.1", 443, "TCP"));
            var artifacts = await capture.Save(Path.Combine(root, "out"));
            Assert.Equal(2, artifacts.Count(a => a.Name.EndsWith(".etl") && a.Status == "収集済み"));
            Assert.Equal(addForeignRule ? 0 : 1, runner.Record.Count(args => args[0] == "filter" && args[1] == "remove"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task SelectedFlows_InstallOneRulePerFlowAndRejectConcurrentCapture()
    {
        string root = Directory.CreateTempSubdirectory("trial-map-packet-").FullName;
        try
        {
            var runner = new FakeRunner();
            var other = new FakeRunner();
            var flow = PacketCaptureFlow.Create(new(System.Net.IPAddress.Loopback, 51000),
                new(System.Net.IPAddress.Loopback, 8080), "TCP")!;
            var otherFlow = PacketCaptureFlow.Create(new(System.Net.IPAddress.Loopback, 52000),
                new(System.Net.IPAddress.Loopback, 9000), "UDP")!;
            var capture = await TrialPacketCapture.Start(runner, Path.Combine(root, "staging"), CancellationToken.None, flows: [flow, otherFlow, flow]);
            try
            {
                var rules = runner.Record.Where(entry => entry[0] == "filter" && entry[1] == "add").ToArray();
                Assert.Equal(2, rules.Length);
                Assert.Equal(new[] { "-i", "127.0.0.1", "-p", "51000", "8080", "-t", "TCP" }, rules[0].Skip(3));
                Assert.Equal(new[] { "-i", "127.0.0.1", "-p", "52000", "9000", "-t", "UDP" }, rules[1].Skip(3));
                await Assert.ThrowsAsync<IOException>(() =>
                    TrialPacketCapture.Start(other, Path.Combine(root, "other"), CancellationToken.None));
                Assert.Empty(other.Record);
            }
            finally
            {
                await capture.Save(Path.Combine(root, "saved"));
            }
            Assert.Single(runner.Record, entry => entry[0] == "stop");
            Assert.Single(runner.Record, entry => entry[0] == "filter" && entry[1] == "remove");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Start_RejectsEmptyAndOversizedFlowSetsBeforeRunningCommands()
    {
        var runner = new FakeRunner();
        var many = Enumerable.Range(1, TrialPacketCapture.MaxFlowFilters + 1).Select(i =>
            PacketCaptureFlow.Create(new(System.Net.IPAddress.Loopback, 50000 + i),
                new(System.Net.IPAddress.Loopback, 8080), "TCP")!).ToArray();
        await Assert.ThrowsAsync<ArgumentException>(() => TrialPacketCapture.Start(runner, @"C:\trial", CancellationToken.None, flows: []));
        await Assert.ThrowsAsync<ArgumentException>(() => TrialPacketCapture.Start(runner, @"C:\trial", CancellationToken.None, flows: many));
        Assert.Empty(runner.Record);
    }

    [Fact]
    public void OnlyOwnedFilters_AllowsPartialCleanupButNotForeignOrDuplicateRows()
    {
        const string one = "Packet Filters:\n # Name Port\n - ---- ----\n 1 first 443";
        Assert.True(TrialPacketCapture.OnlyOwnedFilters(one + "\n 2 second 443", ["first", "second"]));
        Assert.False(TrialPacketCapture.OnlyOwnedFilters(one, ["first", "second"]));
        Assert.True(TrialPacketCapture.OnlyOwnedFilters(one, ["first", "second"], allowPartial: true));
        Assert.False(TrialPacketCapture.OnlyOwnedFilters(one + "\n 2 foreign 443", ["first", "second"], allowPartial: true));
        Assert.False(TrialPacketCapture.OnlyOwnedFilters(one + "\n 2 first 443", ["first", "second"], allowPartial: true));
    }

    [Fact]
    public async Task Start_RefusesAnActiveForeignSessionWithoutMutatingIt()
    {
        var runner = new FakeRunner { InitialStatus = @"Log file: C:\someone-else\packets.etl" };
        var error = await Assert.ThrowsAsync<MapCaptureUnavailable>(() => TrialPacketCapture.Start(runner, @"C:\trial", CancellationToken.None));
        Assert.Contains("別の監視で使用中", error.Message);
        Assert.Equal("status", Assert.Single(runner.Record)[0]);
    }

    [Fact]
    public async Task Start_ReportsActiveCounterOnlySessionWithoutRunningAnyMutation()
    {
        var runner = new FakeRunner { InitialStatus = "収集されたデータ:\r\n    カウンター\r\nキャプチャの種類:\r\n    フロー パケットのみ" };
        var error = await Assert.ThrowsAsync<MapCaptureUnavailable>(() =>
            TrialPacketCapture.Start(runner, @"C:\trial", CancellationToken.None));
        Assert.Contains("別の監視で使用中", error.Message);
        Assert.Equal("status", Assert.Single(runner.Record)[0]);
    }

    [Theory]
    [InlineData("Collected Data:\n  Packet counters", true)]
    [InlineData("収集されたデータ：\n  カウンター", true)]
    [InlineData("収集されたデータ：", false)]
    [InlineData("パケット モニターが実行されていません。", false)]
    public void IsActive_DistinguishesCountersFromIdleAndIncompleteOutput(string status, bool expected) =>
        Assert.Equal(expected, TrialPacketCapture.IsActive(status));

    [Fact]
    public void CommandStage_ExcludesPathsAndSensitiveArguments() =>
        Assert.Equal("start", TrialPacketCapture.CommandStage(["start", "--file-name", @"C:\sensitive\file.etl"]));

    [Theory]
    [InlineData(0, "未知の応答", "状態照会の応答：未知の応答")]
    [InlineData(5, "アクセスが拒否されました。", "status でアクセスが拒否されました（終了コード 5）")]
    public async Task Start_ReportsUnrecognizedStatusAndAccessDeniedWithoutChangingCapture(
        int exitCode, string response, string expected)
    {
        var runner = new FakeRunner { InitialStatus = response, InitialStatusExit = exitCode };
        var error = await Assert.ThrowsAsync<IOException>(() =>
            TrialPacketCapture.Start(runner, @"C:\trial", CancellationToken.None));
        Assert.Contains(expected, error.Message);
        Assert.Equal("status", Assert.Single(runner.Record)[0]);
        Assert.Equal(65001, runner.StatusOutputCodePage);
    }

    [Fact]
    public async Task Start_RefusesAnExistingFilterWithoutChangingIt()
    {
        var runner = new FakeRunner { FilterText = "Filter 1: TCP 443" };
        await Assert.ThrowsAsync<MapCaptureUnavailable>(() => TrialPacketCapture.Start(runner, @"C:\trial", CancellationToken.None));
        Assert.Equal(new[] { "status", "filter" }, runner.Record.Select(args => args[0]));
    }

    [Fact]
    public async Task Start_StopsOnlyItsOwnSessionIfAForeignFilterAppearsDuringStartup()
    {
        string root = Directory.CreateTempSubdirectory("trial-packet-").FullName;
        try
        {
            var runner = new FakeRunner { FilterAfterStart = "Filter 1: TCP 443" };
            await Assert.ThrowsAsync<IOException>(() => TrialPacketCapture.Start(runner, root, CancellationToken.None));
            Assert.Single(runner.Record, args => args[0] == "stop");
            Assert.DoesNotContain(runner.Record, args => args[0] == "filter" && args[1] != "list");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Save_PreservesEveryRawLogEvenWhenConversionFails()
    {
        string root = Directory.CreateTempSubdirectory("trial-packet-").FullName;
        string staging = Path.Combine(root, "temp");
        string evidence = Path.Combine(root, "evidence");
        try
        {
            var runner = new FakeRunner { ConversionFails = true };
            var capture = await TrialPacketCapture.Start(runner, staging, CancellationToken.None);
            TrialArtifact[] result = await capture.Save(evidence);

            Assert.Equal(2, result.Count(x => x.Name.EndsWith(".etl") && x.Status == "収集済み"));
            Assert.Equal(2, result.Count(x => x.Name.EndsWith(".pcapng") && x.Status == "収集失敗"));
            Assert.Equal(2, Directory.GetFiles(evidence, "*.etl").Length);
            Assert.Contains("Packet count: 2", File.ReadAllText(Path.Combine(evidence, "capture-summary.txt")));
            Assert.Single(runner.Record, args => args[0] == "stop");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Save_DoesNotStopACaptureThatHasReplacedTheOwnedSession()
    {
        string root = Directory.CreateTempSubdirectory("trial-packet-").FullName;
        try
        {
            var runner = new FakeRunner();
            var capture = await TrialPacketCapture.Start(runner, root, CancellationToken.None);
            runner.Log = @"C:\other\packets.etl";

            await Assert.ThrowsAsync<IOException>(() => capture.Save(Path.Combine(root, "out")));
            Assert.DoesNotContain(runner.Record, args => args[0] == "stop");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private sealed class FakeRunner : ICommandRunner
    {
        internal List<IReadOnlyList<string>> Record { get; } = [];
        internal string InitialStatus { get; init; } = "Packet Monitor is not running.";
        internal int InitialStatusExit { get; init; }
        internal int? StatusOutputCodePage { get; private set; }
        internal string FilterText { get; init; } = "No packet filters are specified.";
        internal bool ConversionFails { get; init; }
        internal string? FilterAfterStart { get; init; }
        internal string? Log { get; set; }
        private readonly List<string> _owned = [];
        internal bool Stopped { get; set; }
        internal bool ForeignOnStop { get; init; }

        public Task<CommandResult> RunAsync(ProcessCommand command, TimeSpan timeout, CancellationToken stop,
            bool captureOutput = true, int maxOutputCharacters = int.MaxValue, bool stopProcessOnCancellation = true)
        {
            Record.Add(command.Arguments);
            if (command.Arguments[0] == "status")
            {
                StatusOutputCodePage = command.OutputEncoding?.CodePage;
            }
            return Task.FromResult(command.Arguments[0] switch
            {
                "status" => Log is null && InitialStatusExit != 0
                    ? new CommandResult(InitialStatusExit, "", InitialStatus)
                    : new CommandResult(0, Log is null ? InitialStatus : "Log file: " + Log, ""),
                "filter" when command.Arguments[1] == "add" => SetFilter(command.Arguments[2]),
                "filter" when command.Arguments[1] == "remove" => SetFilter(null),
                "filter" => new CommandResult(0, ReadFilters(), ""),
                "start" => StartFixture(command.Arguments[7]),
                "stop" => StopFixture(),
                "etl2pcap" when ConversionFails => new CommandResult(1, "", "conversion failed"),
                "etl2pcap" => new CommandResult(0, "", ""),
                _ => throw new InvalidOperationException("Unexpected Pktmon command.")
            });
        }

        private string ReadFilters()
        {
            if (_owned.Count == 0) { return Log is null ? FilterText : FilterAfterStart ?? FilterText; }
            var rows = _owned.Select((name, index) => $"\n {index + 1} {name} 443");
            return "Packet Filters:\n # Name Port\n - ---- ----" + string.Concat(rows) +
                (Stopped && ForeignOnStop ? $"\n {_owned.Count + 1} foreign 53" : "");
        }

        private CommandResult SetFilter(string? name)
        {
            if (name is null) _owned.Clear();
            else _owned.Add(name);
            return new(0, "", "");
        }

        private CommandResult StopFixture()
        {
            Log = null;
            Stopped = true;
            return new(0, "Packet count: 2", "");
        }

        private CommandResult StartFixture(string file)
        {
            Log = file;
            File.WriteAllText(file, "part one");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(file)!, "packets1.etl"), "part two");
            return new(0, "", "");
        }

        public void Launch(ProcessCommand command) => throw new NotSupportedException();
    }
}
