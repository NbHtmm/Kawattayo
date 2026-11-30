using Xunit;

namespace ShareFileWatch;

public sealed class WindowsCommandRunnerTests
{
    [Fact]
    public void OptionsKeepArgumentsSeparateAndDoNotUseAShell()
    {
        var info = WindowsCommandRunner.StartInfo(new("sample.exe", ["a b", "c&d"]), capture: true, hideWindow: true);
        Assert.False(info.UseShellExecute);
        Assert.True(info.RedirectStandardOutput && info.RedirectStandardError);
        Assert.Equal(new[] { "a b", "c&d" }, info.ArgumentList);
    }

    [Fact]
    public async Task CapturesRealOutputAndRejectsOversizedOutput()
    {
        var runner = WindowsCommandRunner.Shared;
        var command = new ProcessCommand(Path.Combine(Environment.SystemDirectory, "hostname.exe"), []);
        Assert.Equal(0, (await runner.RunAsync(command, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).ExitCode);
        await Assert.ThrowsAsync<IOException>(() => runner.RunAsync(command, TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken, maxOutputCharacters: 0));
    }

    [Fact]
    public async Task CancellationBeforeStartDoesNotAttemptToLaunchExecutable()
    {
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WindowsCommandRunner.Shared.RunAsync(
            new("unused-nonexistent.exe", []), TimeSpan.FromSeconds(5), cancelled.Token));
    }
}
