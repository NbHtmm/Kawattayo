using Avalonia.Input;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private readonly HashSet<MessageField> _diagramSelection = new(ReferenceEqualityComparer.Instance);
    private MessageField? _diagramAnchor;

    // 同じ定義集を開く別ペイン・別ウィンドウでもコピー内容を共用する。外部のクリップボードには書き出さない。
    private sealed record DiagramClipboard(MessageFormat Source, List<MessageField> Fields);
    private DiagramClipboard? _diagramClipboard;

    private void ChangeDiagramSelection(MessageField field, KeyModifiers modifiers)
    {
        if (_current is not { } current) return;
        int end = current.Fields.IndexOf(field);
        if (end < 0) return;
        int start = _diagramAnchor is null ? -1 : current.Fields.IndexOf(_diagramAnchor);

        if ((modifiers & KeyModifiers.Shift) != 0 && start >= 0)
        {
            if ((modifiers & KeyModifiers.Control) == 0) _diagramSelection.Clear();
            for (int i = Math.Min(start, end); i <= Math.Max(start, end); i++)
                _diagramSelection.Add(current.Fields[i]);
            _diagramSelected = field;
            RefreshDiagramSelection();
            return;
        }
        if ((modifiers & KeyModifiers.Control) != 0)
        {
            if (!_diagramSelection.Remove(field))
                _diagramSelection.Add(field);
            _diagramAnchor = field;
            _diagramSelected = _diagramSelection.Contains(field) ? field :
                current.Fields.LastOrDefault(_diagramSelection.Contains);
            RefreshDiagramSelection();
            return;
        }
        SelectDiagramField(field);
    }

    private void RefreshDiagramSelection()
    {
        ShowDiagramSelection();
        BindDiagramStrip();
        ShowTableSelection();
    }

    private void PruneDiagramSelection()
    {
        if (_current is not { } current)
        {
            _diagramSelection.Clear();
            _diagramAnchor = _diagramSelected = null;
            return;
        }
        _diagramSelection.RemoveWhere(field => !current.Fields.Contains(field));
        if (_diagramAnchor is not null && !current.Fields.Contains(_diagramAnchor)) _diagramAnchor = null;
        if (_diagramSelected is not null && !current.Fields.Contains(_diagramSelected))
            _diagramSelected = current.Fields.LastOrDefault(_diagramSelection.Contains);
    }

    private List<MessageField> SelectedDiagramFields() => _current?.Fields.Where(_diagramSelection.Contains).ToList() ?? [];

    private static List<MessageField> CopyDiagramFields(List<MessageField> fields) =>
        MessageLibrary.Copy(new MessageFormat { Name = "diagram_clipboard", Fields = fields }).Fields;

    private void CopyDiagramSelection()
    {
        var fields = SelectedDiagramFields();
        if (_current is null || fields.Count == 0) return;
        Root._diagramClipboard = new DiagramClipboard(_current, CopyDiagramFields(fields));
        SetStatus($"{fields.Count} 件の項目をコピーしました。他の定義の図にも貼り付けできます。");
    }

    private static IEnumerable<string> DiagramFieldReferences(MessageField field) =>
        new[] { field.LengthFrom, field.CountFrom, field.WhenField }.OfType<string>().Where(name => name.Length > 0);

    // 同名の項目が貼り付け先にあれば改名し、コピーした項目同士の参照も新しい名前にそろえる。
    private void PasteDiagramSelection()
    {
        if (_current is not { } target || Root._diagramClipboard is not { } clipboard) return;
        if (target.Fields.Count + clipboard.Fields.Count > 48)
        {
            SetStatus("貼り付けできません：1 定義の項目は 48 件までです。");
            return;
        }
        var copies = CopyDiagramFields(clipboard.Fields);
        if (copies.Any(field => string.IsNullOrWhiteSpace(field.Name)) ||
            copies.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() != copies.Count)
        {
            SetStatus("貼り付けできません：コピー元の空欄または重複する項目名を直してください。");
            return;
        }

        int activeIndex = _diagramSelected is { } active ? target.Fields.IndexOf(active) : -1;
        int index = activeIndex >= 0 ? activeIndex + 1 : target.Fields.Count;
        var copiedNames = copies.Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
        var preceding = target.Fields.Take(index).Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
        // 長さと回数の項目は使い回せない。分岐の条件だけは、同じ定義内の既存項目に結び付けられる。
        bool IsAvailable(MessageField field, string name) => copiedNames.Contains(name) ||
            (name != field.LengthFrom && name != field.CountFrom && ReferenceEquals(clipboard.Source, target) && preceding.Contains(name));
        string? missing = copies.SelectMany(field => DiagramFieldReferences(field).Where(name => !IsAvailable(field, name))).FirstOrDefault();
        if (missing is not null)
        {
            SetStatus($"貼り付けできません：参照している項目「{missing}」も一緒にコピーするか、同じ定義なら参照先より後ろを選んでください。");
            return;
        }
        var definitions = DefinitionMap();
        if (copies.Any(field => field.Structure is { Length: > 0 } name &&
            (!definitions.TryGetValue(name, out var structure) || !structure.IsStructure ||
                ReferencesDiagramTarget(structure, target, definitions))))
        {
            SetStatus("貼り付けできません：参照先の共通型がないか、循環参照になります。");
            return;
        }
        var used = target.Fields.Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in copies)
        {
            string stem = field.Name;
            // 末尾に番号を足す場合も、名前の上限を超えないようにする。
            string name = used.Contains(stem) ? MessageDiagramParts.UniqueName(stem.Length > 36 ? stem[..36] : stem, used) : stem;
            names.Add(stem, name);
            used.Add(name);
            field.Name = name;
        }
        string? Rename(string? name) => name is null ? null : names.GetValueOrDefault(name, name);
        foreach (var field in copies)
        {
            field.LengthFrom = Rename(field.LengthFrom);
            field.CountFrom = Rename(field.CountFrom);
            field.WhenField = Rename(field.WhenField);
        }

        EditDiagram(() => target.Fields.InsertRange(index, copies));
        _diagramSelection.Clear();
        _diagramSelection.UnionWith(copies);
        _diagramAnchor = copies[0];
        _diagramSelected = copies[^1];
        RefreshDiagramSelection();
        SetStatus($"{copies.Count} 件の項目を貼り付けました。");
    }

    private static bool ReferencesDiagramTarget(MessageFormat start, MessageFormat target,
        IReadOnlyDictionary<string, MessageFormat> definitions)
    {
        var pending = new Stack<MessageFormat>();
        var seen = new HashSet<MessageFormat>(ReferenceEqualityComparer.Instance);
        pending.Push(start);
        while (pending.TryPop(out var item))
        {
            if (ReferenceEquals(item, target)) return true;
            if (!seen.Add(item)) continue;
            foreach (var field in item.Fields)
                if (field.Structure is { Length: > 0 } name && definitions.TryGetValue(name, out var next))
                    pending.Push(next);
        }
        return false;
    }

    private void DeleteDiagramSelection()
    {
        if (_current is not { } current) return;
        var removed = SelectedDiagramFields();
        if (removed.Count == 0) return;

        var names = removed.Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
        var dangling = current.Fields.FirstOrDefault(field => !_diagramSelection.Contains(field) &&
            DiagramFieldReferences(field).Any(names.Contains));
        if (dangling is not null)
        {
            SetStatus($"削除できません：項目「{dangling.Name}」が選択した項目を参照しています。参照を外すか、一緒に選んでください。");
            return;
        }
        int first = current.Fields.IndexOf(removed[0]);
        EditDiagram(() =>
        {
            current.Fields.RemoveAll(removed.Contains);
            if (current.IsStructure)
            {
                foreach (var field in removed.Where(field => !string.IsNullOrEmpty(field.Name)))
                    FollowStructureField(field.Name, null);
            }
            foreach (var rule in _rules.Where(rule => rule.Message == current.Name))
            {
                foreach (string key in rule.Fields.Keys.Where(key => names.Contains(key) ||
                    names.Any(name => !string.IsNullOrEmpty(name) && (key.StartsWith(name + ".", StringComparison.Ordinal) ||
                        key.StartsWith(name + "[", StringComparison.Ordinal)))).ToArray())
                    rule.Fields.Remove(key);
            }
        });
        SelectDiagramField(current.Fields.Count == 0 ? null : current.Fields[Math.Min(first, current.Fields.Count - 1)]);
        SetStatus($"{removed.Count} 件の項目を削除しました。");
    }

    private bool HandleDiagramClipboardKey(KeyEventArgs e)
    {
        if (_current is not { } current || e.KeyModifiers != KeyModifiers.Control) return false;
        switch (e.Key)
        {
            case Key.A:
                _diagramSelection.Clear();
                _diagramSelection.UnionWith(current.Fields);
                _diagramAnchor = current.Fields.FirstOrDefault();
                _diagramSelected = current.Fields.LastOrDefault();
                RefreshDiagramSelection();
                return true;
            case Key.C:
                CopyDiagramSelection();
                return true;
            case Key.V:
                PasteDiagramSelection();
                return true;
            default:
                return false;
        }
    }
}
