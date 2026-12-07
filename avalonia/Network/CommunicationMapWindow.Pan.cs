using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private const double PanThreshold = 4;
    private MapPan? _mapPan;
    private bool _panSuppressesMenu;

    /// @brief 右ドラッグ中のポインターと、押した時点の表示位置。
    private sealed record MapPan(IPointer Pointer, Point Start, Vector Offset)
    {
        internal bool Moved { get; set; }
    }

    /// @brief 図の背景を右ボタンでドラッグして、表示位置を動かせるようにする。箱・線・ピンの右クリックメニューは変えない。
    private void InstallMapPan(ScrollViewer view)
    {
        // 図より外側の余白でも押せるように、表示領域の全体をポインターの対象にする。
        view.Background ??= Brushes.Transparent;
        view.AddHandler(PointerPressedEvent, (_, e) => StartMapPan(view, e));
        view.AddHandler(PointerMovedEvent, (_, e) => UpdateMapPan(view, e), handledEventsToo: true);
        view.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            // 右ボタンを離したときだけ終える。ドラッグ中の左クリックでは終えない。
            if (_mapPan is { } pan && pan.Pointer == e.Pointer && e.InitialPressMouseButton == MouseButton.Right)
            {
                _panSuppressesMenu = pan.Moved;
                EndMapPan(view);
                e.Handled = true;
            }
        }, handledEventsToo: true);
        view.PointerCaptureLost += (_, e) =>
        {
            // 別のウィンドウへ移った場合などは、その位置で終える。
            if (_mapPan?.Pointer == e.Pointer)
            {
                EndMapPan(view);
            }
        };
        view.AddHandler(ContextRequestedEvent, (_, e) =>
        {
            // ドラッグで動かした直後は、右クリックメニューを開く操作として扱わない。
            if (_panSuppressesMenu || _mapPan?.Moved == true)
            {
                e.Handled = true;
            }
            _panSuppressesMenu = false;
        }, RoutingStrategies.Tunnel);
    }

    private void StartMapPan(ScrollViewer view, PointerPressedEventArgs e)
    {
        _panSuppressesMenu = false;
        // 背景の右ボタンだけ。箱・線・ピンの上では、それぞれの右クリックメニューを優先する。
        if (_mapPan is not null || MapGestureIsActive || !e.GetCurrentPoint(view).Properties.IsRightButtonPressed ||
            !IsMapBackground(e.Source))
        {
            return;
        }
        _mapPan = new(e.Pointer, e.GetPosition(view), view.Offset);
        e.Pointer.Capture(view);
        view.Cursor = new Cursor(StandardCursorType.SizeAll);
        e.Handled = true;
    }

    /// @brief 図の背景か。図の上の部品（箱・線・ピン・ハンドル）とスクロールバーは背景に含めない。
    private bool IsMapBackground(object? source)
    {
        // 図そのものを押したときは背景。
        if (ReferenceEquals(source, _canvas))
        {
            return true;
        }
        return source is Visual visual && !_canvas.IsVisualAncestorOf(visual) &&
            visual.FindAncestorOfType<ScrollBar>(includeSelf: true) is null &&
            !ReferenceEquals(visual, _boundaryGrip) && _boundaryGrip?.IsVisualAncestorOf(visual) != true;
    }

    private void UpdateMapPan(ScrollViewer view, PointerEventArgs e)
    {
        // 右ドラッグ中のポインターだけを追う。ほかの移動（箱のドラッグなど）には手を出さない。
        if (_mapPan is not { } pan || pan.Pointer != e.Pointer)
        {
            return;
        }
        Vector delta = e.GetPosition(view) - pan.Start;
        pan.Moved |= Math.Abs(delta.X) >= PanThreshold || Math.Abs(delta.Y) >= PanThreshold;
        view.Offset = PanOffset(pan.Offset, delta, view.Extent, view.Viewport);
        e.Handled = true;
    }

    /// @brief つかんだ場所がポインターに付いてくる表示位置を求める。図の端より先へは動かさない。
    internal static Vector PanOffset(Vector start, Vector delta, Size extent, Size viewport) => new(
        Math.Clamp(start.X - delta.X, 0, Math.Max(0, extent.Width - viewport.Width)),
        Math.Clamp(start.Y - delta.Y, 0, Math.Max(0, extent.Height - viewport.Height)));

    private void EndMapPan(ScrollViewer view)
    {
        var pan = _mapPan;
        _mapPan = null;
        view.Cursor = null;
        pan?.Pointer.Capture(null);
    }
}
