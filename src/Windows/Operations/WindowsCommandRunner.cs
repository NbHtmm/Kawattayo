using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace ShareFileWatch;

internal sealed class WindowsCommandRunner : ICommandRunner
{
    internal static readonly ICommandRunner Shared = new WindowsCommandRunner();

    internal static ProcessStartInfo StartInfo(ProcessCommand command, bool capture, bool hideWindow)
    {
        var start = new ProcessStartInfo(command.Executable)
        {
            UseShellExecute = false,
            CreateNoWindow = hideWindow,
            RedirectStandardOutput = capture,
            RedirectStandardError = capture
        };
        if (command.WorkingDirectory is { } directory) start.WorkingDirectory = directory;
        if (capture)
        {
            start.StandardOutputEncoding = command.OutputEncoding;
            start.StandardErrorEncoding = command.ErrorEncoding;
        }
        foreach (string argument in command.Arguments) start.ArgumentList.Add(argument);
        return start;
    }

    public void Launch(ProcessCommand command)
    {
        using var process = Start(command, capture: false, hideWindow: false);
    }

    public async Task<CommandResult> RunAsync(ProcessCommand command, TimeSpan timeout, CancellationToken stop,
        bool captureOutput = true, int maxOutputCharacters = 32 * 1024 * 1024, bool stopProcessOnCancellation = true)
    {
        if (maxOutputCharacters < 0) throw new ArgumentOutOfRangeException(nameof(maxOutputCharacters));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(timeout);
        stop.ThrowIfCancellationRequested();
        using var process = Start(command, captureOutput, hideWindow: true);
        try
        {
            var readOut = captureOutput ? Drain(process.StandardOutput, maxOutputCharacters, deadline.Token) : Task.FromResult(("", false));
            var readError = captureOutput ? Drain(process.StandardError, maxOutputCharacters, deadline.Token) : Task.FromResult(("", false));
            await Task.WhenAll(process.WaitForExitAsync(deadline.Token), readOut, readError).ConfigureAwait(false);
            var (stdout, truncatedOut) = await readOut.ConfigureAwait(false);
            var (stderr, truncatedError) = await readError.ConfigureAwait(false);
            if (truncatedOut || truncatedError)
                throw new IOException("外部コマンドの出力が上限を超えました。");
            if (process.ExitCode != 0)
            {
                AppLog.Warning("process.nonzero_exit");
            }
            return new(process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            // 終了済みとの競合や権限で終了できない場合も、本来のキャンセルを上書きしない。
            if (stopProcessOnCancellation || !stop.IsCancellationRequested) TryStop(process);
            stop.ThrowIfCancellationRequested();
            AppLog.Warning("process.timed_out");
            throw new TimeoutException("外部コマンドがタイムアウトしました。");
        }
        catch (Exception ex)
        {
            TryStop(process);
            AppLog.Error("process.execution_failed", ex);
            throw;
        }
    }

    private static void TryStop(Process process)
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            AppLog.Warning("process.stop_failed", e);
        }
    }

    private static Process Start(ProcessCommand command, bool capture, bool hideWindow)
    {
        try
        {
            return Process.Start(StartInfo(command, capture, hideWindow)) ?? throw new IOException("外部コマンドを起動できません。");
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or ArgumentException or InvalidOperationException)
        {
            AppLog.Error("process.start_failed", ex);
            throw;
        }
    }

    private static async Task<(string, bool)> Drain(StreamReader reader, int limit, CancellationToken stop)
    {
        var result = new StringBuilder(Math.Min(limit, 4096));
        var buffer = new char[4096];
        bool truncated = false;
        int n;
        while ((n = await reader.ReadAsync(buffer.AsMemory(), stop).ConfigureAwait(false)) > 0)
        {
            int retained = Math.Min(n, limit - result.Length);
            result.Append(buffer, 0, retained);
            truncated |= retained != n;
        }
        return (result.ToString(), truncated);
    }
}
