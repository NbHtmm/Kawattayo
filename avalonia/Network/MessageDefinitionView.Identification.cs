using Avalonia.Controls;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private static bool CanIdentify(MessageField field) =>
        field.Kind == "UInt" && field.Role != "Size" && string.IsNullOrEmpty(field.WhenField);

    private void RefreshIdentification(FieldRow row)
    {
        var field = row.Field;
        if (field.Kind is "Struct" or "Repeat" && field.Structure is not null)
        {
            // 埋め込み側では変更させず、共通型の中のチェックを集約する。
            int state = ReferenceIdentification(field, new HashSet<string>(StringComparer.Ordinal));
            row.Identify.IsThreeState = true;
            row.Identify.IsChecked = state == 3 ? null : state == 2;
            row.Identify.IsEnabled = false;
            row.Identify.IsVisible = true;
            ToolTip.SetTip(row.IdentifyCell, "共通型から引き継いだ識別指定です。－は一部の項目が識別に使われます。変更は共通型の定義で行います。");
            return;
        }

        row.Identify.IsThreeState = false;
        row.Identify.IsChecked = field.Identify;
        row.Identify.IsEnabled = CanIdentify(field) || field.Identify;
        row.Identify.IsVisible = field.Kind == "UInt";
        ToolTip.SetTip(row.IdentifyCell, "チェックした数値の固定値を、通信マップでメッセージの識別に使います。");
        PaintIdentificationInput(row);
    }

    private void PaintIdentificationInput(FieldRow row)
    {
        bool fixedValue = row.Field.Identify;
        row.Default.Background = fixedValue && _current is { IsStructure: false } &&
            string.IsNullOrWhiteSpace(row.Default.Text) ? MissingBrush : null;
        if (fixedValue)
        {
            row.Default.PlaceholderText = "固定値（必須）";
        }
        else if (row.Field.Kind == "UInt")
        {
            row.Default.PlaceholderText = "0";
        }
    }

    // ビット0は未チェック、ビット1はチェックあり。両方が存在する場合だけ混在表示にする。
    private int ReferenceIdentification(MessageField field, HashSet<string> visiting)
    {
        if (field.Kind is not ("Struct" or "Repeat") || field.Structure is not { } name)
        {
            return field.Identify ? 2 : 1;
        }
        var definition = _definitions.FirstOrDefault(item => item.IsStructure && !item.IsEnum && item.Name == name);
        if (definition is null || !visiting.Add(name))
        {
            return 1;
        }
        int state = 0;
        foreach (var child in definition.Fields)
        {
            state |= ReferenceIdentification(child, visiting);
            if (state == 3) break;
        }
        visiting.Remove(name);
        return state;
    }
}