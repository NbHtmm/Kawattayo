using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Layout;
using Avalonia.Media;

namespace ShareFileWatch;

/// @brief ドックの表示状態に依存しない再生操作。再生時刻や描画は呼び出し側が管理する。
internal sealed class MapReplayTransport
{
    private static readonly Geometry PlayGlyph = Geometry.Parse("M3,1 L15,8 3,15 Z");
    private static readonly Geometry PauseGlyph = Geometry.Parse("M2,1 H6 V15 H2 Z M10,1 H14 V15 H10 Z");
    private static readonly Geometry PreviousGlyph = Geometry.Parse("M1,1 H3 V15 H1 Z M15,1 L4,8 15,15 Z");
    private static readonly Geometry NextGlyph = Geometry.Parse("M15,1 H13 V15 H15 Z M1,1 L12,8 1,15 Z");

    private readonly Button _previous = CreateButton("MapReplayPrevious", "前のパケット", PreviousGlyph);
    private readonly Button _next = CreateButton("MapReplayNext", "次のパケット", NextGlyph);
    private readonly Button _play = CreateButton("MapReplayPlay", "再生", PlayGlyph);
    private readonly TextBlock _position = new()
    {
        Text = "未選択", MinWidth = 60, FontFamily = new FontFamily("Consolas, Yu Gothic UI"),
        VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, Classes = { "map-muted" }
    };
    private readonly Slider _seek = new()
    {
        MinWidth = 80, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch,
        Height = 28, MinHeight = 0,
        Minimum = 0, Maximum = 0, SmallChange = 1, LargeChange = 10,
        IsSnapToTickEnabled = true, TickFrequency = 1, IsEnabled = false
    };
    private readonly MapReplaySearchMarks _marks;
    private readonly MapReplayRangeBar _range;
    private int _rangeStart, _rangeEnd;
    private bool _synchronizing;
    private bool _playing;
    private int _visibleCount;

    internal Control Control { get; }

