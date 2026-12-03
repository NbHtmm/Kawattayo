using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace ShareFileWatch;

internal static class DesktopEntry
{
    [STAThread]
    public static int Main(string[] args)
    {
#if KAWATTAYO_SMOKE
        if (args is ["--map-smoke-peer", var first, var second, var udp] &&
            int.TryParse(first, out int a) && int.TryParse(second, out int b) && int.TryParse(udp, out int c))
        {
            try { return DenseMapListeners.RunPeer(a, b, c).GetAwaiter().GetResult(); }
            catch (Exception) { return 1; }
        }
        if (args is ["--hook-test-probe", var output, var received])
        {
            File.WriteAllText(output, received);
            return 0;
        }
        if (args.Length == 3 && args[0] == "--smoke")
        {
            DesktopApp.SmokeFolder = Path.GetFullPath(args[1]);
            DesktopApp.SmokeReport = Path.GetFullPath(args[2]);
            try { return Run([]); }
            catch (Exception error) { File.WriteAllText(DesktopApp.SmokeReport, error.ToString()); return 1; }
        }
#endif
        if (args is [MapMockWorker.Switch])
        {
            return MapMockWorker.Run().GetAwaiter().GetResult();
        }
        if (args.FirstOrDefault() == MapObservationLaunch.Switch)
        {
            // 専用ウィンドウは本体のミューテックス、設定DB、通知、フックに触れない。
            if (!MapObservationLaunch.TryParse(args, out var mapLaunch) || mapLaunch is null ||
                !MapObservationLaunch.IsAdministrator()) return 1;
            using var mapLog = AppLog.Initialize();
            AppLog.Info("map.elevated.start");
            DesktopApp.ObservationLaunch = mapLaunch;
            try { return Run([]); }
            catch (Exception error) { WinDesktop.Message(error.Message); return 1; }
        }

        // 旧版と同じ保存先のデータを二つのプロセスが同時に操作しない。
        using var mutex = new Mutex(false, @"Local\ShareFileWatch-v1");
        bool owner;
        try { owner = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { owner = true; }
        if (!owner)
        {
            if (WindowActivation.Send(WindowActivation.FromArguments(args))) return 0;
            WinDesktop.Message("起動済みのかわったよに接続できませんでした。通知領域から画面を開いてください。");
            return 1;
        }
        using var log = AppLog.Initialize();
        AppLog.Info("desktop.start");
        try
        {
            return Run(args);
        }
        catch (Exception error)
        {
            AppLog.Error("desktop.unhandled", error);
            WinDesktop.Message(error.Message);
            return 1;
        }
        finally
        {
            AppLog.Info("desktop.stop");
            mutex.ReleaseMutex();
        }
    }
    private static int Run(string[] args) => AppBuilder.Configure<DesktopApp>().UseWin32().UseSkia().UseHarfBuzz()
        .StartWithClassicDesktopLifetime(args, ShutdownMode.OnMainWindowClose);
}

internal sealed class DesktopApp : Application
{
    internal static MapObservationLaunch? ObservationLaunch;
#if KAWATTAYO_SMOKE
    internal static string? SmokeFolder, SmokeReport;
#endif
    private static MonitorSession CreateMonitor(string directory) =>
        new(StateStore.BesideExecutable(directory), new AvaloniaMonitorTimer(), new AvaloniaMonitorTimer());

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new global::Dock.Avalonia.Themes.Fluent.DockFluentTheme());
        DesktopAppearance.Install(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
#if KAWATTAYO_SMOKE
            if (SmokeFolder is { } fixture && SmokeReport is { } report)
            {
                var monitor = CreateMonitor(fixture);
                monitor.State.KeepInTray = false;
                var window = new DesktopWindow(monitor, new WindowsAppPaths(fixture).CreateCheckpoints());
                window.AttachSmoke(report, fixture);
                desktop.MainWindow = window;
            }
            else
#endif
            if (ObservationLaunch is { } launch)
            {
                RequestedThemeVariant = launch.Dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
                desktop.MainWindow = new CommunicationMapWindow(observationLaunch: launch);
            }
            else
            {
                var window = new DesktopWindow(CreateMonitor(AppContext.BaseDirectory), new WindowsAppPaths(AppContext.BaseDirectory).CreateCheckpoints());
                desktop.MainWindow = window;
                var request = WindowActivation.FromArguments(desktop.Args ?? []);
                window.ShowActivated = request != WindowRequest.Collector;
                if (request == WindowRequest.Collector) window.Opened += OpenCollectorOnce;
                void OpenCollectorOnce(object? sender, EventArgs args)
                {
                    window.Opened -= OpenCollectorOnce;
                    Dispatcher.UIThread.Post(() =>
                    {
                        window.ShowActivated = true;
                        window.ActivateWindow(request);
                        window.Hide();
                    });
                }
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
