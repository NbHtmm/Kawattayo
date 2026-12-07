using System.ComponentModel;
using Avalonia.Controls;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private readonly List<MapTraffic> _recentTraffic = [];
    private WindowsTrafficEvents? _observer;
    private DateTimeOffset _observeUntil;
    private string _observationNotice = "";
    private Button _observationButton = null!;
    private bool _startingObservation, _observationNeedsElevation, _requestingElevation;
    private readonly bool _elevatedMap;
    private MapObservationLaunch? _observationLaunch;
    private Dictionary<int, long> _observerIdentities = new();
    private int _anchorPid;

    private bool _autoAttempted, _autoSession;
    private int _observationGeneration;
    private readonly TextBlock _observationLabel = Label("観測オフ");
    private readonly Border _observationBadge = new()
    {
        CornerRadius = new Avalonia.CornerRadius(6), Padding = new Avalonia.Thickness(8, 4),
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
    };

    /// @brief 一時停止・エラー・観測中を色だけでなく文言で区別する。
    private void UpdateObservationStatus()
    {
        bool auto = _preferences.Display.AlwaysObserve;
        string color;
        if (_observer is { } observer)
        {
            string caption = _autoSession ? "監視中（自動）" : "監視中（手動）";
            _observationLabel.Text = observer.Dropped == 0 ? caption : $"{caption} · キュー欠落 {observer.Dropped}";
            color = observer.Dropped == 0 ? ObserveActiveColor : ObserveWarningColor;
        }
        else if (_requestingElevation)
        {
            _observationLabel.Text = "Windows の確認待ち…";
            color = ObserveWarningColor;
        }
        else if (_observationNotice.Length != 0)
        {
            _observationLabel.Text = _observationNotice;
            color = ObserveWarningColor;
        }
        else if (_startingObservation || auto && !_autoAttempted)
        {
            _observationLabel.Text = "監視を準備中…";
            color = ObserveWarningColor;
        }
        else
        {
            _observationLabel.Text = "観測オフ";
            color = Muted;
        }

        _observationBadge.BorderBrush = MapBrush(color);
        _observationLabel.Foreground = MapBrush(color);
        _observationButton.Content = auto ? (_observer is null && _autoAttempted ? "観測を再試行" : "自動観測オン") :
            (_observer is null ? (_observationNeedsElevation ? "観測を再試行" : "送受信を観測…") : "送受信の観測を終了");
        _observationButton.IsEnabled = !_startingObservation && !_requestingElevation && (!auto || _observer is null && _autoAttempted);
    }

    private Button ObservationButton()
    {
        _observationBadge.Child = _observationLabel;
        _observationBadge.BorderThickness = new Avalonia.Thickness(1);
        _observationLabel.FontWeight = Avalonia.Media.FontWeight.SemiBold;
        Avalonia.Automation.AutomationProperties.SetAutomationId(_observationLabel, "MapObservationStatus");
        _observationButton = new Button { Content = "送受信を観測…" };
        Avalonia.Automation.AutomationProperties.SetAutomationId(_observationButton, "MapObservationButton");
        _observationButton.Click += async (_, _) => await ToggleObservation();
        return _observationButton;
    }

    private async Task ToggleObservation()
    {
        if (_requestingElevation || _startingObservation || _closed)
        {
            return;
        }
        if (_observationNeedsElevation && !_elevatedMap && !MapObservationLaunch.IsAdministrator())
        {
            await OpenElevatedObservation();
            return;
        }

        // 自動モードでは失敗後の再試行だけを受け付け、停止は設定から行う。
        if (_preferences.Display.AlwaysObserve)
        {
            _autoAttempted = false;
            _observationNotice = "";
            UpdateObservationStatus();
            await Refresh();
            return;
        }
        if (_observer is not null)
        {
            if (_snapshot is { } snapshot)
            {
                CollectTraffic(snapshot);
            }
            StopObservation();
            Render(true);
            return;
        }
        if ((_processList.SelectedItem as MapProcessItem)?.Process is not { Started: > 0 } process)
        {
            _status.Text = "観測するプロセスを左の一覧から選んでください。";
            return;
        }
        var scope = (_graph?.Nodes.Select(n => n.Process).OfType<MapProcess>().Where(p => p.Started > 0)
            ?? []).Append(process).DistinctBy(p => p.Pid).ToDictionary(p => p.Pid, p => p.Started);
        await StartObservation(scope, automatic: false, process.Pid);
    }

    /// @brief UAC は失敗直後ではなく、利用者が再試行を押したときだけ要求する。
    private async Task OpenElevatedObservation()
    {
        var selected = (_processList.SelectedItem as MapProcessItem)?.Process;
        bool automatic = _preferences.Display.AlwaysObserve;
        if (!automatic && selected is not { Started: > 0 })
        {
            _status.Text = "観測するプロセスを左の一覧から選んでください。";
            return;
        }
        var request = new MapObservationLaunch(automatic, selected is { Started: > 0 } ? selected.Pid : 0,
            selected is { Started: > 0 } ? selected.Started : 0,
            ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark, SelectedGroup is { Length: <= 40 } group ? group : "");
        _requestingElevation = true;
        UpdateObservationStatus();
        try
        {
            await Task.Run(request.RequestElevation);
            if (!_closed) Close();
        }
        catch (Win32Exception e) when (e.NativeErrorCode == MapObservationLaunch.Cancelled)
        {
            _observationNotice = "未観測：管理者権限が承認されませんでした";
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            _observationNotice = "未観測：管理者として通信マップを開けません";
            AppLog.Warning("map.etw.elevated_launch_failed", e);
        }
        finally
        {
            _requestingElevation = false;
            if (!_closed) UpdateObservationStatus();
        }
    }

    private async Task ApplyElevatedSelection()
    {
        if (_observationLaunch is not { } request) return;
        _observationLaunch = null;
        if (request.Group.Length != 0 && _preferences.Groups.ContainsKey(request.Group))
        {
            ReloadGroups(request.Group);
        }
        if (_processList.ItemsSource is MapProcessItem[] items &&
            items.FirstOrDefault(p => p.Process.Pid == request.Pid && p.Process.Started == request.Started) is { } selected)
        {
            _processList.SelectedItem = selected;
            if (!request.Automatic) await ToggleObservation();
        }
        else if (!request.Automatic)
        {
            _observationNotice = "未観測：対象が終了しました。選び直してください";
            UpdateObservationStatus();
        }
    }

    /// @brief 初回一覧の取得直後に開始。権限エラーを周期ごとに繰り返さない。
    private async Task EnsureAutomaticObservation(MapSnapshot snapshot)
    {
        if (!_preferences.Display.AlwaysObserve || _autoAttempted || _startingObservation || _closed)
        {
            return;
        }
        _autoAttempted = true;
        await StartObservation(EligibleIdentities(snapshot), automatic: true, anchorPid: 0);
    }

    private static Dictionary<int, long> EligibleIdentities(MapSnapshot snapshot) =>
        snapshot.Processes.Values.Where(p => p.Started > 0).ToDictionary(p => p.Pid, p => p.Started);

    /// @brief 開始待ち中の設定変更や画面終了では、新しく作ったセッションを採用しない。
    private async Task StartObservation(Dictionary<int, long> scope, bool automatic, int anchorPid)
    {
        if (_startingObservation || _closed)
        {
            return;
        }
        int generation = _observationGeneration;
        _startingObservation = true;
        _observationNeedsElevation = false;
        _observationNotice = "";
        UpdateObservationStatus();
        try
        {
            var observer = await Task.Run(() => new WindowsTrafficEvents(scope.Keys, allowEmptyScope: automatic));
            if (_closed || generation != _observationGeneration)
            {
                observer.Dispose();
                return;
            }
            _observer = observer;
            _trafficTimer.Start();
            AppLog.Debug("map.etw.started", $"scope={scope.Count} automatic={automatic}");
            _observerIdentities = scope;
            _anchorPid = anchorPid;
            _autoSession = automatic;
            _observeUntil = automatic ? DateTimeOffset.MaxValue : DateTimeOffset.Now.AddMinutes(5);
            _recentTraffic.Clear();
            Render(true);
        }
        catch (Exception e) when (e is Win32Exception or EntryPointNotFoundException or IOException or ArgumentException)
        {
            if (!_closed && generation == _observationGeneration)
            {
                _observationNeedsElevation = e is Win32Exception { NativeErrorCode: 5 or 1314 };
                _observationNotice = _observationNeedsElevation
                    ? "未観測：権限不足" : "未観測：開始できません";
            }
            AppLog.Warning("map.etw.start_failed", e);
        }
        finally
        {
            _startingObservation = false;
            if (!_closed)
            {
                UpdateObservationStatus();
            }
        }
    }

    /// @brief 設定変更でセッションを切り替えても、別のツールやOSのセッションには触れない。
    private void ResetObservationMode()
    {
        _observationGeneration++;
        _autoAttempted = false;
        StopObservation();
        Render(true);
        _ = Refresh();
    }

    private MapTraffic[] CollectTraffic(MapSnapshot snapshot, bool refreshScope = false)
    {
        var now = DateTimeOffset.Now;
        if (_observer is not { } observer)
        {
            return [];
        }
        var batch = observer.Drain().Where(m =>
            snapshot.Processes.TryGetValue(m.Pid, out var current) &&
            _observerIdentities.TryGetValue(m.Pid, out long start) && current.Started == start &&
            m.Time.UtcTicks >= start).ToArray();
        _recentTraffic.AddRange(batch);
        _recentTraffic.RemoveAll(item => now - item.Time > TimeSpan.FromSeconds(15));
        if (_recentTraffic.Count > 4096)
        {
            _recentTraffic.RemoveRange(0, _recentTraffic.Count - 4096);
        }
        // PIDの再利用を避けるため、今回までのイベントは前回の開始時刻で照合してから対象を更新する。
        if (_autoSession && refreshScope)
        {
            _observerIdentities = EligibleIdentities(snapshot);
            observer.UpdateScope(_observerIdentities.Keys);
        }
        if (observer.Completion.IsCompleted || now >= _observeUntil ||
            !_autoSession && snapshot.Processes.TryGetValue(_anchorPid, out var p) && p.Started != _observerIdentities[_anchorPid])
        {
            StopObservation();
            if (observer.Completion.Exception is { } error)
            {
                AppLog.Warning("map.etw.read_failed", error);
                _observationNotice = "未観測：受信エラー";
            }
            else if (_preferences.Display.AlwaysObserve)
            {
                _observationNotice = "未観測：セッション停止";
            }
        }
        UpdateObservationStatus();
        return batch;
    }

    private void StopObservation()
    {
        var observer = _observer;
        _observer = null;
        _trafficTimer.Stop();
        observer?.Dispose();
        _autoSession = false;
        _observationNeedsElevation = false;
        _observationNotice = "";
        _recentTraffic.Clear();
        UpdateObservationStatus();
    }
}
