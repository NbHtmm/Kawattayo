using System.Globalization;
using System.Net;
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
    private readonly TextBox _query = new() { PlaceholderText = "例：192.0.2.1", MaxLength = 64 };
    private readonly TextBox _port = new() { PlaceholderText = "例：443", MaxLength = 5 };
    private readonly TextBox _data = new() { PlaceholderText = "本文の UTF-8 文字列／デコード値", MaxLength = 256 };
    private readonly TextBox _message = new() { PlaceholderText = "メッセージ名の一部", MaxLength = 256 };
    private readonly ComboBox _protocol = new()
    {
        ItemsSource = new[] { "指定なし", "TCP", "UDP" }, SelectedIndex = 0,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private const string FilterLabel = "一致したパケットだけを一覧に表示";
    private readonly CheckBox _filter = new() { Content = new TextBlock { Text = FilterLabel, TextWrapping = TextWrapping.Wrap } };
    private readonly TextBlock _status = new() { Text = "検索条件を入力してください。", TextWrapping = TextWrapping.Wrap };
    private readonly SelectableTextBlock _hitTime = new() { Classes = { "map-muted" } };
    private readonly Button _previous = new() { Content = "↑ 前の一致", IsEnabled = false };
    private readonly Button _next = new() { Content = "↓ 次の一致", IsEnabled = false };

    private bool _focusPending;

    internal Control Control { get; }
    internal bool FilterList => _filter.IsChecked == true;

    internal MapReplaySearchPanel(Action<MapReplaySearchCriteria> search, Action reproject, Action<int> navigate)
    {
        var submit = new Button { Content = "検索", Classes = { "map-accent" } };
        var clear = new Button { Content = "クリア" };
        AutomationProperties.SetAutomationId(_query, "MapReplayFindQuery");
        AutomationProperties.SetName(_query, "IP アドレス");
        AutomationProperties.SetAutomationId(_port, "MapReplayFindPort");
        AutomationProperties.SetAutomationId(_data, "MapReplayFindData");
        AutomationProperties.SetAutomationId(_message, "MapReplayFindMessage");
        AutomationProperties.SetAutomationId(_protocol, "MapReplayFindProtocol");
        AutomationProperties.SetAutomationId(submit, "MapReplayFindSubmit");
        AutomationProperties.SetAutomationId(clear, "MapReplayFindClear");
        AutomationProperties.SetAutomationId(_filter, "MapReplayFindOnly");
        AutomationProperties.SetName(_filter, FilterLabel);
        _query.Loaded += (_, _) => ScheduleFocus();
        AutomationProperties.SetAutomationId(_status, "MapReplayFindStatus");
        AutomationProperties.SetAutomationId(_previous, "MapReplayFindPrevious");
        AutomationProperties.SetAutomationId(_next, "MapReplayFindNext");
        submit.Click += (_, _) => Submit(search);
        clear.Click += (_, _) => { Reset(); search(MapReplaySearchCriteria.Empty); _query.Focus(); };
        _filter.IsCheckedChanged += (_, _) => reproject();
        _previous.Click += (_, _) => navigate(-1);
        _next.Click += (_, _) => navigate(1);
        foreach (var input in new[] { _query, _port, _data, _message })
        {
            input.KeyDown += (_, args) =>
            {
                // テキスト入力からも同じ条件で検索する。
                if (args.Key == Key.Enter && args.KeyModifiers == KeyModifiers.None)
                {
                    Submit(search);
                    args.Handled = true;
                }
            };
        }

        var host = new StackPanel
        {
            Margin = new Thickness(10, 8), Spacing = 8,
            Children =
            {
                new TextBlock { Text = "入力した条件すべてに一致するパケットを検索します。IPとポートは送信元か宛先の同じ側で照合します。",
                    Classes = { "map-muted" }, TextWrapping = TextWrapping.Wrap },
                Field("IP アドレス", _query),
                Field("ポート", _port),
                Field("プロトコル", _protocol),
                Field("データ部", _data),
                Field("メッセージ名", _message),
                new WrapPanel { ItemSpacing = 6, LineSpacing = 4, Children = { submit, clear } },
                _filter,
                _status,
                _hitTime,
                new WrapPanel { ItemSpacing = 6, LineSpacing = 4, Children = { _previous, _next } }
            }
        };
        Control = CommunicationMapWindow.Card(new ScrollViewer { Content = host });
    }

    private static Control Field(string label, Control input)
    {
        AutomationProperties.SetName(input, label);
        var caption = new TextBlock { Text = label, Width = 84, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(caption, PanelDock.Left);
        return new DockPanel { Children = { caption, input } };
    }

    /// @brief 入力を検証し、不正値で確定済みの検索を上書きしない。
    private void Submit(Action<MapReplaySearchCriteria> search)
    {
        string ipText = _query.Text?.Trim() ?? "";
        string portText = _port.Text?.Trim() ?? "";
        IPAddress? address = null;
        int port = 0;
        // 部分一致にせず、IPv4／IPv6 のアドレスを比較する。
        if (ipText.Length > 0 && !IPAddress.TryParse(ipText, out address))
        {
            SetStatus("IP アドレスを IPv4 または IPv6 の形式で入力してください。");
            _query.Focus();
            return;
        }
        // 文字列比較では 443 と 1443 が混ざるため、番号に変換する。
        if (portText.Length > 0 && (!int.TryParse(portText, NumberStyles.None,
            CultureInfo.InvariantCulture, out port) || port > 65535))
        {
            SetStatus("ポートは 0～65535 の整数を入力してください。");
            _port.Focus();
            return;
        }
        search(new(address, portText.Length > 0 ? port : null,
            _protocol.SelectedIndex > 0 ? (string)_protocol.SelectedItem! : "",
            _data.Text?.Trim() ?? "", _message.Text?.Trim() ?? ""));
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
        _query.Text = _port.Text = _data.Text = _message.Text = "";
        _protocol.SelectedIndex = 0;
        SetStatus("検索条件を入力してください。");
    }

    internal void SetStatus(string text, bool hasHits = false, string? hitTime = null)
    {
        _status.Text = text;
        _hitTime.Text = hitTime;
        _hitTime.IsVisible = hitTime is not null;
        _previous.IsEnabled = _next.IsEnabled = hasHits;
    }
}