    internal MapReplayTransport(Action togglePlayback, Action<int> step, Action<int> seek,
        Action<int, int> setRange, Action<int> jumpToMatch)
    {
        _play.Classes.Add("map-accent");
        _play.Click += (_, _) => togglePlayback();
        _previous.Click += (_, _) => step(-1);
        _next.Click += (_, _) => step(1);
        AutomationProperties.SetAutomationId(_seek, "MapReplaySeek");
        AutomationProperties.SetName(_seek, "再生位置");
        ToolTip.SetTip(_seek, "丸いつまみ：再生位置（←／→で1パケット移動）　両端の縦つまみ：表示範囲");
        AutomationProperties.SetAutomationId(_position, "MapReplayCurrent");
        _seek.ValueChanged += (_, args) =>
        {
            // ボタン・一覧・タイマーからの同期を、新しい操作として扱わない。
            if (!_synchronizing)
            {
                int requested = (int)Math.Round(args.NewValue);
                int position = Math.Clamp(requested, _rangeStart, _rangeEnd);
                // 現在位置を範囲外まで操作しても、つまみを範囲外に残さない。
                if (position != requested)
                {
                    _synchronizing = true;
                    _seek.Value = position;
                    _synchronizing = false;
                }
                seek(position);
            }
        };
        _marks = new MapReplaySearchMarks(jumpToMatch);
        _range = new MapReplayRangeBar(setRange);
        ConfigureSeekAppearance();
        _seek.ValueChanged += (_, _) => _range.ShowCurrent((int)Math.Round(_seek.Value));
        var rail = new Grid { Background = Brushes.Transparent, ClipToBounds = true,
            ContextMenu = _range.ResetMenu, Children = { _range, _seek } };
        rail.AddHandler(InputElement.PointerPressedEvent, OnRailPressed, RoutingStrategies.Tunnel);
        var timeline = new StackPanel { Children = { rail, _marks }, Margin = new Thickness(8, 0) };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
            Children = { _previous, _play, _next }
        };
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(timeline, 1);
        Grid.SetColumn(_position, 2);
        bar.Children.Add(buttons);
        bar.Children.Add(timeline);
        bar.Children.Add(_position);
        Control = bar;
        AutomationProperties.SetAutomationId(Control, "MapReplayTransport");
    }

    /// @brief Fluent のつまみ・ネイティブ操作を残し、背景のレールだけを3色の描画に任せる。
    private void ConfigureSeekAppearance()
    {
        _seek.Resources["SliderPreContentMargin"] = new GridLength(4);
        _seek.Resources["SliderPostContentMargin"] = new GridLength(4);
        _seek.Resources["SliderHorizontalHeight"] = 28d;
        _seek.TemplateApplied += (_, args) =>
        {
            // 通常・ホバー・押下のどの状態でも、Fluent の二色レールを上から塗らない。
            foreach (string part in new[] { "PART_DecreaseButton", "PART_IncreaseButton" })
            {
                if (args.NameScope.Find<RepeatButton>(part) is { } button)
                {
                    button.Background = Brushes.Transparent;
                }
            }
        };
    }

    /// @brief Slider のつまみが前面。範囲の端が重なっても現在位置を先に操作する。
    private void OnRailPressed(object? sender, PointerPressedEventArgs e)
    {
        var thumb = _seek.GetVisualDescendants().OfType<Thumb>().FirstOrDefault();
        // 有効な現在位置のつまみを押した場合は、ネイティブの Slider に渡す。
        if (_seek.IsEnabled && thumb is not null &&
            new Rect(thumb.Bounds.Size).Contains(e.GetPosition(thumb)))
        {
            return;
        }
        _range.TryBeginDrag(e);
    }

    /// @brief 対象パケット数と現在位置に合わせて、位置表示と操作の可否を同期する。
    internal void ShowPosition(int index, int count, int start, int end)
    {
        _synchronizing = true;
        try
        {
            _seek.Maximum = Math.Max(0, count - 1);
            _seek.Value = start + Math.Max(0, index);
            _seek.IsEnabled = end > start;
        }
        finally
        {
            _synchronizing = false;
        }

        // 桁数が変わっても横のコマンドやツールバーの折り返しを動かさない。
        if (_visibleCount != count)
        {
            _visibleCount = count;
            var widthSample = new FormattedText($"{count:N0} / {count:N0}", CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface(_position.FontFamily), _position.FontSize, Brushes.Transparent);
            _position.MinWidth = Math.Max(60, Math.Ceiling(widthSample.Width));
        }
        _range.ShowCurrent(index < 0 ? -1 : start + index);
        _position.Text = index < 0 ? "未選択" : $"{start + index + 1:N0} / {count:N0}";
        _previous.IsEnabled = index > 0;
        _next.IsEnabled = index >= 0 && start + index < end;
        _play.IsEnabled = end > start;
    }

    internal void ShowRange(int count, int start, int end)
    {
        _rangeStart = start;
        _rangeEnd = end;
        _range.Show(count, start, end);
        ToolTip.SetTip(_position, count == 0 ? "再生対象なし" : $"表示範囲：{start + 1:N0} ～ {end + 1:N0}");
    }

    internal void ShowMatches(int count, int[] positions, int offset) => _marks.Show(count, positions, offset);

    /// @brief 同じボタンにフォーカスを残したまま、図形・ツールチップ・読み上げ名を切り替える。
    internal void ShowPlaying(bool playing)
    {
        if (_playing == playing)
        {
            return;
        }

        _playing = playing;
        ((PathIcon)_play.Content!).Data = playing ? PauseGlyph : PlayGlyph;
        SetButtonLabel(_play, playing ? "一時停止" : "再生");
    }

    private static Button CreateButton(string id, string label, Geometry glyph)
    {
        var button = new Button
        {
            MinWidth = 34, MinHeight = 30, Padding = new Thickness(7, 4),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = new PathIcon { Data = glyph, Width = 15, Height = 15, IsHitTestVisible = false },
            IsEnabled = false
        };
        AutomationProperties.SetAutomationId(button, id);
        SetButtonLabel(button, label);
        return button;
    }

    private static void SetButtonLabel(Button button, string label)
    {
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
    }
}
