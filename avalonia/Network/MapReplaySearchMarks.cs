using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;

namespace ShareFileWatch;

/// @brief シークと同じパケット順で、一致した箇所を小さな縦線で示す。
internal sealed class MapReplaySearchMarks : Control
{
    private const double Inset = MapReplayRangeBar.Inset;
    private static readonly IBrush DarkMark = Brush.Parse("#FFC95E");
    private static readonly IBrush LightMark = Brush.Parse("#9A5600");
    private readonly Action<int> _jump;
    private int[] _positions = [];
    private int _last;
    private int _offset;

    internal MapReplaySearchMarks(Action<int> jump)
    {
        _jump = jump;
        Height = 6;
        IsHitTestVisible = false;
        AutomationProperties.SetAutomationId(this, "MapReplaySearchMarks");
        ToolTip.SetTip(this, "黄色の印をクリックして一致パケットへ移動");
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    internal void Show(int count, int[] positions, int offset)
    {
        _last = Math.Max(0, count - 1);
        _positions = positions;
        _offset = offset;
        IsHitTestVisible = positions.Length > 0;
        InvalidateVisual();
    }

    private double TrackWidth => Math.Max(0, Bounds.Width - 2 * Inset);

    private double Pixel(int index) => Inset + (_last == 0 ? 0 : TrackWidth * (index + _offset) / _last);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_positions.Length == 0)
        {
            return;
        }

        var brush = ActualThemeVariant == ThemeVariant.Dark ? DarkMark : LightMark;
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        double previous = double.NegativeInfinity;
        foreach (int position in _positions)
        {
            double x = Math.Round(Pixel(position));
            // 密な一致は画面上で同じ線として描き、パケット数分の描画命令を出さない。
            if (x - previous >= 2)
            {
                context.FillRectangle(brush, new Rect(x - 1, 0, 3, 6));
                previous = x;
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_positions.Length == 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        double x = e.GetPosition(this).X;
        double estimated = TrackWidth <= 0 ? 0 : Math.Clamp((x - Inset) / TrackWidth, 0, 1) * _last;
        int at = Array.BinarySearch(_positions, (int)Math.Ceiling(estimated - _offset));
        if (at < 0)
        {
            at = ~at;
        }
        int after = _positions[Math.Min(at, _positions.Length - 1)];
        int before = _positions[Math.Max(0, at - 1)];
        int best = Math.Abs(x - Pixel(before)) <= Math.Abs(x - Pixel(after)) ? before : after;
        if (Math.Abs(x - Pixel(best)) <= 12)
        {
            _jump(best);
            e.Handled = true;
        }
    }
}
