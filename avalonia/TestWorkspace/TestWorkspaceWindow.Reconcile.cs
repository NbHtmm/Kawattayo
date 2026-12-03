using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace ShareFileWatch;

internal sealed partial class TestWorkspaceWindow
{
    private async Task<TrialProject?> ReviewImport(TrialProject project, TrialCase[] incoming)
    {
        if (project.Runs.Values.Any(list => list.Any(r => r.Completed is null)))
            throw new IOException("実施中の試験を完了または中止してから差分を取り込んでください。");
        var plan = TrialReconcile.Plan(project, incoming);
        var dialog = Dialog("試験仕様CSVの差分取り込み", 1200, 760);
        var table = new StackPanel { Spacing = 6, Margin = new Thickness(10) };
        var footer = new StackPanel { Spacing = 6, Margin = new Thickness(10) };
        var message = Label("未一致の行には「新規追加」または変更元の項目を設定してください。");
        var confirmDelete = new CheckBox { Content = "下の未対応項目を現行一覧から外す（履歴と証跡は退避）" };
        var removed = Label("");
        var selections = new Dictionary<int, (ComboBox Choice, CheckBox Prefer, CheckBox Editorial)>();
        TrialProject? accepted = null;

        for (int i = 0; i < incoming.Length; i++)
        {
            int index = i;
            var row = incoming[i];
            if (plan.Matches[i] is { } key)
            {
                var old = project.Cases.Single(c => c.Key == key);
                if (old.Id != row.Id) table.Children.Add(Label($"自動採番  {old.Id} → {row.Id}  {row.Title}"));
                continue;
            }

            var choice = new ComboBox { MinWidth = 420, PlaceholderText = "処理を選択…" };
            choice.Items.Add(new ComboBoxItem { Content = "新規追加", Tag = "" });
            foreach (var c in plan.Candidates)
                choice.Items.Add(new ComboBoxItem { Content = $"変更：{c.Id}  {c.Title}", Tag = c.Key });
            var prefer = new CheckBox { Content = "アプリとExcelが同じ欄を別々に編集したときはExcel側を採用" };
            var editorial = new CheckBox { Content = "表記のみ修正（再試験不要）", IsEnabled = false };
            var details = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
            var oldText = Document();
            var newText = Document();
            oldText.MinHeight = newText.MinHeight = 80;
            newText.Text = Describe(row);
            Place(details, Section("現在の作業内容", oldText), 0);
            Place(details, Section("取り込むCSV", newText), 2);
            selections.Add(index, (choice, prefer, editorial));
            choice.SelectionChanged += (_, _) =>
            {
                oldText.Text = (choice.SelectedItem as ComboBoxItem)?.Tag is string id && id.Length != 0
                    ? Describe(project.Cases.Single(c => c.Key == id)) : "";
                prefer.IsEnabled = editorial.IsEnabled = oldText.Text.Length != 0;
                prefer.IsChecked = editorial.IsChecked = false;
                confirmDelete.IsChecked = false;
                UpdateRemoved();
            };
            table.Children.Add(Section($"{row.Id}  {row.Title}", new StackPanel { Spacing = 4,
                Children = { Bar(choice, prefer, editorial), details } }));
        }

        var apply = Button("確認して適用", () =>
        {
            try
            {
                string?[] decisions = (string?[])plan.Matches.Clone();
                foreach (var (i, choice) in selections) decisions[i] = (choice.Choice.SelectedItem as ComboBoxItem)?.Tag as string;
                var archived = confirmDelete.IsChecked == true ? Unpaired().Select(c => c.Key).ToHashSet() : [];
                accepted = TrialReconcile.Apply(project, plan, decisions, archived,
                    selections.Where(x => x.Value.Prefer.IsChecked == true).Select(x => x.Key).ToHashSet(),
                    selections.Where(x => x.Value.Editorial.IsChecked == true).Select(x => x.Key).ToHashSet());
                dialog.Close(true);
            }
            catch (IOException e) { message.Text = e.Message; }
            return Task.CompletedTask;
        });
        var cancel = Button("キャンセル", () => { dialog.Close(false); return Task.CompletedTask; });
        footer.Children.Add(removed);
        footer.Children.Add(confirmDelete);
        footer.Children.Add(Bar(apply, cancel, message));
        DockPanel.SetDock(footer, PanelDock.Bottom);
        dialog.Content = new DockPanel { Children = { footer, new ScrollViewer { Content = table } } };
        UpdateRemoved();
        return await dialog.ShowDialog<bool>(this) ? accepted : null;

        TrialCase[] Unpaired()
        {
            var used = selections.Values.Select(c => (c.Choice.SelectedItem as ComboBoxItem)?.Tag as string).ToHashSet();
            return plan.Candidates.Where(c => !used.Contains(c.Key)).ToArray();
        }

        void UpdateRemoved()
        {
            var pending = Unpaired();
            confirmDelete.IsVisible = removed.IsVisible = pending.Length != 0;
            removed.Text = "未対応の旧項目：" + string.Join("、", pending.Take(12).Select(x => x.Id + " " + x.Title)) +
                (pending.Length > 12 ? $" ほか{pending.Length - 12}件" : "");
        }

        static string Describe(TrialCase c) => $"{c.Id}  {c.Major} / {c.Middle} / {c.Minor} / {c.Title}\n\n【手順】\n{c.Procedure}\n\n【規格】\n{c.Criteria}";
    }
}
