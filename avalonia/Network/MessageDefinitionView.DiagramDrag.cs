using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using TrafficLab;

namespace ShareFileWatch;

/// @brief 図でのドラッグ操作。部品を入れる・項目を並べ替える・分岐ごと動かす・右端で大きさを変える。
internal sealed partial class MessageDefinitionView
{
    private const double DiagramDragThreshold = 5;
    // ドラッグ中に表示領域の端からこの幅に入ると、図を自動で送る。
    private const double DiagramScrollEdge = 26;

    private enum DiagramDragKind { Part, Block, Group, Resize }

    /// @brief ドラッグ中の対象と、押した時点の状態。Active になるまでは、ただのクリックとして扱う。
    private sealed class DiagramDrag
    {
        internal required DiagramDragKind Kind { get; init; }
        internal DiagramPart? Part { get; init; }
        internal MessageField? Field { get; init; }
        internal DiagramBranch? Branch { get; init; }
        internal IPointer? Pointer { get; set; }
        internal Point Start { get; set; }
        internal Point StartInDiagram { get; set; }
        internal bool Active { get; set; }
        internal DiagramGap? Target { get; set; }
        // 大きさの変更を取り消すときに戻す値。
        internal int StartBits { get; set; }
        internal (int Bits, int Bytes, int Count) Original { get; set; }
    }

