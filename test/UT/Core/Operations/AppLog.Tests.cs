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
