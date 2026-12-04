using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class MapPacketReplayView
{
    private readonly DispatcherTimer _seekUpdates = new() { Interval = TimeSpan.FromMilliseconds(25) };
    private int? _queuedSeek;
    private readonly SelectableTextBlock _packetDirection = new()
    {
        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 0, 2), IsVisible = false
    };

    /// @brief ドラッグ中は25msごとに最新位置を描画し、一つ一つの中間座標で通信図を作らない。
    private void QueueSeek(int index)
    {
        // 終了後に残った入力は反映しない。
        if (_closed)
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
