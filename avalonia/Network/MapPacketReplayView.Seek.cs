using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class MapPacketReplayView
{
    private readonly Slider _seekBar = new()
    {
        Minimum = 0, Maximum = 0, SmallChange = 1, LargeChange = 10,
        IsSnapToTickEnabled = true, TickFrequency = 1, IsEnabled = false
    };
    private readonly DispatcherTimer _seekUpdates = new() { Interval = TimeSpan.FromMilliseconds(25) };
    private int? _queuedSeek;
    private bool _synchronizingSeek;
    private readonly SelectableTextBlock _packetDirection = new()
    {
        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 0, 2), IsVisible = false
    };

    /// @brief 一覧の上に、描画と同期するパケット単位のシークバーを置く。
    private Control BuildSeekBar()
    {
        AutomationProperties.SetAutomationId(_seekBar, "MapReplaySeek");
        AutomationProperties.SetName(_seekBar, "再生位置");
        AutomationProperties.SetAutomationId(_packetDirection, "MapReplayDirection");
        _seekBar.ValueChanged += (_, args) => QueueSeek((int)Math.Round(args.NewValue));
        _seekUpdates.Tick += (_, _) => ApplyQueuedSeek();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(8, 1) };
        grid.Children.Add(new TextBlock { Text = "再生位置", VerticalAlignment = VerticalAlignment.Center });
        _seekBar.Margin = new Thickness(10, 0);
        Grid.SetColumn(_seekBar, 1);
        grid.Children.Add(_seekBar);
        _current.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_current, 2);
        grid.Children.Add(_current);
        return CaptionRow(grid);
    }

    /// @brief ドラッグ中は25msごとに最新位置を描画し、一つ一つの中間座標で通信図を作らない。
    private void QueueSeek(int index)
    {
        // コマ送りや自動再生からのシークバー同期は、新しいユーザー操作として扱わない。
        if (_synchronizingSeek || _closed)
        {
            return;
        }
        StopPlayback();
        _queuedSeek = index;
        _seekUpdates.Start();
    }

    /// @brief ドラッグを離すまで待たず、たまった入力の最後を反映する。
    private void ApplyQueuedSeek()
    {
        int? target = _queuedSeek;
        CancelQueuedSeek();
        // 同じパケットに吸着する小さなマウス移動で再描画しない。
        if (target is int index && index != _index)
        {
            Seek(index);
        }
    }

    /// @brief パケット一覧の切替・再生の終了に古いドラッグ位置を持ち込まない。
    private void CancelQueuedSeek()
    {
        _seekUpdates.Stop();
        _queuedSeek = null;
    }

    /// @brief ボタン・一覧・自動再生で動いた位置をシークバーにも反映する。
    private void SyncSeekBar()
    {
        _synchronizingSeek = true;
        try
        {
            _seekBar.Maximum = Math.Max(0, _filtered.Length - 1);
            _seekBar.Value = Math.Max(0, _index);
            _seekBar.IsEnabled = _filtered.Length > 1;
        }
        finally
        {
            _synchronizingSeek = false;
        }
    }

    /// @brief 方式と実際の送受信方向を、デコード以外のタブでも確認できるようにする。
    private void ShowDirection(MapReplayPacket? packet)
    {
        _packetDirection.IsVisible = packet is not null;
        // 未選択では前の通信の宛先を残さない。
        if (packet is null)
        {
            _packetDirection.Text = "";
            return;
        }
        _packetDirection.Text = $"{packet.Protocol}  {packet.Source?.ToString() ?? "不明"} → {packet.Destination?.ToString() ?? "不明"}";
    }
}
