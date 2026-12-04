using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TrafficLab;

/// @brief パネルの表示状態と試験通信を分ける。画面を隠しても親はパイプと通信を保持する。
internal sealed class NodeDesktopHost : ApplicationContext
{
    private readonly PortableNodeRunner _window;
    private readonly CancellationTokenSource _closing = new();
    private bool _hasShownWindow;
    private bool _disposed;
    internal int ExitCode { get; private set; }

    internal NodeDesktopHost(string profile, string channel, bool withoutGui)
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("ノードEXEの場所を特定できません。");
        _window = new PortableNodeRunner(exe, profile, Path.Combine(AppContext.BaseDirectory, "traffic-definitions"));
        _window.FormClosed += (_, _) => ExitThread();
        _ = _window.Handle;
        _window.UnattendedFailure += OnUnattendedFailure;

        try
        {
            if (withoutGui)
            {
                _window.StartConfiguredNode();
            }
            else
            {
                ShowWindow();
            }
            _ = NodeGuiPipe.ListenAsync(channel, DispatchAsync, _closing.Token);
        }
        catch
        {
            _window.Dispose();
            _closing.Dispose();
            throw;
        }
    }

    private void OnUnattendedFailure(string message)
    {
        if (!_hasShownWindow)
        {
            Console.Error.WriteLine(message);
            ExitCode = 1;
            ExitThread();
        }
    }

    /// @brief パイプの受信スレッドではフォームに触れない。
    private async Task<NodeControlResponse> DispatchAsync(NodeControlRequest request, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<NodeControlResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _window.BeginInvoke(() => Dispatch(request, completion, cancellationToken));
        return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private void Dispatch(NodeControlRequest request, TaskCompletionSource<NodeControlResponse> completion, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return;
        }
        var response = new NodeControlResponse { Id = request.Id, Operation = request.Operation };
        try
        {
            // このパイプは画面の起動と状態確認専用。任意の実行やファイル指定は受け付けない。
            switch (request.Operation)
            {
                case "showGui":
                    ShowWindow();
                    break;
                case "start":
                    _window.StartConfiguredNode();
                    break;
                case "status":
                    _window.CopyStatus(response);
                    response.HostProcessId = Environment.ProcessId;
                    break;
                default:
                    throw new ArgumentException("未対応の画面制御操作です。");
            }
            response.Success = true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
        {
            response.ErrorCode = "node_error";
            response.Error = error.Message;
        }
        completion.TrySetResult(response);
    }

    private void ShowWindow()
    {
        _window.Show();
        _hasShownWindow = true;
        if (_window.WindowState == FormWindowState.Minimized)
        {
            _window.WindowState = FormWindowState.Normal;
        }
        _window.Activate();
    }

    protected override void Dispose(bool disposing)
    {
        // WinForms と呼び出し側のどちらが先に破棄しても、後片付けは一度だけ行う。
        if (disposing && !_disposed)
        {
            _disposed = true;
            _closing.Cancel();
            _closing.Dispose();
            _window.Dispose();
        }
        base.Dispose(disposing);
    }
}
