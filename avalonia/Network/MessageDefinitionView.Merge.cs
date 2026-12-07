using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private readonly HashSet<MessageFormat> _listSelection = new(ReferenceEqualityComparer.Instance);

    private void PaintListSelection()
    {
        foreach (var row in _listRows.Where(row => row.Item is not null))
            row.Row.Background = (_listSelection.Count == 0 ? ReferenceEquals(row.Item, _current) : _listSelection.Contains(row.Item!))
                ? SelectedBrush : Brushes.Transparent;
    }

    // Ctrl は統合対象を増減するだけ。現在の編集パネルは切り替えない。
    private void ToggleListSelection(MessageFormat item)
    {
        if (_listSelection.Count == 0 && _current is { } current)
            _listSelection.Add(current);
        if (!_listSelection.Remove(item))
            _listSelection.Add(item);
        PaintListSelection();
    }

    private MenuItem BuildMergeItem(MessageFormat item, ContextMenu menu)
    {
        var merge = new MenuItem { Header = "選択した定義を統合…" };
        AutomationProperties.SetAutomationId(merge, "MessageDefinitionMerge");
        menu.Opened += (_, _) =>
        {
            var selected = MergeSelection(item);
            merge.IsEnabled = selected.Length >= 2;
            ToolTip.SetTip(merge, merge.IsEnabled ? $"{selected.Length} 件の定義を比較して統合します。" :
                "Ctrl＋クリックで2件以上を選択してください。");
        };
        merge.Click += async (_, _) => await BeginMergeDefinitions(item);
        return merge;
    }

    // 折りたたみ・絞り込みで隠れた行は統合対象に含めない。
    private MessageFormat[] MergeSelection(MessageFormat item) => !_listSelection.Contains(item) ? [] :
        _listRows.Select(row => row.Item).OfType<MessageFormat>().Where(_listSelection.Contains).ToArray();

    private async Task BeginMergeDefinitions(MessageFormat item)
    {
        var selected = MergeSelection(item);
        if (selected.Length < 2) return;
        if (selected.Any(format => format.IsStructure != item.IsStructure || format.IsEnum != item.IsEnum))
        {
            await ChoiceDialog.Show(Host, "統合できません", "種類の異なる定義は混ぜて統合できません。同じ種類を選んでください。", "閉じる");
            return;
        }
        if (_definitions.Select(format => format.Name).Distinct(StringComparer.Ordinal).Count() != _definitions.Count)
        {
            await ChoiceDialog.Show(Host, "統合できません", "名前が重複しています。名前を直してから統合してください。", "閉じる");
            return;
        }

        var differences = selected.Where(format => !ReferenceEquals(format, item))
            .SelectMany(format => DefinitionDifferences(item, format).Select(line => $"{item.Name} ↔ {format.Name}：{line}")).ToArray();
        bool force = differences.Length != 0;
        var choose = new ComboBox
        {
            ItemsSource = selected.Select(LabelOf).ToArray(), SelectedIndex = Array.IndexOf(selected, item),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetAutomationId(choose, "MessageDefinitionMergeKeep");
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed };
        var confirm = new Button { Content = force ? "強制統合" : "統合" };
        AutomationProperties.SetAutomationId(confirm, "MessageDefinitionMergeConfirm");
        if (!force) confirm.Classes.Add("accent");
        var cancel = new Button { Content = "キャンセル", IsCancel = true };
        var dialog = new Window
        {
            Title = force ? "定義の内容が異なります" : "定義の統合",
            Width = 690, Height = force ? 470 : 280, MinWidth = 440, MinHeight = 260,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var body = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto") };
        var labels = new StackPanel { Spacing = 6, Children =
        {
            new TextBlock { Text = force
                ? "残す定義の内容で統合します。ほかの選択定義は削除し、この定義集内の参照先を付け替えます。"
                : "名前を除く定義の内容は同じです。残す定義を選んでください。",
                TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = item.IsStructure ? "この定義集の外で使っている定義名は更新されません。" :
                "通信マップの識別条件も統合先へ移します。この定義集の外で使っている定義名は更新されません。",
                TextWrapping = TextWrapping.Wrap, Opacity = 0.75 },
            new TextBlock { Text = "残す定義" }, choose
        }};
        body.Children.Add(labels);
        void Add(Control control, int row) { Grid.SetRow(control, row); body.Children.Add(control); }
        Add(new ScrollViewer
        {
            Margin = new Thickness(0, 12, 0, 8),
            Content = new TextBlock { Text = string.Join("\n", differences.Take(200)) +
                (differences.Length > 200 ? $"\nほか {differences.Length - 200} 件の差分" : ""),
                TextWrapping = TextWrapping.Wrap }
        }, 1);
        Add(error, 2);
        Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, confirm } }, 3);
        dialog.Content = body;
        cancel.Click += (_, _) => dialog.Close(false);
        confirm.Click += (_, _) =>
        {
            if (choose.SelectedIndex < 0) return;
            if (TryMergeDefinitions(selected, selected[choose.SelectedIndex], out string reason))
                dialog.Close(true);
            else
                error.Text = "統合できません：" + reason;
        };
        await dialog.ShowDialog<bool>(Host);
    }

    // 保存に使う定義全体を写しで検証してから、一回の編集として反映する。
    private bool TryMergeDefinitions(IReadOnlyList<MessageFormat> selected, MessageFormat keep, out string reason)
    {
        reason = "";
        if (selected.Count < 2 || !selected.Contains(keep) ||
            selected.Any(format => !_definitions.Contains(format) || format.IsStructure != keep.IsStructure || format.IsEnum != keep.IsEnum))
        {
            reason = "統合対象が変わりました。同じ種類の定義を選び直してください。";
            return false;
        }
        if (_definitions.Select(format => format.Name).Distinct(StringComparer.Ordinal).Count() != _definitions.Count)
        {
            reason = "名前が重複しています。名前を直してから統合してください。";
            return false;
        }
        var removed = selected.Where(format => !ReferenceEquals(format, keep)).ToHashSet(ReferenceEqualityComparer.Instance);
        var removedNames = selected.Where(format => removed.Contains(format)).Select(format => format.Name).ToHashSet(StringComparer.Ordinal);
        var originals = _definitions.Where(format => !removed.Contains(format)).ToArray();
        var rewritten = originals.Select(MessageLibrary.Copy).ToArray();
        RewriteReferences(rewritten);

        void RewriteReferences(IEnumerable<MessageFormat> formats)
        {
            if (!keep.IsStructure) return;
            foreach (var field in formats.SelectMany(format => format.Fields))
            {
                if (keep.IsEnum && field.EnumType is { } enumName && removedNames.Contains(enumName))
                    field.EnumType = keep.Name;
                if (!keep.IsEnum && field.Structure is { } name && removedNames.Contains(name))
                    field.Structure = keep.Name;
            }
        }

        var rules = new List<RuleDraft>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var draft in _rules)
        {
            var rule = draft.Clone();
            if (!keep.IsStructure && removedNames.Contains(rule.Message))
                rule.Message = keep.Name;
            if (keep.IsStructure || rule.Message != keep.Name || seen.Add(rule.Key))
                rules.Add(rule);
        }

        try
        {
            var groups = BuildGroups().Select(group => new MessageGroup(group.Name,
                group.Items.Where(name => !removedNames.Contains(name)).ToArray()));
            new MessageLibrary(rewritten, rules.Select(rule => rule.ToRule()), groups).Validate();
        }
        catch (InvalidDataException e)
        {
            reason = e.Message;
            return false;
        }

        var places = DetachedPlaces().Select(place => (place.View,
            Name: removedNames.Contains(place.Name) ? keep.Name : place.Name, place.Index)).ToArray();
        RewriteReferences(originals);
        foreach (var format in selected.Where(format => removed.Contains(format)))
            _groupOf.Remove(format);
        _definitions.RemoveAll(format => removed.Contains(format));
        _rules.Clear();
        _rules.AddRange(rules);
        _listSelection.Clear();
        _current = null;
        SelectDefinition(keep.Name);
        RestoreDetached(places, sameCount: false);
        MarkChanged();
        SetStatus($"{selected.Count} 件を「{keep.Name}」に統合しました。保存すると反映します。");
        return true;
    }

    // ルートの定義名だけは比較しない。項目の順・入れ子・メタデータも保存に使う表現で比較する。
    private static string[] DefinitionDifferences(MessageFormat left, MessageFormat right)
    {
        using var a = JsonDocument.Parse(Fingerprint(left));
        using var b = JsonDocument.Parse(Fingerprint(right));
        var result = new List<string>();
        Compare(a.RootElement, b.RootElement, "");
        return result.ToArray();

        void Compare(JsonElement x, JsonElement y, string path)
        {
            if (x.ValueKind == JsonValueKind.Object && y.ValueKind == JsonValueKind.Object)
            {
                foreach (string key in x.EnumerateObject().Select(prop => prop.Name)
                    .Union(y.EnumerateObject().Select(prop => prop.Name), StringComparer.Ordinal))
                {
                    if (path.Length == 0 && key.Equals("name", StringComparison.OrdinalIgnoreCase)) continue;
                    x.TryGetProperty(key, out var vx);
                    y.TryGetProperty(key, out var vy);
                    Compare(vx, vy, path.Length == 0 ? key : path + "." + key);
                }
                return;
            }
            if (x.ValueKind == JsonValueKind.Array && y.ValueKind == JsonValueKind.Array)
            {
                int count = Math.Max(x.GetArrayLength(), y.GetArrayLength());
                for (int i = 0; i < count; i++)
                    Compare(i < x.GetArrayLength() ? x[i] : default, i < y.GetArrayLength() ? y[i] : default, $"{path}[{i + 1}]");
                return;
            }
            if (x.ValueKind != y.ValueKind ||
                (x.ValueKind != JsonValueKind.Undefined && !JsonElement.DeepEquals(x, y)))
                result.Add($"{path}：{Show(x)} → {Show(y)}");
        }

        static string Show(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Undefined) return "（なし）";
            string text = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
            return text.Length > 100 ? text[..100] + "…" : text;
        }
    }
}
