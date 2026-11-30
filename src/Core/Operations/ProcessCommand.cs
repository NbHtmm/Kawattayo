using System.Text;

namespace ShareFileWatch;

// アプリの各機能は引数を値の配列で渡し、シェルや文字列連結に頼らない。
internal sealed record ProcessCommand(string Executable, IReadOnlyList<string> Arguments, string? WorkingDirectory = null,
    Encoding? OutputEncoding = null, Encoding? ErrorEncoding = null);
internal sealed record CommandResult(int ExitCode, string StandardOutput, string StandardError);

internal interface ICommandRunner
{
    Task<CommandResult> RunAsync(ProcessCommand command, TimeSpan timeout, CancellationToken stop,
        bool captureOutput = true, int maxOutputCharacters = 32 * 1024 * 1024, bool stopProcessOnCancellation = true);
    void Launch(ProcessCommand command);
}
