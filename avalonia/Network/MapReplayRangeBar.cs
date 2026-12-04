using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;

namespace ShareFileWatch;

/// @brief シークレールの背面に範囲を描く。重なった現在位置は前面の Slider が操作する。
internal sealed class MapReplayRangeBar : Control
{
    internal const double Inset = 10;
    private const double HandleRadius = 14;
    private static readonly IBrush DarkAccent = Brush.Parse("#77CEE9");
    private static readonly IBrush LightAccent = Brush.Parse("#227491");
    private readonly Action<int, int> _commit;
    private int _maximum;
    private int _start, _end;
    private int _draftStart, _draftEnd;
    private bool _startHandle = true;
    private IPointer? _drag;
    private double _grabOffset;

    internal MapReplayRangeBar(Action<int, int> commit)
    {
        _commit = commit;
        Height = 28;
        Focusable = true;
        IsEnabled = false;
        AutomationProperties.SetAutomationId(this, "MapReplayRange");
        AutomationProperties.SetName(this, "表示範囲");
        ToolTip.SetTip(this, "表示範囲：両端をドラッグ。キーボードは ←／→ で移動、Space で端を切替、Home で全範囲。");
        var reset = new MenuItem { Header = "全範囲に戻す" };
        reset.Click += (_, _) => ResetRange();
        ResetMenu = new ContextMenu { Items = { reset } };
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        GotFocus += (_, _) => InvalidateVisual();
        LostFocus += (_, _) => InvalidateVisual();
    }

    internal ContextMenu ResetMenu { get; }

    internal void Show(int count, int start, int end)
    {
        // 採取元などが変わったら、前の目盛りで始まった操作を引き継がない。
        if (_drag is { } drag)
        {
            _drag = null;
            drag.Capture(null);
        }
        _maximum = Math.Max(0, count - 1);
        _start = _draftStart = start;
        _end = _draftEnd = end;
        IsEnabled = count > 1;
        InvalidateVisual();
    }

    private double TrackWidth => Math.Max(0, Bounds.Width - 2 * Inset);
    private double Pixel(int index) => Inset + (_maximum == 0 ? 0 : TrackWidth * index / _maximum);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double center = Bounds.Height / 2;
        // パケットが一つ以下なら範囲を選べない。
        if (!IsEnabled)
        {
            return;
        }

        IBrush accent = ActualThemeVariant == ThemeVariant.Dark ? DarkAccent : LightAccent;
        double start = Pixel(_draftStart);
        double end = Pixel(_draftEnd);
        // 本来のシークレールを隠さないよう、範囲はその両脇と端の括弧で示す。
        context.FillRectangle(accent, new Rect(start, center + 8, end - start, 2));
        DrawHandle(context, accent, start, center, startHandle: true);
        DrawHandle(context, accent, end, center, startHandle: false);
        // キーボード操作がどちらの端に作用するかを示す。
        if (IsFocused)
        {
            double focused = _startHandle ? start : end;
            context.FillRectangle(accent, new Rect(Math.Max(0, focused - 5), center + 12, 10, 1));
        }
    }

    /// @brief 端の近くだけをつかむ。それ以外のクリックはシークに任せる。
    internal void TryBeginDrag(PointerPressedEventArgs e)
    {
        // ドラッグを開始したポインターだけで、一度につき一方の端を動かす。
        if (_drag is not null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _maximum == 0)
        {
            return;
        }
        double x = e.GetPosition(this).X;
        double first = Pixel(_draftStart);
        double last = Pixel(_draftEnd);
        if (Math.Min(Math.Abs(x - first), Math.Abs(x - last)) > HandleRadius)
        {
            return;
        }
        // 同じ位置まで絞ったときも、左右からそれぞれの端を広げられる。
        _startHandle = first == last ? x < first : Math.Abs(x - first) < Math.Abs(x - last);
        Focus();
        _drag = e.Pointer;
        _grabOffset = x - (_startHandle ? first : last);
        e.Pointer.Capture(this);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer == _drag)
        {
            Preview(e.GetPosition(this).X);
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer != _drag || e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }
        Preview(e.GetPosition(this).X);
        _drag = null;
        e.Pointer.Capture(null);
        Commit();
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        // フォーカス移動等で操作が中断されたら、表示中の確定範囲へ戻す。
        if (e.Pointer == _drag)
        {
            _drag = null;
            _draftStart = _start;
            _draftEnd = _end;
            InvalidateVisual();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_drag is not null || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Space:
                _startHandle = !_startHandle;
                InvalidateVisual();
                break;
            case Key.Left:
            case Key.Right:
                int current = _startHandle ? _draftStart : _draftEnd;
                SetDraft(current + (e.Key == Key.Left ? -1 : 1));
                Commit();
                break;
            case Key.Home:
                ResetRange();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private static void DrawHandle(DrawingContext context, IBrush brush, double x, double center, bool startHandle)
    {
        double cap = startHandle ? x : x - 8;
        context.FillRectangle(brush, new Rect(x - 1, center - 11, 2, 22));
        context.FillRectangle(brush, new Rect(cap, center - 11, 8, 2));
        context.FillRectangle(brush, new Rect(cap, center + 9, 8, 2));
    }

    private void ResetRange()
    {
        _draftStart = 0;
        _draftEnd = _maximum;
        Commit();
    }

    private void Preview(double x)
    {
        int index = TrackWidth > 0 ? (int)Math.Round(Math.Clamp((x - _grabOffset - Inset) / TrackWidth, 0, 1) * _maximum) : 0;
        SetDraft(index);
    }

    private void SetDraft(int index)
    {
        // 端を逆転させず、一件だけを表示する範囲も許可する。
        if (_startHandle)
        {
            _draftStart = Math.Clamp(index, 0, _draftEnd);
        }
        else
        {
            _draftEnd = Math.Clamp(index, _draftStart, _maximum);
        }
        InvalidateVisual();
    }

    private void Commit()
    {
        // ドラッグ中は範囲の表示だけを描き、図と一覧の再構築は確定時だけ行う。
        if (_start != _draftStart || _end != _draftEnd)
        {
            _commit(_draftStart, _draftEnd);
        }
    }
}
