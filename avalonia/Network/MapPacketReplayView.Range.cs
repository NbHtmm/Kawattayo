namespace ShareFileWatch;

internal sealed partial class MapPacketReplayView
{
    private MapReplayRow[] _scoped = [];
    private int _rangeStart;
    private int _rangeEnd;

    /// @brief レールは範囲指定前の目盛り、再生・図・一覧は範囲内の添字を用いる。
    private void QueueSeekInRange(int position)
    {
        QueueSeek(Math.Clamp(position, _rangeStart, _rangeEnd) - _rangeStart);
    }

    private void ApplyRange(int start, int end)
    {
        if (_recording is not { } recording || _scoped.Length == 0)
        {
            return;
        }

        StopPlayback();
        int position = _rangeStart + Math.Max(0, _index);
        _index = -1;
        SetRange(start, end);
        Seek(Math.Clamp(position, start, end) - start);
        _ = RefreshSearchAsync(jump: false);
        UpdateRangeStatus(recording);
    }

    private void SetRange(int start, int end)
    {
        _rangeStart = start;
        _rangeEnd = end;
        // 範囲を戻したときは EXE・セット・採取元の絞り込み結果をそのまま使う。
        _filtered = _scoped.Length == 0 || (start == 0 && end == _scoped.Length - 1)
            ? _scoped : _scoped[start..(end + 1)];
        _topology = new MapReplayTopology(_filtered);
        // 前の範囲の行番号を、新しい一覧・詳細と一緒に描画しない。
        _findReady = false;
        _hits = [];
        _transport.ShowRange(_scoped.Length, start, end);
        UpdateSearchProjection();
    }
}