    private readonly Border _dragGhost = new()
    {
        IsVisible = false, Opacity = 0.9, Padding = new Thickness(8, 3), CornerRadius = new CornerRadius(3),
        Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x4C, 0x9A, 0xFF)),
        Child = new TextBlock { Foreground = Brushes.White, FontSize = 12 }
    };
    private readonly DispatcherTimer _dragScrollTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private DiagramDrag? _diagramDrag;
    // ドラッグ中の最後のポインター位置（表示領域の中・タブ全体の中）。自動で送るときに使う。
    private Point _dragInScroll, _dragInRoot;

    private void InstallDiagramDrag()
    {
        _dragScrollTimer.Tick += (_, _) => AutoScrollDiagram();
        _diagramRoot.AddHandler(PointerMovedEvent, OnDiagramDragMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        _diagramRoot.AddHandler(PointerReleasedEvent, OnDiagramDragReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        _diagramRoot.PointerCaptureLost += (_, e) =>
        {
            // 別のウィンドウへ移った場合などは、ドラッグを取り消す。
            if (_diagramDrag is { Active: true } drag && drag.Pointer == e.Pointer)
            {
                FinishDiagramDrag(commit: false);
            }
        };
        _diagramRoot.AddHandler(KeyDownEvent, (_, e) =>
        {
            // Esc でドラッグを取り消す。
            if (e.Key == Key.Escape && _diagramDrag is { Active: true })
            {
                FinishDiagramDrag(commit: false);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    /// @brief 押した時点の状態を覚える。動かし始めるまではドラッグにしない。
    private void ArmDiagramDrag(DiagramDrag drag, PointerPressedEventArgs e)
    {
        // 左ボタンだけでドラッグする。編集する定義がないときは始めない。
        if (_current is null || !e.GetCurrentPoint(_diagramRoot).Properties.IsLeftButtonPressed)
        {
            return;
        }
        drag.Pointer = e.Pointer;
        drag.Start = e.GetPosition(_diagramRoot);
        drag.StartInDiagram = e.GetPosition(_diagram);
        // 大きさの変更は、押した時点の大きさからの増減で決める。
        if (drag.Kind == DiagramDragKind.Resize && drag.Field is { } field)
        {
            drag.StartBits = MessageDiagramLayout.FixedBits(field, DefinitionMap()) ?? 0;
            drag.Original = (field.Bits, field.Bytes, field.Count);
        }
        _diagramDrag = drag;
    }

    private void OnDiagramDragMoved(object? sender, PointerEventArgs e)
    {
        // 押してあるポインターだけを追う。
        if (_diagramDrag is not { } drag || drag.Pointer != e.Pointer)
        {
            return;
        }
        var position = e.GetPosition(_diagramRoot);
        // 少し動かすまでは、クリックやダブルクリックとして扱う。
        if (!drag.Active)
        {
            // しきい値より小さい動きでは始めない。
            if (Math.Abs(position.X - drag.Start.X) < DiagramDragThreshold && Math.Abs(position.Y - drag.Start.Y) < DiagramDragThreshold)
            {
                return;
            }
            drag.Active = true;
            EndInlineEdit(commit: true);
            e.Pointer.Capture(_diagramRoot);
        }
        _dragInScroll = e.GetPosition(_diagramScroll);
        _dragInRoot = position;
        DragDiagramTo(e.GetPosition(_diagram), OverDiagram(_dragInScroll), position);
        _dragScrollTimer.Start();
        e.Handled = true;
    }

    private bool OverDiagram(Point inScroll) => new Rect(_diagramScroll.Bounds.Size).Inflate(6).Contains(inScroll);

    /// @brief 表示領域の端からの入り込みに応じた、1 回分の送り量。端から離れていれば 0。
    internal static double ScrollStep(double position, double viewport)
    {
        // 表示領域が小さいときは、両端の帯が重ならないように狭める。
        double edge = Math.Min(DiagramScrollEdge, viewport / 3);
        // 上端・左端に近いほど、手前へ速く送る。
        if (position < edge)
        {
            return -Math.Clamp((edge - position) / 2, 2, DiagramScrollEdge);
        }
        // 下端・右端に近いほど、先へ速く送る。
        if (position > viewport - edge)
        {
            return Math.Clamp((position - (viewport - edge)) / 2, 2, DiagramScrollEdge);
        }
        return 0;
    }

    /// @brief ドラッグ中にポインターが表示領域の端にあれば、図を送って見えていない場所へ入れられるようにする。
    private void AutoScrollDiagram()
    {
        // ドラッグが終わっていれば、送るのをやめる。
        if (_diagramDrag is not { Active: true })
        {
            _dragScrollTimer.Stop();
            return;
        }
        var viewport = _diagramScroll.Viewport;
        var extent = _diagramScroll.Extent;
        var offset = _diagramScroll.Offset;
        var next = new Vector(
            Math.Clamp(offset.X + ScrollStep(_dragInScroll.X, viewport.Width), 0, Math.Max(0, extent.Width - viewport.Width)),
            Math.Clamp(offset.Y + ScrollStep(_dragInScroll.Y, viewport.Height), 0, Math.Max(0, extent.Height - viewport.Height)));
        // 端に届いているか、ポインターが端にないときは動かさない。
        if (next == offset)
        {
            return;
        }
        _diagramScroll.Offset = next;
        // ポインターは動いていないが、その下の図が動いたので、入れる場所を選び直す。
        DragDiagramTo(new Point(_dragInScroll.X + next.X, _dragInScroll.Y + next.Y), OverDiagram(_dragInScroll), _dragInRoot);
    }

    private void OnDiagramDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        // 押してあるポインターを離したときだけ終える。
        if (_diagramDrag is not { } drag || drag.Pointer != e.Pointer)
        {
            return;
        }
        // 動かしていなければ、クリックとして何もしない。
        if (!drag.Active)
        {
            _diagramDrag = null;
            return;
        }
        FinishDiagramDrag(commit: true);
        e.Handled = true;
    }

    /// @brief ドラッグ中の表示を更新する。inDiagram は図の中の位置、overDiagram は図の表示領域の上にあるか。
    private void DragDiagramTo(Point inDiagram, bool overDiagram, Point inRoot)
    {
        // ドラッグ中でなければ何もしない。
        if (_diagramDrag is not { Active: true } drag)
        {
            return;
        }
        // 大きさの変更は、動かした分をそのまま図に反映して見せる。
        if (drag.Kind == DiagramDragKind.Resize)
        {
            int columns = (int)Math.Round((inDiagram.X - drag.StartInDiagram.X) / _cell, MidpointRounding.AwayFromZero);
            int rows = (int)Math.Round((inDiagram.Y - drag.StartInDiagram.Y) / DiagramRowHeight, MidpointRounding.AwayFromZero);
            // 大きさが変わったときだけ描き直す。
            if (MessageDiagramParts.Resize(drag.Field!, drag.StartBits + columns + rows * MessageDiagramLayout.RowBits, DefinitionMap()))
            {
                RefreshDiagram();
            }
            return;
        }
        ((TextBlock)_dragGhost.Child!).Text = drag.Kind switch
        {
            DiagramDragKind.Part => drag.Part!.Label,
            DiagramDragKind.Group => $"分岐 {drag.Branch!.Selector} = {drag.Branch.Value}",
            _ => drag.Field!.Name ?? ""
        };
        Canvas.SetLeft(_dragGhost, inRoot.X + 12);
        Canvas.SetTop(_dragGhost, inRoot.Y + 14);
        _dragGhost.IsVisible = true;
        drag.Target = overDiagram ? NearestDiagramGap(inDiagram, drag) : null;
        ShowDropMarker(drag.Target);
    }

    /// @brief ポインターに最も近い「入れられる場所」を返す。分岐ごと動かすときは、分岐の外だけを候補にする。
    private DiagramGap? NearestDiagramGap(Point point, DiagramDrag drag)
    {
        // 図がまだ描かれていないときは、入れる場所がない。
        if (_diagramLayout is not { } layout)
        {
            return null;
        }
        DiagramGap? nearest = null;
        double best = double.MaxValue;
        foreach (var gap in layout.Gaps)
        {
            // 分岐の中に別の分岐は入れられない（分岐ごとの移動と、条件分岐の部品）。
            bool branching = drag.Kind == DiagramDragKind.Group || (drag.Kind == DiagramDragKind.Part && MessageDiagramParts.IsBranch(drag.Part!));
            if (branching && !string.IsNullOrEmpty(gap.WhenField))
            {
                continue;
            }
            double dx = DiagramGutter + gap.Bit * _cell - point.X;
            double dy = _diagramTops[gap.Row] + _diagramHeights[gap.Row] / 2 - point.Y;
            // 同じ行の中で選びやすいように、縦のずれを重く見る。
            double distance = dx * dx + dy * dy * 6;
            if (distance < best)
            {
                best = distance;
                nearest = gap;
            }
        }
        return nearest;
    }

    private void ShowDropMarker(DiagramGap? gap)
    {
        _dropMarker.IsVisible = gap is not null;
        // 入れる場所がないときは、目印を出さない。
        if (gap is null)
        {
            return;
        }
        _dropMarker.Height = _diagramHeights[gap.Row] - 2;
        Canvas.SetLeft(_dropMarker, DiagramGutter + gap.Bit * _cell - 2);
        Canvas.SetTop(_dropMarker, _diagramTops[gap.Row] + 1);
    }

    /// @brief ドラッグを終える。commit なら結果を定義に反映し、そうでなければ元に戻す。
    private void FinishDiagramDrag(bool commit)
    {
        var drag = _diagramDrag;
        _diagramDrag = null;
        _dragScrollTimer.Stop();
        _dragGhost.IsVisible = false;
        _dropMarker.IsVisible = false;
        // ドラッグ中でなければ、後始末だけで終える。
        if (drag is null || _current is null)
        {
            return;
        }
        // 図の全体でつかんでいたポインターを放す。
        if (ReferenceEquals(drag.Pointer?.Captured, _diagramRoot))
        {
            drag.Pointer.Capture(null);
        }
        var target = drag.Target;
        switch (drag.Kind)
        {
            case DiagramDragKind.Resize:
                FinishResize(drag, commit);
                break;
            case DiagramDragKind.Part when commit && target is not null:
                InsertPart(drag.Part!, target.Index, target.WhenField, target.WhenEquals);
                break;
            case DiagramDragKind.Block when commit && target is not null:
                EditDiagram(() => MessageDiagramParts.Move(_current.Fields, [drag.Field!], target.Index, target.WhenField, target.WhenEquals));
                break;
            case DiagramDragKind.Group when commit && target is not null && _diagramLayout?.Branches.Contains(drag.Branch!) == true:
                var items = BranchFields(drag.Branch!);
                EditDiagram(() => MessageDiagramParts.Move(_current.Fields, items, target.Index, null, null, keepCondition: true));
                break;
        }
    }

    private void FinishResize(DiagramDrag drag, bool commit)
    {
        var field = drag.Field!;
        // 取り消したときは、押した時点の大きさに戻す。
        if (!commit)
        {
            (field.Bits, field.Bytes, field.Count) = drag.Original;
            RefreshDiagram();
            return;
        }
        // 大きさが変わっていなければ、未保存にしない。
        if ((field.Bits, field.Bytes, field.Count) == drag.Original)
        {
            return;
        }
        RebuildFields();
        RebuildRules();
        MarkChanged();
    }
}
