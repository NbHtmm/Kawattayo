using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private Button? _fieldPaddingButton;
    private Button? _fieldAddButton;

    private void SetEnumEditorMode(bool enumeration)
    {
        _diagramTab.IsVisible = _trialTab.IsVisible = _checkTab.IsVisible = !enumeration;
        _numericRangeToggle.IsVisible = !enumeration;
        if (_fieldPaddingButton is not null)
        {
            _fieldPaddingButton.IsVisible = !enumeration;
        }
        if (_fieldAddButton is not null)
        {
            _fieldAddButton.Content = enumeration ? "＋列挙値を追加" : "＋項目を末尾に追加";
        }

        // 列挙型そのものは送信する形ではないため、項目表に移す。
        if (enumeration)
        {
            _tabs.SelectedItem = _fieldsTab;
        }
    }

    private void AddEnumMember(MessageFormat enumeration)
    {
        string name = NewFieldName();
        var used = new HashSet<System.Numerics.BigInteger>();
        foreach (var member in enumeration.Fields)
        {
            // 10進と16進で同じ値を別の候補として扱わない。編集中の不正な値は保存時に知らせる。
            try { used.Add(MessageCodec.Integer(member, member.Default)); }
            catch (InvalidDataException) { }
        }
        int value = 0;
        while (used.Contains(value))
        {
            value++;
        }

        enumeration.Fields.Add(new MessageField { Name = name, Bits = MessageCodec.MaxIntegerBits,
            Default = value.ToString(CultureInfo.InvariantCulture) });
        RebuildFields();
        MarkChanged();
    }

    private Choice[] EnumMemberChoices(string? enumType)
    {
        if (enumType is null || _definitions.FirstOrDefault(item => item.IsEnum && item.Name == enumType) is not { } enumeration)
        {
            return [];
        }
        return enumeration.Fields.Select(member => new Choice(member.Name,
            $"{FieldLabel(member.Name, member.Names?.Japanese)}（{member.Default}）")).ToArray();
    }

    private ComboBox? NewEnumValuePicker(string? enumType, TextBox input)
    {
        var choices = EnumMemberChoices(enumType);
        if (choices.Length == 0)
        {
            return null;
        }
        var picker = new ComboBox { PlaceholderText = "列挙値を選ぶ", ItemsSource = choices, MaxWidth = 280 };
        AutomationProperties.SetName(picker, "列挙値を選ぶ");
        picker.SelectedItem = choices.FirstOrDefault(item => item.Value == input.Text);
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedItem is Choice option)
            {
                input.Text = option.Value;
            }
        };
        return picker;
    }

    private void BuildEnumRows(MessageFormat enumeration)
    {
        _fieldRows.Children.Add(Hint("数値に名前を付けます。値は10進または0x付き16進です。"));
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("180,200,180,48"), ColumnSpacing = 6 };
        Place(header, Label("名前＊"), 0, 0);
        Place(header, Label("和名"), 0, 1);
        Place(header, Label("値＊"), 0, 2);
        _fieldRows.Children.Add(header);
        foreach (var entry in enumeration.Fields)
        {
            _fieldRows.Children.Add(BuildEnumRow(enumeration, entry));
        }
    }

    private Control BuildEnumRow(MessageFormat enumeration, MessageField entry)
    {
        var name = new TextBox { Text = entry.Name, MaxLength = 40 };
        var japanese = new TextBox { Text = entry.Names?.Japanese, MaxLength = 120 };
        var value = new TextBox { Text = entry.Default, PlaceholderText = "例：0x12" };
        Required(name);
        Required(value);
        AutomationProperties.SetName(name, "列挙値の名前");
        AutomationProperties.SetName(japanese, "列挙値の和名");
        AutomationProperties.SetName(value, "列挙値の数値");
        name.TextChanged += (_, _) => OnDefinitionEdited(() => entry.Name = name.Text?.Trim() ?? "");
        japanese.TextChanged += (_, _) => OnDefinitionEdited(() =>
            entry.Names = ProtocolNames.Create(japanese.Text, entry.Names?.English, entry.Names?.Code, entry.Names?.Description));
        value.TextChanged += (_, _) => OnDefinitionEdited(() => entry.Default = value.Text?.Trim() ?? "");
        var remove = new Button { Content = "×", HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(remove, "列挙値を削除");
        remove.Click += (_, _) =>
        {
            enumeration.Fields.Remove(entry);
            RebuildFields();
            MarkChanged();
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("180,200,180,48"), ColumnSpacing = 6 };
        Place(grid, name, 0, 0);
        Place(grid, japanese, 0, 1);
        Place(grid, value, 0, 2);
        Place(grid, remove, 0, 3);
        return grid;
    }
}