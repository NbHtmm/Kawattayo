using Xunit;

namespace ShareFileWatch;

public sealed class AppLogTests
{
    [Fact]
    public async Task TwoWritersAcceptParallelProducersWithoutTearingLines()
    {
        using var area = new LogArea();
        using var first = new AppLogWriter(area.File);
        using var second = new AppLogWriter(area.File);
        const int count = 200;
        await Parallel.ForEachAsync(Enumerable.Range(0, count), TestContext.Current.CancellationToken, (index, _) =>
        {
            (index % 2 == 0 ? first : second).Write("INFO", $"test.event_{index}");
            return ValueTask.CompletedTask;
        });
        first.Dispose();
        second.Dispose();
        await Task.WhenAll(first.Completion, second.Completion).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        var lines = File.ReadAllLines(area.File);
        Assert.Equal(0, first.LossCount + second.LossCount);
        Assert.Equal(count, lines.Length);
        Assert.Equal(Enumerable.Range(0, count), lines.Select(line => int.Parse(line.Split('_')[1])).Order());
        Assert.All(lines, line => Assert.Contains(" INFO pid=", line));
    }

    [Fact]
    public async Task RotationKeepsOneBoundedBackup()
    {
        using var area = new LogArea();
        const int limit = 300;
        using var writer = new AppLogWriter(area.File, maxBytes: limit);
        for (int i = 0; i < 18; i++)
        {
            writer.Write("INFO", $"test.rotate_{i}");
        }
        writer.Dispose();
        await writer.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(0, writer.LossCount);
        Assert.Equal(2, Directory.GetFiles(area.Directory).Length);
        Assert.InRange(new FileInfo(area.File).Length, 1, limit);
        Assert.InRange(new FileInfo(area.File + ".1").Length, 1, limit);
        Assert.Contains("test.rotate_17", await File.ReadAllTextAsync(area.File, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("test.rotate_0", await File.ReadAllTextAsync(area.File + ".1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MalformedEventAndExceptionDetailsDoNotLeakContent()
    {
        using var area = new LogArea();
        using var writer = new AppLogWriter(area.File);
        writer.Write("ERROR", "private/path\nspoofed", new IOException("sensitive message"));
        writer.Dispose();
        await writer.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        var line = Assert.Single(File.ReadAllLines(area.File));
        Assert.Contains("logging.invalid_event error=IOException hresult=0x", line);
        Assert.DoesNotContain("private", line);
        Assert.DoesNotContain("spoofed", line);
        Assert.DoesNotContain("sensitive", line);
    }

    [Fact]
    public async Task FailureKeepsMessageOnOneLineWithoutControlCharactersOrProfilePath()
    {
        using var area = new LogArea();
        using var writer = new AppLogWriter(area.File);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var error = new IOException(
            "netsh の start が失敗しました（終了コード 1）：\r\n  アクセスが \"拒否\" されました。 " + profile + "\\captures\ttrace.etl",
            new TimeoutException("内側の原因"));
        writer.Write("ERROR", "test.failure", error, includeMessage: true);
        writer.Write("ERROR", "test.long", new IOException(new string('x', 5000)), includeMessage: true);
        writer.Dispose();
        await writer.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        string[] lines = File.ReadAllLines(area.File);
        Assert.Equal(2, lines.Length);
        Assert.EndsWith(" ERROR pid=" + Environment.ProcessId + " test.failure error=IOException hresult=0x80131620 message=\"" +
            "netsh の start が失敗しました（終了コード 1）： アクセスが '拒否' されました。 %USERPROFILE%\\captures trace.etl <- 内側の原因\"",
            lines[0]);
        // 長い文言は上限で切り、後続の行を押し出さない。
        Assert.EndsWith(new string('x', 2000) + "…\"", lines[1]);
        Assert.DoesNotContain(new string('x', 2001), lines[1]);
    }

    [Fact]
    public async Task DebugKeepsOnlySafeFieldsOnOneLine()
    {
        using var area = new LogArea();
        using var writer = new AppLogWriter(area.File);
        writer.Write("DEBUG", "test.debug", fields: "received=10 dropped=0\r\nERROR spoofed=\"x\"");
        writer.Write("DEBUG", "test.long", fields: new string('y', 500));
        writer.Dispose();
        await writer.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        string[] lines = File.ReadAllLines(area.File);
        Assert.Equal(2, lines.Length);
        // 改行や引用符は '_' に置き換え、偽装した行を作らせない。
        Assert.EndsWith(" DEBUG pid=" + Environment.ProcessId + " test.debug received=10 dropped=0__ERROR spoofed=_x_", lines[0]);
        Assert.EndsWith(" test.long " + new string('y', 300), lines[1]);
    }

    [Fact]
    public async Task UnwritableDestinationIsolatedFromProducer()
    {
        using var area = new LogArea();
        // 親フォルダになるはずの名前を普通のファイルとして占有する。
        File.WriteAllText(area.File, "preserve");
        using var writer = new AppLogWriter(Path.Combine(area.File, "child.log"), capacity: 1);
        writer.Write("INFO", "test.expected_failure");
        writer.Dispose();
        await writer.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.True(writer.LossCount > 0);
        Assert.Equal("preserve", await File.ReadAllTextAsync(area.File, TestContext.Current.CancellationToken));
    }

    private sealed class LogArea : IDisposable
    {
        internal string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("kw-log-").FullName;
        internal string File => Path.Combine(Directory, "app.log");

        public void Dispose()
        {
            System.IO.File.Delete(File);
            System.IO.File.Delete(File + ".1");
            System.IO.Directory.Delete(Directory);
        }
    }
}
