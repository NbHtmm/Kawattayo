using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace ShareFileWatch;

internal sealed partial class MapPacketReplayView
{
    private readonly Button _machineFilter = new() { IsVisible = false };
    private HashSet<string>? _selectedMachines;
    private int _machineCount;

    /// @brief 新しい記録では採取元をすべて選択し、複数の採取元を同じ時間順で扱う。
    private void SetCaptureMachines(IEnumerable<MapReplayRow> rows)
    {
        var machines = rows.Where(row => row.Machine is not null).DistinctBy(row => row.Machine).ToArray();
        _selectedMachines = null;
        _machineCount = machines.Length;
        _machineFilter.IsVisible = _machineCount > 1;
        // 選ぶ必要がない単独記録にはフィルターを出さない。
        if (!_machineFilter.IsVisible)
        {
            _machineFilter.Flyout = null;
            return;
        }

        var choices = new StackPanel { Spacing = 2 };
        foreach (var row in machines)
        {
            choices.Children.Add(new CheckBox { Content = row.MachineLabel, Tag = row.Machine, IsChecked = true });
        }
        var apply = new Button { Content = "適用", Classes = { "map-accent" } };
        AutomationProperties.SetAutomationId(apply, "MapReplayApplyMachines");
        var all = new Button { Content = "すべて選択" };
        all.Click += (_, _) => SelectAllMachines(choices);

        var flyout = new Flyout
        {
            Content = new StackPanel
            {
                Spacing = 8, Children =
                {
                    new TextBlock { Text = "採取元を選択（複数可）" },
                    new ScrollViewer { Content = choices, MaxHeight = 320 },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { all, apply } }
                }
            }
        };
        apply.Click += (_, _) => ApplyMachines(choices, flyout);
        flyout.Opening += (_, _) => RestoreMachineChoices(choices);
        _machineFilter.Flyout = flyout;
        UpdateMachineLabel();
    }

    /// @brief キャンセル後は保存済みの絞り込みを表示する。
    private void RestoreMachineChoices(Panel choices)
    {
        foreach (var choice in choices.Children.OfType<CheckBox>())
        {
            choice.IsChecked = IncludesMachine((string?)choice.Tag);
        }
    }

    /// @brief この操作だけでは再生対象を切り替えない。
    private static void SelectAllMachines(Panel choices)
    {
        foreach (var choice in choices.Children.OfType<CheckBox>())
        {
            choice.IsChecked = true;
        }
    }

    /// @brief 選択した採取元は和集合で取り込み、プロセスやセットの条件とは交差させる。
    private void ApplyMachines(Panel choices, Flyout flyout)
    {
        var selected = choices.Children.OfType<CheckBox>().Where(choice => choice.IsChecked == true)
            .Select(choice => (string)choice.Tag!).ToHashSet(StringComparer.Ordinal);
        _selectedMachines = selected.Count == _machineCount ? null : selected;
        UpdateMachineLabel();
        flyout.Hide();
        ApplyFilter();
    }

    /// @brief すべての採取元が有効な状態をボタンに示す。
    private void UpdateMachineLabel()
    {
        _machineFilter.Content = _selectedMachines is null
            ? $"採取元: 全{_machineCount}"
            : $"採取元: {_selectedMachines.Count}/{_machineCount}";
    }

    /// @brief 全件のときは機器情報のない記録も残す。
    private bool IncludesMachine(string? machine) =>
        _selectedMachines is null || (machine is not null && _selectedMachines.Contains(machine));
}
