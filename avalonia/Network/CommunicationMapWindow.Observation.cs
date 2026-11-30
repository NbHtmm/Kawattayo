using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private readonly List<MapTraffic> _recentTraffic = [];
    private readonly List<MapTraffic> _recorded = [];
    private WindowsTrafficEvents? _observer;
    private DateTimeOffset _observeUntil;
    private string _observationNotice = "";
    private (string Protocol, IPEndPoint Left, IPEndPoint Right, string Key, DateTimeOffset Started, HashSet<int> Owners)? _recording;
    private string? _recordedKey;
    private Button _observationButton = null!;
    private TextBlock? _recordingStatus;
    private bool _startingObservation;
    private Dictionary<int, long> _observerIdentities = new();
    private int _anchorPid;

    private Button ObservationButton()
    {
        _observationButton = new Button { Content = "送受信を観測…" };
        _observationButton.Click += async (_, _) => await ToggleObservation();
        return _observationButton;
    }

    private async Task ToggleObservation()
    {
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
        if (_startingObservation)
        {
            return;
        }
        if ((_processList.SelectedItem as MapProcessItem)?.Process is not { Started: > 0 } process)
        {
            _status.Text = "観測するプロセスを左の一覧から選んでください。";
            return;
        }
        _startingObservation = true;
        _observationButton.IsEnabled = false;
        try
        {
            // 現在の図のプロセスだけを対象にする。別の観測セッションは停止・再利用しない。
            var scope = (_graph?.Nodes.Select(n => n.Process).OfType<MapProcess>().Where(p => p.Started > 0)
                ?? []).Append(process).DistinctBy(p => p.Pid).ToDictionary(p => p.Pid, p => p.Started);
            var observer = await Task.Run(() => new WindowsTrafficEvents(scope.Keys));
            if (_closed)
            {
                observer.Dispose();
                return;
            }
            _observer = observer;
            _observerIdentities = scope;
            _anchorPid = process.Pid;
            _observeUntil = DateTimeOffset.Now.AddMinutes(5);
            _recentTraffic.Clear();
            _observationNotice = " · 送受信観測中（最大5分、本文なし）";
            _observationButton.Content = "送受信の観測を終了";
            Render(true);
        }
        catch (Exception e) when (e is Win32Exception or EntryPointNotFoundException or IOException or ArgumentException)
        {
            _observationNotice = e is Win32Exception { NativeErrorCode: 5 }
                ? " · 送受信観測に必要な権限がありません"
                : " · この環境では送受信観測を開始できません";
            Render(true);
            AppLog.Warning("map.etw.start_failed", e);
        }
        finally
        {
            _startingObservation = false;
            _observationButton.IsEnabled = true;
        }
    }

    private void CollectTraffic(MapSnapshot snapshot)
    {
        var now = snapshot.Observed;
        if (_observer is not { } observer)
        {
            return;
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
        if (_recording is { } rule)
        {
            var until = rule.Started.AddSeconds(60);
            _recorded.AddRange(batch.Where(m => m.Time >= rule.Started && m.Time <= until && rule.Owners.Contains(m.Pid) && Matches(m, rule.Protocol, rule.Left, rule.Right))
                .Take(10_000 - _recorded.Count));
            if (_recordingStatus is not null)
            {
                _recordingStatus.Text = $"記録中：{_recorded.Count} イベント（本文なし）";
            }
            if (now >= until || _recorded.Count >= 10_000)
            {
                _recording = null;
                ShowSelection();
            }
        }
        _observationNotice = $" · 送受信観測中（受信キューの取りこぼし {observer.Dropped} 件）";
        if (observer.Completion.IsCompleted || now >= _observeUntil ||
            snapshot.Processes.TryGetValue(_anchorPid, out var p) && p.Started != _observerIdentities[_anchorPid])
        {
            StopObservation();
            if (observer.Completion.Exception is { } error)
            {
                AppLog.Warning("map.etw.read_failed", error);
                _observationNotice = " · 送受信観測が停止しました";
            }
        }
    }

    private void StopObservation()
    {
        var observer = _observer;
        _observer = null;
        observer?.Dispose();
        _observationButton.Content = "送受信を観測…";
        _observationNotice = " · 送受信の観測終了";
        _recording = null;
        _recentTraffic.Clear();
    }

    private static bool Matches(MapTraffic traffic, string protocol, IPEndPoint left, IPEndPoint right) =>
        traffic.Protocol == protocol &&
        (traffic.Source.Equals(left) && traffic.Destination.Equals(right) ||
            traffic.Source.Equals(right) && traffic.Destination.Equals(left));

    private void AddRecordingControls(MapNode left, MapNode right, MapEdge edge)
    {
        _recordingStatus = null;
        if (_recording is { } active)
        {
            if (active.Key != edge.Key)
            {
                _details.Children.Add(Label("別の通信を記録中"));
                return;
            }
            var status = Label($"記録中：{_recorded.Count} イベント（本文なし）");
            _recordingStatus = status;
            _details.Children.Add(status);
            _details.Children.Add(ActionButton("記録停止", () => { _recording = null; ShowSelection(); }));
            return;
        }
        if (_recordedKey == edge.Key)
        {
            _details.Children.Add(Label($"記録結果：{_recorded.Count} イベント"));
            var save = new Button { Content = "通信記録をCSVに保存…" };
            save.Click += async (_, _) => await SaveRecording();
            _details.Children.Add(save);
        }
        if (_observer is null || !(left.Process is { } l && _observerIdentities.ContainsKey(l.Pid) ||
            right.Process is { } r && _observerIdentities.ContainsKey(r.Pid)))
        {
            _details.Children.Add(Label("この線の記録には、対象のプロセスで「送受信を観測…」が必要です。"));
            return;
        }
        _details.Children.Add(ActionButton("この通信の記録開始（本文なし）", () =>
        {
            var a = left.Pins.First(p => p.Key == edge.LeftPin).Endpoint;
            var b = right.Pins.First(p => p.Key == edge.RightPin).Endpoint;
            _recorded.Clear();
            _recordedKey = edge.Key;
            var owners = new[] { left.Process?.Pid, right.Process?.Pid }.OfType<int>().ToHashSet();
            _recording = (edge.Protocol, a, b, edge.Key, DateTimeOffset.Now, owners);
            ShowSelection();
        }));
        _details.Children.Add(Label("上限60秒または10,000イベント。PCAPは作成しません。"));
    }

    private Button SaveRecordingButton()
    {
        var save = new Button { Content = "直近の通信記録を保存…" };
        save.Click += async (_, _) => await SaveRecording();
        return save;
    }

    private async Task SaveRecording()
    {
        if (_recording is not null || _recordedKey is null)
        {
            _status.Text = "保存できる完了済みの記録がありません。";
            return;
        }
        var records = _recorded.ToArray();
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "通信メタデータを保存",
                SuggestedFileName = "communication-events.csv",
                DefaultExtension = "csv",
                FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }]
            });
            if (file is null)
            {
                return;
            }
            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek)
            {
                stream.SetLength(0);
            }
            await using var writer = new StreamWriter(stream, new UTF8Encoding(true));
            await writer.WriteLineAsync("UTC,PID,Protocol,Source,Destination,Event,Bytes");
            foreach (var item in records)
            {
                await writer.WriteLineAsync(FormattableString.Invariant($"{item.Time.UtcDateTime:O},{item.Pid},{item.Protocol},{item.Source},{item.Destination},{(item.Send ? "Send" : "Receive")},{item.Bytes}"));
            }
            _status.Text = $"通信記録 {records.Length} イベントを保存しました。";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _status.Text = "通信記録を保存できません。";
            AppLog.Warning("map.recording.save_failed", e);
        }
    }
}
