namespace ShareFileWatch;

internal sealed partial class MapPacketReplayView
{
    private const string SearchPane = "Search";
    private readonly MapReplaySearchPanel _find;
    private CancellationTokenSource? _findWork;
    private MapReplaySearchCriteria _findQuery = MapReplaySearchCriteria.Empty;
    private int[] _hits = [];
    private bool _findReady;
    private MapReplayRow[] _listed = [];
    private int[]? _listToReplay;

    internal void OpenSearch(Action saveLayout)
    {
        if (!HasRecording || _closed)
        {
            return;
        }
        PaneDock.ShowAndActivate(SearchPane);
        saveLayout();
        _find.FocusQuery();
    }

    private void OnReplayPaneClosed(string pane)
    {
        // タブの切り替え・移動は閉じる操作ではないため、検索状態を維持する。
        if (pane == SearchPane)
        {
            ResetSearch();
            UpdateSearchProjection();
        }
    }

    private void SubmitSearch(MapReplaySearchCriteria query)
    {
        if (_findReady && query != MapReplaySearchCriteria.Empty && query == _findQuery)
        {
            JumpToHit(1);
            return;
        }
        _findQuery = query;
        _ = RefreshSearchAsync(jump: true);
    }

    /// @brief 新しい記録の検索条件は空欄から始め、前の一致を引き継がない。
    private void ResetSearch()
    {
        _findWork?.Cancel();
        _findQuery = MapReplaySearchCriteria.Empty;
        _findReady = false;
        _hits = [];
        _find.Reset();
    }

    /// @brief EXE・セット・採取元で確定した対象内だけをバックグラウンドで検索する。
    private async Task RefreshSearchAsync(bool jump)
    {
        _findWork?.Cancel();
        _findReady = false;
        _hits = [];
        UpdateSearchProjection();
        var query = _findQuery;
        if (query == MapReplaySearchCriteria.Empty || _closed)
        {
            UpdateSearchStatus();
            return;
        }

        _find.SetStatus("検索中…");
        using var cancellation = new CancellationTokenSource();
        _findWork = cancellation;
        var rows = _filtered;
        var catalog = _messageCatalog;
        try
        {
            var hits = await Task.Run(() => MapReplaySearchQuery.Find(rows, query, catalog, cancellation.Token),
                cancellation.Token);
            // 別の記録・条件へ移った後、前の検索結果が完了しても反映しない。
            if (_closed || cancellation.IsCancellationRequested || !ReferenceEquals(rows, _filtered))
            {
                return;
            }
            _hits = hits;
            _findReady = true;
            UpdateSearchProjection();
            if (jump && hits.Length > 0 && Array.BinarySearch(hits, _index) < 0)
            {
                JumpToHit(1);
            }
            UpdateSearchStatus();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // 検索条件の変更または再生画面の終了。
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or OverflowException)
        {
            if (!_closed && !cancellation.IsCancellationRequested)
            {
                _find.SetStatus("記録の検索に失敗しました。");
                AppLog.Warning("map.replay.search_failed", error);
            }
        }
        finally
        {
            if (ReferenceEquals(_findWork, cancellation))
            {
                _findWork = null;
            }
        }
    }

    private void UpdateSearchProjection()
    {
        ApplyPacketList();
        _transport.ShowMatches(_scoped.Length, _hits, _rangeStart);
    }

    /// @brief 検索の表示条件と再生対象の条件を共通の一覧更新へ渡す。検索で時系列を間引かない。
    private void ApplyPacketList()
    {
        int[]? map = _findReady && _find.FilterList ? _hits : null;
        if (ReferenceEquals(map, _listToReplay) && (map is not null || ReferenceEquals(_listed, _filtered)))
        {
            return;
        }
        var rows = map is null ? _filtered : map.Select(index => _filtered[index]).ToArray();
        _listed = rows;
        _listToReplay = map;
        _refresh = true;
        try
        {
            _packets.ItemsSource = rows;
            UpdateListSelection(scroll: true);
        }
        finally
        {
            _refresh = false;
        }
    }

    private int ReplayIndexForRow(int index) => _listToReplay is null ? index : _listToReplay[index];

    private void UpdateListSelection(bool scroll)
    {
        int visibleIndex = _listToReplay is null ? _index : Array.BinarySearch(_listToReplay, _index);
        _packets.SelectedIndex = Math.Max(-1, visibleIndex);
        if (visibleIndex >= 0 && scroll)
        {
            _packets.ScrollIntoView(visibleIndex);
        }
    }

    private void JumpToHit(int direction) => JumpToSearchPosition(MapReplaySearchQuery.Adjacent(_hits, _index, direction));

    private void JumpToSearchPosition(int index)
    {
        if (index >= 0)
        {
            StopPlayback();
            Seek(index);
        }
    }

    private void UpdateSearchStatus()
    {
        if (!_findReady)
        {
            if (_findQuery == MapReplaySearchCriteria.Empty)
            {
                _find.SetStatus("検索条件を入力してください。");
            }
            return;
        }

        int ordinal = Array.BinarySearch(_hits, _index);
        string status = _hits.Length == 0 ? "一致するパケットはありません。" :
            ordinal >= 0 ? $"一致 {ordinal + 1:N0} / {_hits.Length:N0} 件" : $"一致 {_hits.Length:N0} 件";
        string? time = ordinal >= 0 ? Stamp(_filtered[_index].Packet) : null;
        _find.SetStatus(status, _hits.Length > 0, time);
    }
}
