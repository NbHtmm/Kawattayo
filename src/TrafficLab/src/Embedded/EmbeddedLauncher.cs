using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TrafficLab;

/// @brief 既存の通信模擬ウィンドウを本体と同一プロセス内の STA で運用する。
public sealed class EmbeddedLauncher
{
    private readonly object gate = new();
    private TaskCompletionSource<bool> finished;
    private Launcher window;
    private bool closing;

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ShowWindow(IntPtr window, int command);

    public void Open(string workerPath, string registrationDirectory, Action<Exception> failed, Action<string> openDefinitions = null)
    {
        lock (gate)
        {
            // 連打しても既存の編集画面だけを前面へ戻す。
            if (finished is not null)
            {
                Post(window, Activate);
                return;
            }
            closing = false;
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            finished = completion;
            var thread = new Thread(() => Run(workerPath, registrationDirectory, failed, openDefinitions, completion))
            {
                Name = "Kawattayo TrafficLab UI",
                IsBackground = true
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
    }

    public Task CloseAsync()
    {
        lock (gate)
        {
            // 初期化中なら Shown で閉じる。稼働中のノードは Launcher が停止する。
            closing = true;
            Post(window, form => form.Close());
            return finished?.Task ?? Task.CompletedTask;
        }
    }

    private void Run(string workerPath, string registrationDirectory, Action<Exception> failed, Action<string> openDefinitions,
        TaskCompletionSource<bool> completion)
    {
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, threadScope: true);
            using var form = new Launcher(workerPath, registrationDirectory, openDefinitions);
            form.Text = "かわったよ | 通信模擬";
            form.Shown += (_, _) =>
            {
                lock (gate)
                {
                    window = form;
                    if (closing)
                    {
                        Post(form, item => item.Close());
                    }
                    else
                    {
                        // 本体がトレイ用に非表示で起動していても、明示的に開いた画面は表示する。
                        Post(form, Activate);
                    }
                }
            };
            Application.Run(form);
        }
        catch (Exception error)
        {
            failed(error);
        }
        finally
        {
            lock (gate)
            {
                window = null;
                finished = null;
            }
            completion.TrySetResult(true);
        }
    }

    private static void Activate(Launcher form)
    {
        if (form.WindowState == FormWindowState.Minimized)
        {
            form.WindowState = FormWindowState.Normal;
        }
        const int ShowNormal = 1;
        ShowWindow(form.Handle, ShowNormal);
        form.Activate();
    }

    private static void Post(Launcher form, Action<Launcher> action)
    {
        if (form is null)
        {
            return;
        }
        try
        {
            form.BeginInvoke(() => action(form));
        }
        catch (InvalidOperationException)
        {
            // 閉じた直後でハンドルが消えている場合、新しい画面は作らない。
        }
    }
}
