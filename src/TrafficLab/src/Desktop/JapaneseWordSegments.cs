using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TrafficLab;

internal static class JapaneseWordSegments
{
    // The OS provides WordsSegmenter. Windows PowerShell hosts the WinRT projection
    // without adding a Windows SDK NuGet dependency to the distributable.
    // The command is fixed; labels are JSON on stdin, never part of the command line.
    private const string Script = """
        $ErrorActionPreference = 'Stop'
        $enc = New-Object System.Text.UTF8Encoding($false)
        [Console]::InputEncoding = [Console]::OutputEncoding = $enc
        $labels = ConvertFrom-Json -InputObject ([Console]::In.ReadToEnd())
        $type = [Windows.Data.Text.WordsSegmenter,Windows.Data.Text,ContentType=WindowsRuntime]
        $segmenter = [Activator]::CreateInstance($type, [object[]]@('ja-JP'))
        $result = New-Object 'System.Collections.Generic.List[object]'
        foreach($label in $labels) { $result.Add([string[]]@($segmenter.GetTokens($label) | ForEach-Object { $_.Text })) }
        [Console]::Write((ConvertTo-Json -InputObject $result.ToArray() -Depth 4 -Compress))
        """;

    internal static async Task<(string[][] Tokens, bool UsedWindows)> Split(string[] input, CancellationToken cancel)
    {
        if (input.Length == 0) return ([], true);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var start = new ProcessStartInfo {
            FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = Format.Utf8, StandardOutputEncoding = Format.Utf8
        };
        foreach (string arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", Script })
            start.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = start };
        bool started = false;
        try
        {
            started = process.Start();
            if (!started) return (Fallback(input), false);
            var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var errors = process.StandardError.ReadToEndAsync(deadline.Token);
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(input).AsMemory(), deadline.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(deadline.Token);
            string json = await output;
            await errors;
            if (process.ExitCode != 0) return (Fallback(input), false);
            var parsed = JsonSerializer.Deserialize<string[][]>(json);
            if (parsed?.Length != input.Length || parsed.Any(x => x == null))
                return (Fallback(input), false);
            return (parsed, true);
        }
        catch (Exception e) when (!cancel.IsCancellationRequested &&
            (e is OperationCanceledException or IOException or System.ComponentModel.Win32Exception or JsonException or InvalidOperationException))
        { return (Fallback(input), false); }
        finally
        {
            if (started)
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    private static string[][] Fallback(string[] input) => input.Select(x => new[] { x }).ToArray();
}
