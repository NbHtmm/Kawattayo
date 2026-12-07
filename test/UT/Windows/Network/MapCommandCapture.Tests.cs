using System.ComponentModel;
using Xunit;

namespace ShareFileWatch;

public sealed class MapCommandCaptureTests
{
    [Theory]
    [InlineData("現在進行中のトレース セッションはありません。", true)]
    [InlineData("There is no trace session currently in progress.", true)]
    [InlineData("アクセスが拒否されました。", false)]
    public void NetshIdle_RequiresAnExplicitIdleMessage(string status, bool expected) =>
        Assert.Equal(expected, MapCommandCapture.NetshIdle(status));

    [Theory]
    [InlineData(@"Trace File: C:\trial\packets.etl", true)]
    [InlineData(@"トレース ファイル： ""C:\trial\packets.etl""", true)]
    [InlineData(@"Trace File: C:\someone\packets.etl", false)]
    [InlineData(@"Trace File: C:\trial\packets.etl.bak", false)]
    public void NetshOwnsTrace_RequiresExactPath(string status, bool expected) =>
        Assert.Equal(expected, MapCommandCapture.NetshOwnsTrace(status, @"C:\trial\packets.etl"));

    [Fact]
    public async Task StartNetsh_WritesOwnEtlAndDoesNotRunPktmonWhenSuccessful()
    {
        using var fixture = new Fixture();
        var run = new Runner();
        var session = await MapCaptureSelection.Start(new(MapCaptureMethod.Netsh, MapOwnerCapture.Netsh), run, fixture.Pending, new());
        Assert.True(session.HasPackets);
        Assert.Equal("netsh trace", session.Method);
        session.RequestStop();
        var result = await session.Save(fixture.Saved);
        Assert.Equal("packets-netsh.etl", Assert.Single(result).Relative);
        Assert.True(File.Exists(Path.Combine(fixture.Saved, "packets-netsh.etl")));
        Assert.All(run.Seen, cmd => Assert.Equal("netsh.exe", Path.GetFileName(cmd.Executable)));
        var start = Assert.Single(run.Seen, cmd => cmd.Arguments.Take(2).SequenceEqual(["trace", "start"]));
        Assert.Contains("capture=yes", start.Arguments);
        Assert.Contains("provider=Microsoft-Windows-Kernel-Process", start.Arguments);
        Assert.Single(run.Seen, cmd => cmd.Arguments.SequenceEqual(["trace", "stop"]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartNetsh_AcceptsExitOneOnlyForAnExplicitJapaneseIdleMessage(bool writeToErrorStream)
    {
        using var fixture = new Fixture();
        const string idle = "現在進行中のトレース セッションはありません。";
        var run = new Runner { IdleResponse = writeToErrorStream ? new(1, "", idle) : new(1, idle, "") };
        var session = await MapCommandCapture.StartNetsh(run, fixture.Pending, new(), false);
        await session.Save(fixture.Saved);
        Assert.All(run.Seen, cmd =>
        {
            Assert.Equal(65001, cmd.OutputEncoding?.CodePage);
            Assert.Equal(65001, cmd.ErrorEncoding?.CodePage);
        });
    }

    [Theory]
    [InlineData(1, "アクセスが拒否されました。", "")]
    [InlineData(1, "現在進行中のトレース セッションはありません。", "アクセスが拒否されました。")]
    [InlineData(5, "現在進行中のトレース セッションはありません。", "")]
    public async Task StartNetsh_DoesNotTreatOtherErrorsAsIdle(int code, string stdout, string stderr)
    {
        using var fixture = new Fixture();
        var run = new Runner { IdleResponse = new(code, stdout, stderr) };
        await Assert.ThrowsAsync<IOException>(() => MapCaptureSelection.Start(new(MapCaptureMethod.Netsh, MapOwnerCapture.None), run, fixture.Pending, new()));
        Assert.Equal(new[] { "trace", "show", "status" }, Assert.Single(run.Seen).Arguments);
        Assert.False(Directory.Exists(fixture.Pending));
    }

    [Fact]
    public async Task StopNetsh_WhenAlreadyStoppedAcceptsExitOneWithoutSendingStop()
    {
        using var fixture = new Fixture();
        var run = new Runner { IdleResponse = new(1, "There is no trace session currently in progress.", "") };
        var session = await MapCommandCapture.StartNetsh(run, fixture.Pending, new(), false);
        run.TraceFile = null;
        await session.Save(fixture.Saved);
        Assert.DoesNotContain(run.Seen, cmd => cmd.Arguments.SequenceEqual(["trace", "stop"]));
    }

    [Fact]
    public async Task StopNetsh_DoesNotStopAReplacementTrace()
    {
        using var fixture = new Fixture();
        var run = new Runner();
        var session = await MapCommandCapture.StartNetsh(run, fixture.Pending, new(), false);
        run.TraceFile = @"C:\foreign\netsh.etl";
        session.RequestStop();
        await Assert.ThrowsAsync<IOException>(() => session.Save(fixture.Saved));
        Assert.DoesNotContain(run.Seen, cmd => cmd.Arguments.SequenceEqual(["trace", "stop"]));
        Assert.True(File.Exists(Path.Combine(fixture.Pending, "packets-netsh.etl")));
    }

    [Fact]
    public async Task Start_BusyNetshNeverRunsAnotherMethod()
    {
        using var fixture = new Fixture();
        var run = new Runner { TraceFile = @"C:\foreign\netsh.etl" };
        await Assert.ThrowsAsync<MapCaptureUnavailable>(() => MapCaptureSelection.Start(
            new(MapCaptureMethod.Netsh, MapOwnerCapture.None), run, fixture.Pending, new()));
        Assert.Equal("netsh.exe", Path.GetFileName(Assert.Single(run.Seen).Executable));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(null)]
    public async Task Start_LogmanOnlyRecordsEventsWithoutRunningPacketTools(int? minutes)
    {
        using var fixture = new Fixture();
        var run = new Runner();
        var session = await MapCaptureSelection.Start(new(MapCaptureMethod.None, MapOwnerCapture.Logman), run, fixture.Pending,
            new(Minutes: minutes));
        Assert.Contains("-ets", run.Seen[0].Arguments);
        Assert.DoesNotContain("-rf", run.Seen[0].Arguments);
        Assert.False(session.CanReplay);
        Assert.Equal("process-trace.etl", Assert.Single(await session.Save(fixture.Saved)).Relative);
        Assert.All(run.Seen, cmd => Assert.Equal("logman.exe", Path.GetFileName(cmd.Executable)));
        Assert.Equal(run.Seen[0].Arguments[2], run.Seen[1].Arguments[1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Start_AmbiguousStartOrRejectedPreflightNeverTriesAnotherBackend(bool denyPreflight)
    {
        using var fixture = new Fixture();
        var run = new Runner { DenyPreflight = denyPreflight, FailStart = !denyPreflight };
        await Assert.ThrowsAsync<IOException>(() =>
            MapCaptureSelection.Start(new(MapCaptureMethod.Netsh, MapOwnerCapture.None), run, fixture.Pending, new()));
        Assert.All(run.Seen, cmd => Assert.Equal("netsh.exe", Path.GetFileName(cmd.Executable)));
        Assert.DoesNotContain(run.Seen, cmd => cmd.Arguments.SequenceEqual(["trace", "stop"]));
    }

    [Fact]
    public async Task Start_WhenNetshIsMissingDoesNotTryPktmon()
    {
        using var fixture = new Fixture();
        var run = new Runner { NetshMissing = true, PktmonBusy = true };
        await Assert.ThrowsAsync<MapCaptureUnavailable>(() => MapCaptureSelection.Start(new(MapCaptureMethod.Netsh, MapOwnerCapture.None), run,
            fixture.Pending, new()));
        Assert.Equal("netsh.exe", Path.GetFileName(Assert.Single(run.Seen).Executable));
    }

    [Fact]
    public async Task Start_NetshOwnersOnlyNeverEnablesPacketCapture()
    {
        using var fixture = new Fixture();
        var run = new Runner();
        var session = await MapCaptureSelection.Start(new(MapCaptureMethod.None, MapOwnerCapture.Netsh),
            run, fixture.Pending, new());
        Assert.False(session.HasPackets);
        Assert.False(session.CanReplay);
        Assert.Equal("process-netsh.etl", Assert.Single(await session.Save(fixture.Saved)).Relative);
        var start = Assert.Single(run.Seen, cmd => cmd.Arguments.Take(2).SequenceEqual(["trace", "start"]));
        Assert.Contains("capture=no", start.Arguments);
        Assert.DoesNotContain("capture=yes", start.Arguments);
        Assert.Contains("provider=Microsoft-Windows-Kernel-Network", start.Arguments);
    }

    [Fact]
    public async Task Start_PacketsNetshWithLogmanOwnersSavesBothWithoutAddingNetshProviders()
    {
        using var fixture = new Fixture();
        var run = new Runner();
        var session = await MapCaptureSelection.Start(new(MapCaptureMethod.Netsh, MapOwnerCapture.Logman),
            run, fixture.Pending, new());
        var artifacts = await session.Save(fixture.Saved);
        Assert.Contains(artifacts, artifact => artifact.Relative == "packets-netsh.etl");
        Assert.Contains(artifacts, artifact => artifact.Relative == "process-trace.etl");
        Assert.True(File.Exists(Path.Combine(fixture.Saved, "capture-summary.txt")));
        Assert.True(File.Exists(Path.Combine(fixture.Saved, "owner-capture-summary.txt")));
        var start = Assert.Single(run.Seen, cmd => cmd.Arguments.Take(2).SequenceEqual(["trace", "start"]));
        Assert.DoesNotContain("provider=Microsoft-Windows-Kernel-Network", start.Arguments);
    }

    [Fact]
    public async Task Start_NetshWithNpcapSavesBothOriginalsAndDiagnosticLogs()
    {
        using var fixture = new Fixture();
        var run = new Runner();
        var session = await MapCaptureSelection.Start(new(MapCaptureMethod.Netsh, MapOwnerCapture.Netsh, Loopback: true),
            run, fixture.Pending, new(), StartLoopbackWithFixture);

        var artifacts = await session.Save(fixture.Saved);
        Assert.All(artifacts, artifact => Assert.Equal("収集済み", artifact.Status));
        Assert.Contains(artifacts, artifact => artifact.Relative == "packets-netsh.etl");
        Assert.Contains(artifacts, artifact => artifact.Relative == MapNpcapCapture.FileName);
        Assert.StartsWith("netsh trace" + Environment.NewLine,
            File.ReadAllText(Path.Combine(fixture.Saved, "capture-summary.txt")));
        Assert.StartsWith("Npcap（localhost）" + Environment.NewLine,
            File.ReadAllText(Path.Combine(fixture.Saved, MapNpcapCapture.SummaryFileName)));
        Assert.Single(run.Seen, cmd => cmd.Arguments.Take(2).SequenceEqual(["trace", "start"]));
        Assert.False(Directory.Exists(fixture.Pending));
    }

    [Fact]
    public async Task Save_WhenNpcapDiagnosticAlreadyExistsPreservesItAndStillSavesPcap()
    {
        using var fixture = new Fixture();
        var session = await StartLoopbackWithFixture(fixture.Pending, new());
        Directory.CreateDirectory(fixture.Saved);
        string summary = Path.Combine(fixture.Saved, MapNpcapCapture.SummaryFileName);
        File.WriteAllText(summary, "previous summary");

        var artifacts = await session.Save(fixture.Saved);
        Assert.Equal("previous summary", File.ReadAllText(summary));
        Assert.Contains(artifacts, artifact => artifact.Relative == MapNpcapCapture.FileName && artifact.Status == "収集済み");
        Assert.Contains(artifacts, artifact => artifact.Name == MapNpcapCapture.SummaryFileName && artifact.Status == "収集失敗");
    }

    /// @brief ネイティブドライバーの代わりに、合成 PCAP を実際の Npcap 保存処理へ渡す。
    private static Task<IMapCaptureSession> StartLoopbackWithFixture(string directory, PacketCaptureOptions options)
    {
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, MapNpcapCapture.FileName);
        using (var output = new BinaryWriter(File.Create(file)))
        {
            MapNpcapCapture.WriteHeader(output, 0);
        }
        var worker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return Task.FromResult<IMapCaptureSession>(MapNpcapCapture.CreateSession(file, options, () =>
        {
            worker.TrySetResult();
            return worker.Task;
        }, worker.Task));
    }

    [Fact]
    public async Task Start_PacketFailureStopsOnlyAlreadyStartedOwnerSession()
    {
        using var fixture = new Fixture();
        var run = new Runner { TraceFile = @"C:\foreign\netsh.etl" };
        await Assert.ThrowsAsync<MapCaptureUnavailable>(() => MapCaptureSelection.Start(
            new(MapCaptureMethod.Netsh, MapOwnerCapture.Logman), run, fixture.Pending, new()));
        Assert.Equal(new[] { "logman.exe", "netsh.exe", "logman.exe" }, run.Seen.Select(cmd => Path.GetFileName(cmd.Executable)));
        Assert.Equal(run.Seen[0].Arguments[2], run.Seen[2].Arguments[1]);
    }

    [Fact]
    public async Task Start_WorkingFolderInsideSavedFolderLeavesOnlyOneCaptureFolder()
    {
        using var fixture = new Fixture();
        var run = new Runner();
        var (saved, working) = MapCaptureSelection.CaptureFolders(fixture.Root, "20260101-000000-abc");
        var session = await MapCaptureSelection.Start(new(MapCaptureMethod.Netsh, MapOwnerCapture.Logman), run, working, new());
        await session.Save(saved);
        // 記録ごとのフォルダーは1つだけで、作業用のサブフォルダーは保存後に残らない。
        Assert.Equal([saved], Directory.GetDirectories(fixture.Root));
        Assert.False(Directory.Exists(working));
        Assert.True(File.Exists(Path.Combine(saved, "packets-netsh.etl")));
        Assert.True(File.Exists(Path.Combine(saved, "process-trace.etl")));
    }

    [Theory]
    [InlineData((int)MapCaptureMethod.Npcap)]
    [InlineData((int)MapCaptureMethod.Wfp)]
    [InlineData((int)MapCaptureMethod.None)]
    public async Task Start_LoopbackWithoutExternalMethodIsRejectedBeforeRunning(int method)
    {
        var packets = (MapCaptureMethod)method;
        using var fixture = new Fixture();
        var run = new Runner();
        var plan = new MapCapturePlan(packets, MapOwnerCapture.Logman, Loopback: true);
        Assert.False(plan.CanAddLoopback);
        await Assert.ThrowsAsync<IOException>(() => MapCaptureSelection.Start(plan, run, fixture.Pending, new()));
        Assert.Empty(run.Seen);
    }

    [Fact]
    public async Task Start_WhenBothSelectionsAreNoneDoesNotRunAnything()
    {
        using var fixture = new Fixture();
        var run = new Runner();
        await Assert.ThrowsAsync<IOException>(() => MapCaptureSelection.Start(
            new(MapCaptureMethod.None, MapOwnerCapture.None), run, fixture.Pending, new()));
        Assert.Empty(run.Seen);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("map-capture-tests-").FullName;
        internal string Root => _root;
        internal string Pending => Path.Combine(_root, "pending");
        internal string Saved => Path.Combine(_root, "saved");
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }

    private sealed class Runner : ICommandRunner
    {
        internal List<ProcessCommand> Seen { get; } = [];
        internal string? TraceFile { get; set; }
        internal bool PktmonBusy { get; init; }
        internal bool DenyPreflight { get; init; }
        internal bool FailStart { get; init; }
        internal bool NetshMissing { get; init; }
        internal CommandResult? IdleResponse { get; init; }

        public Task<CommandResult> RunAsync(ProcessCommand command, TimeSpan timeout, CancellationToken stop,
            bool captureOutput, int maxOutputCharacters, bool stopProcessOnCancellation)
        {
            Seen.Add(command);
            string[] args = command.Arguments.ToArray();
            CommandResult result = (Path.GetFileName(command.Executable), args) switch
            {
                ("netsh.exe", ["trace", "show", "status"]) when NetshMissing => throw new Win32Exception(2),
                ("netsh.exe", ["trace", "show", "status"]) when DenyPreflight => new(5, "", "Access denied."),
                ("netsh.exe", ["trace", "show", "status"]) when TraceFile is null =>
                    IdleResponse ?? new(0, "There is no trace session currently in progress.", ""),
                ("netsh.exe", ["trace", "show", "status"]) => new(0, "Trace File: " + TraceFile, ""),
                ("netsh.exe", ["trace", "start", ..]) when FailStart => new(1, "", "start failed"),
                ("netsh.exe", ["trace", "start", ..]) => CreateNetsh(args),
                ("netsh.exe", ["trace", "stop"]) => new(0, "", ""),
                ("pktmon.exe", ["status"]) when PktmonBusy => new(0, "収集されたデータ:\n カウンター", ""),
                ("logman.exe", ["create", "trace", ..]) => CreateLogman(args),
                ("logman.exe", ["stop", _, "-ets"]) => new(0, "", ""),
                _ => throw new InvalidOperationException("Unexpected command")
            };
            return Task.FromResult(result);
        }

        private CommandResult CreateNetsh(string[] args)
        {
            TraceFile = args.Single(arg => arg.StartsWith("traceFile=", StringComparison.Ordinal))["traceFile=".Length..];
            File.WriteAllBytes(TraceFile, [1]);
            return new(0, "", "");
        }

        private static CommandResult CreateLogman(string[] args)
        {
            File.WriteAllBytes(args[Array.IndexOf(args, "-o") + 1], [1]);
            return new(0, "", "");
        }

        public void Launch(ProcessCommand command) => throw new NotSupportedException();
    }
}
