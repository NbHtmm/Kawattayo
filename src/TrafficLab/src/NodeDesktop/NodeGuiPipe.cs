using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace TrafficLab;

/// @brief 同じ Windows ユーザーとデスクトップ内で、既存ノードの画面だけを操作する。
internal static class NodeGuiPipe
{
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private const int MaxLine = 2048;

    internal static async Task ListenAsync(string name,
        Func<NodeControlRequest, CancellationToken, Task<NodeControlResponse>> dispatch, CancellationToken lifetime)
    {
        using var process = Process.GetCurrentProcess();
        while (!lifetime.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
                await pipe.WaitForConnectionAsync(lifetime).ConfigureAwait(false);

                // 同じユーザーでも、別セッションやリモートのクライアントでは開かない。
                if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint sessionId) || sessionId != process.SessionId)
                {
                    continue;
                }

                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                deadline.CancelAfter(TimeSpan.FromSeconds(3));
                using var reader = new StreamReader(pipe, Format.Utf8, false, 1024, true);
                using var writer = new StreamWriter(pipe, Format.Utf8, 1024, true);
                string line = await ReadFrameAsync(reader, deadline.Token).ConfigureAwait(false);
                var request = JsonSerializer.Deserialize(line, NodeControlJson.Default.NodeControlRequest);
                if (request == null || request.Version != 1 || request.Id < 1)
                {
                    throw new InvalidDataException("画面制御の電文が正しくありません。");
                }
                var response = await dispatch(request, deadline.Token).ConfigureAwait(false);
                await WriteFrameAsync(writer, JsonSerializer.Serialize(response, NodeControlJson.Default.NodeControlResponse), deadline.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or JsonException or OperationCanceledException
                or UnauthorizedAccessException or System.Text.DecoderFallbackException)
            {
                // 壊れた電文や切断でノードを巻き込まない。作成失敗時の連続ループも避ける。
                try { await Task.Delay(100, lifetime).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    internal static async Task RequestAsync(string name, string operation)
    {
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, Options);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
            using var reader = new StreamReader(pipe, Format.Utf8, false, 1024, true);
            using var writer = new StreamWriter(pipe, Format.Utf8, 1024, true);
            var request = new NodeControlRequest { Id = 1, Operation = operation };
            await WriteFrameAsync(writer, JsonSerializer.Serialize(request, NodeControlJson.Default.NodeControlRequest), deadline.Token)
                .ConfigureAwait(false);
            var line = await ReadFrameAsync(reader, deadline.Token).ConfigureAwait(false);
            var reply = JsonSerializer.Deserialize(line, NodeControlJson.Default.NodeControlResponse);
            if (reply == null || reply.Version != 1 || reply.Id != request.Id || reply.Operation != operation || !reply.Success)
            {
                throw new IOException(reply?.Error ?? "模擬ノードの応答が正しくありません。");
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new UnauthorizedAccessException("起動済みの模擬ノードに接続できません。同じ管理者権限で開いてください。", ex);
        }
        catch (OperationCanceledException ex)
        {
            throw new TimeoutException("起動済みの模擬ノードから応答がありません。起動が終わってから、同じ管理者権限で開いてください。", ex);
        }
    }

    private static async Task<string> ReadFrameAsync(StreamReader reader, CancellationToken token)
    {
        var chars = new char[MaxLine];
        for (int offset = 0; offset < chars.Length; offset++)
        {
            if (await reader.ReadAsync(chars.AsMemory(offset, 1), token).ConfigureAwait(false) == 0)
            {
                throw new EndOfStreamException("画面制御パイプが閉じました。");
            }
            if (chars[offset] == '\n')
            {
                return new string(chars, 0, offset);
            }
        }
        throw new InvalidDataException("画面制御の電文が長すぎます。");
    }

    private static async Task WriteFrameAsync(StreamWriter writer, string message, CancellationToken token)
    {
        await writer.WriteLineAsync(message.AsMemory(), token).ConfigureAwait(false);
        await writer.FlushAsync(token).ConfigureAwait(false);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint sessionId);
}
