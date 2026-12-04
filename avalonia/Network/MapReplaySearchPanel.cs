using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace ShareFileWatch;

/// @brief 同じ検索入力を上部ボタンと Ctrl+F で開くドックパネル。
internal sealed class MapReplaySearchPanel
{
    private readonly TextBox _query = new() { PlaceholderText = "例：設備状態レポート、192.0.2.1", MaxLength = 256 };
    private const string FilterLabel = "一致したパケットだけを一覧に表示";
    private readonly CheckBox _filter = new() { Content = new TextBlock { Text = FilterLabel, TextWrapping = TextWrapping.Wrap } };
    private readonly TextBlock _status = new() { Text = "検索語を入力してください。", TextWrapping = TextWrapping.Wrap };
    private readonly SelectableTextBlock _hitTime = new() { Classes = { "map-muted" } };
    private readonly Button _previous = new() { Content = "↑ 前の一致", IsEnabled = false };
    private readonly Button _next = new() { Content = "↓ 次の一致", IsEnabled = false };

    private bool _focusPending;

    internal Control Control { get; }
    internal bool FilterList => _filter.IsChecked == true;

    internal MapReplaySearchPanel(Action<string> search, Action reproject, Action<int> navigate)
    {
        var submit = new Button { Content = "検索", Classes = { "map-accent" } };
        var clear = new Button { Content = "クリア" };
        AutomationProperties.SetAutomationId(_query, "MapReplayFindQuery");
        AutomationProperties.SetName(_query, "パケットの検索語");
        AutomationProperties.SetAutomationId(submit, "MapReplayFindSubmit");
        AutomationProperties.SetAutomationId(clear, "MapReplayFindClear");
        AutomationProperties.SetAutomationId(_filter, "MapReplayFindOnly");
        AutomationProperties.SetName(_filter, FilterLabel);
        _query.Loaded += (_, _) => ScheduleFocus();
        AutomationProperties.SetAutomationId(_status, "MapReplayFindStatus");
        AutomationProperties.SetAutomationId(_previous, "MapReplayFindPrevious");
        AutomationProperties.SetAutomationId(_next, "MapReplayFindNext");
        submit.Click += (_, _) => search(_query.Text?.Trim() ?? "");
        clear.Click += (_, _) => { _query.Text = ""; search(""); _query.Focus(); };
        _filter.IsCheckedChanged += (_, _) => reproject();
        _previous.Click += (_, _) => navigate(-1);
        _next.Click += (_, _) => navigate(1);
        _query.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter && args.KeyModifiers == KeyModifiers.None)
            {
                search(_query.Text?.Trim() ?? "");
                args.Handled = true;
            }
        };

        var host = new StackPanel
        {
            Margin = new Thickness(10, 8), Spacing = 8,
            Children =
            {
                new TextBlock { Text = "メッセージ名・デコード値・IP／ポート・EXE名を部分一致で検索します。",
                    Classes = { "map-muted" }, TextWrapping = TextWrapping.Wrap },
                _query,
                new WrapPanel { ItemSpacing = 6, LineSpacing = 4, Children = { submit, clear } },
                _filter,
                _status,
                _hitTime,
                new WrapPanel { ItemSpacing = 6, LineSpacing = 4, Children = { _previous, _next } }
            }
        };
        Control = CommunicationMapWindow.Card(new ScrollViewer { Content = host });
    }

    internal void FocusQuery()
    {
        _focusPending = true;
        ScheduleFocus();
    }

    private void ScheduleFocus()
    {
        if (!_focusPending || !_query.IsLoaded)
        {
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            // Dock のタブ自身のフォーカス処理が完了してから検索欄へ送る。
            if (_focusPending && _query.IsEffectivelyVisible && _query.Focus())
            {
                _focusPending = false;
                _query.SelectAll();
            }
        }, DispatcherPriority.Background);
    }

    internal void Reset()
    {
        _query.Text = "";
        SetStatus("検索語を入力してください。");
    }

    internal void SetStatus(string text, bool hasHits = false, string? hitTime = null)
    {
        _status.Text = text;
        _hitTime.Text = hitTime;
        _hitTime.IsVisible = hitTime is not null;
        _previous.IsEnabled = _next.IsEnabled = hasHits;
    }
}
