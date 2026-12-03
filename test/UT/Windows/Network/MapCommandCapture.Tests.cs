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
        var session = await MapCaptureSelection.Start(new(), run, fixture.Pending, new(), true, _ => { });
        Assert.True(session.HasPackets);
        Assert.Equal("netsh trace", session.Method);
        session.RequestStop();
        var result = await session.Save(fixture.Saved);
        Assert.Equal("packets-netsh.etl", Assert.Single(result).Relative);
        Assert.True(File.Exists(Path.Combine(fixture.Saved, "packets-netsh.etl")));
        Assert.All(run.Seen, cmd => Assert.Equal("netsh.exe", Path.GetFileName(cmd.Executable)));
        Assert.Contains(run.Seen, cmd => cmd.Arguments.Contains("provider=Microsoft-Windows-Kernel-Process"));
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
        await Assert.ThrowsAsync<IOException>(() => MapCaptureSelection.Start(new(), run, fixture.Pending, new(), false, _ => { }));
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
    public async Task Start_FallsBackFromBusyNetshAndPktmonToNamedLogmanWithoutStoppingForeignSessions()
    {
        using var fixture = new Fixture();
        var run = new Runner { TraceFile = @"C:\foreign\netsh.etl", PktmonBusy = true };
        var session = await MapCaptureSelection.Start(new(), run, fixture.Pending, new(), false, _ => { });
        Assert.False(session.HasPackets);
        session.RequestStop();
        var result = await session.Save(fixture.Saved);
        Assert.Equal("process-trace.etl", Assert.Single(result).Relative);
        Assert.Equal(new[] { "netsh.exe", "pktmon.exe", "logman.exe", "logman.exe" },
            run.Seen.Select(cmd => Path.GetFileName(cmd.Executable)));
        Assert.Equal(run.Seen[2].Arguments[2], run.Seen[3].Arguments[1]);
    }

    [Fact]
    public async Task Start_WithNetshDisabledNeverTouchesIt()
    {
        using var fixture = new Fixture();
        var run = new Runner();
        var session = await MapCaptureSelection.Start(new(Netsh: false, Pktmon: false), run, fixture.Pending, new(), false, _ => { });
        Assert.False(session.HasPackets);
        await session.Save(fixture.Saved);
        Assert.All(run.Seen, cmd => Assert.Equal("logman.exe", Path.GetFileName(cmd.Executable)));
    }

    [Fact]
    public async Task Start_WithAllMethodsDisabledDoesNotLaunchAnything()
    {
        var run = new Runner();
        await Assert.ThrowsAsync<IOException>(() => MapCaptureSelection.Start(new(false, false, false), run,
            @"C:\fixture", new(), false, _ => { }));
        Assert.Empty(run.Seen);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Start_AmbiguousStartOrRejectedPreflightNeverTriesAnotherBackend(bool denyPreflight)
    {
        using var fixture = new Fixture();
        var run = new Runner { DenyPreflight = denyPreflight, FailStart = !denyPreflight };
        await Assert.ThrowsAsync<IOException>(() =>
            MapCaptureSelection.Start(new(), run, fixture.Pending, new(), false, _ => { }));
        Assert.All(run.Seen, cmd => Assert.Equal("netsh.exe", Path.GetFileName(cmd.Executable)));
        Assert.DoesNotContain(run.Seen, cmd => cmd.Arguments.SequenceEqual(["trace", "stop"]));
    }

    [Fact]
    public async Task Start_WhenNetshIsNotInstalledTriesPktmonWithoutMutatingNetsh()
    {
        using var fixture = new Fixture();
        var run = new Runner { NetshMissing = true, PktmonBusy = true };
        await Assert.ThrowsAsync<IOException>(() => MapCaptureSelection.Start(new(Logman: false), run,
            fixture.Pending, new(), false, _ => { }));
        Assert.Equal(new[] { "netsh.exe", "pktmon.exe" }, run.Seen.Select(cmd => Path.GetFileName(cmd.Executable)));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("map-capture-tests-").FullName;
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
