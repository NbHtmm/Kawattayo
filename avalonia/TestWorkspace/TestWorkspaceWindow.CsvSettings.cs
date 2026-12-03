using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;

namespace ShareFileWatch;

internal sealed partial class TestWorkspaceWindow
{
    private Task ConfigureCsvImport() => Work(async stop =>
    {
        var settings = _preferences.CsvImport ?? new();
        var dialog = Dialog("CSV取り込み設定", 650, 570);
        var header = CsvNumberBox(settings.HeaderRecord, "見出しレコード", "CsvHeaderRecord");
        var data = CsvNumberBox(settings.FirstDataRecord, "データ開始レコード", "CsvFirstDataRecord");
        var names = TrialCsv.Headers.Append("項目ID（任意）").ToArray();
        var columns = settings.Columns.Select((number, index) =>
            CsvNumberBox(number, names[index] + "の列番号", $"CsvColumn{index + 1}")).ToArray();
        var hint = Label("");
        TrialCsvImportOptions? selected = null;

        var save = Button("保存", () =>
        {
            try
            {
                var values = columns.Select((box, index) => ReadCsvNumber(box, names[index])).ToArray();
                selected = new()
                {
                    HeaderRecord = ReadCsvNumber(header, "見出しレコード"),
                    FirstDataRecord = ReadCsvNumber(data, "データ開始レコード"),
                    NumberColumn = values[0], MajorColumn = values[1], MiddleColumn = values[2], MinorColumn = values[3],
                    TitleColumn = values[4], ProcedureColumn = values[5], CriteriaColumn = values[6], SourceIdColumn = values[7]
                };
                selected.Validate();
                dialog.Close(true);
            }
            catch (ArgumentException error) { hint.Text = error.Message; }
            return Task.CompletedTask;
        });

        var reset = Button("標準に戻す", () =>
        {
            header.Text = "1";
            data.Text = "";
            foreach (var box in columns) box.Text = "";
            hint.Text = "";
            return Task.CompletedTask;
        });

        var form = new StackPanel { Margin = new Thickness(14), Spacing = 7 };
        form.Children.Add(Label("番号は1から数えます。引用符で囲んだセル内の改行は、新しいレコードとして数えません。"));
        form.Children.Add(CsvSettingRow("見出しレコード（空欄＝見出しなし）", header));
        form.Children.Add(CsvSettingRow("データ開始レコード（空欄＝見出しの次）", data));
        form.Children.Add(Label("CSV列の割り当て：列番号を入力するか、空欄で標準の見出し名から探します。見出しなしの場合は各列を指定します。"));
        for (int i = 0; i < columns.Length; i++)
            form.Children.Add(CsvSettingRow(names[i], columns[i]));
        form.Children.Add(Label("この設定は試験仕様CSVと差分取り込みに適用します。結果・復元CSVと標準テンプレートの形式は変わりません。"));
        // 縦に収まらない設定欄をスクロールしても保存・リセットは常に操作できる。
        var footer = new StackPanel { Margin = new Thickness(14, 5, 14, 12), Spacing = 5, Children = { hint, Bar(save, reset) } };
        DockPanel.SetDock(footer, PanelDock.Bottom);
        dialog.Content = new DockPanel { Children = { footer, new ScrollViewer { Content = form } } };
        if (!await dialog.ShowDialog<bool>(this) || selected is null)
            return;

        var previous = settings;
        _preferences.CsvImport = selected;
        try
        {
            await Task.Run(() => _store.Save(_preferences), stop);
            AppLog.Info("trial.csv.settings.saved");
            _status.Text = "CSV取り込み設定を保存しました。次の取り込みから適用します。";
        }
        catch
        {
            _preferences.CsvImport = previous;
            throw;
        }
    });

    private static TextBox CsvNumberBox(int? number, string name, string id)
    {
        var box = new TextBox
        {
            Text = number?.ToString(CultureInfo.InvariantCulture) ?? "",
            PlaceholderText = "空欄可",
            MaxLength = 10
        };
        AutomationProperties.SetName(box, name);
        AutomationProperties.SetAutomationId(box, id);
        return box;
    }

    private static Control CsvSettingRow(string label, Control input)
    {
        var row = new Grid { ColumnDefinitions = new("3*,2*"), ColumnSpacing = 8, Children = { Label(label), input } };
        Grid.SetColumn(input, 1);
        return row;
    }

    private static int? ReadCsvNumber(TextBox box, string field)
    {
        var text = box.Text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number <= 0)
            throw new ArgumentException($"{field}には1以上の整数を指定してください。");
        return number;
    }
}
