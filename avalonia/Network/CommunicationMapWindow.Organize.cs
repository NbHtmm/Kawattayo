using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using System.Text.Json;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private readonly ComboBox _groups = new() { MinWidth = 145 };
    private readonly TextBox _groupName = new() { PlaceholderText = "新しい表示セット名", Width = 142, MaxLength = 40 };
    private readonly TextBlock _dropTarget = Label("Ctrl＋箱をドラッグして表示セットへ追加");
    private static readonly DataFormat<string> GroupDrag = DataFormat.CreateStringApplicationFormat("kawattayo-map-group");
    private CommunicationMapPreferences _preferences = new();
    private string? _draggedMember, _dragToken;
    private ContextMenu? _nodeGroupMenu;
    private bool _preferencesBlocked;
    private string _preferencesNotice = "";

    private static string SetHistoryKey(string name) => $"set:{name.Length}:{name}|";

    private string? SelectedGroup => _groups.SelectedIndex > 0 ? _groups.SelectedItem as string : null;

    private void LoadOrganization()
    {
        try
        {
            #if KAWATTAYO_SMOKE
            // スモーク試験で利用者の設定を読み込まない。観測開始や外部へのプローブも発生させない。
            if (DesktopApp.SmokeFolder is null)
#endif
            {
                _preferences = CommunicationMapSettings.Load();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _preferencesBlocked = true;
            _preferencesNotice = " · 表示設定の読込に失敗（上書きしません）";
            AppLog.Warning("map.preferences.read_failed", e);
        }
        ReloadGroups(null);
        _groups.SelectionChanged += (_, _) =>
        {
            _selected = null;
            _selectedLines.Clear();
            FillProcesses();
            Render(true, reset: true);
            if (_timer.IsEnabled && !_paused) _ = Refresh();
        };
        DragDrop.SetAllowDrop(_dropTarget, true);
        DragDrop.AddDragOverHandler(_dropTarget, (_, e) =>
        {
            e.DragEffects = CanGroupDrop(e) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        DragDrop.AddDropHandler(_dropTarget, (_, e) =>
        {
            if (CanGroupDrop(e))
            {
                UpdateGroup(_draggedMember!);
            }
            e.Handled = true;
        });
    }

    private bool CanGroupDrop(DragEventArgs e) => SelectedGroup is not null && _draggedMember is not null &&
        _dragToken is not null && e.DataTransfer.TryGetValue(GroupDrag) == _dragToken;

    private void ReloadGroups(string? selected)
    {
        string[] names = ["（プロセスを選択）", .._preferences.Groups.Keys.Order(StringComparer.OrdinalIgnoreCase)];
        _groups.ItemsSource = names;
        _groups.SelectedIndex = Math.Max(0, Array.IndexOf(names, selected));
    }

    /// @brief 作成する時だけ入力欄を出し、プロセス一覧のための場所を残す。
    private Control BuildSetControls()
    {
        AutomationProperties.SetAutomationId(_groups, "MapDisplaySets");
        _groups.MinWidth = 0;
        _groups.HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetAutomationId(_groupName, "MapDisplaySetName");
        var menu = new Flyout();
        var create = ActionButton("作成", () =>
        {
            // 入力が不足していれば、同じ欄で修正できるように残す。
            if (NewGroup())
            {
                menu.Hide();
            }
        });
        AutomationProperties.SetAutomationId(create, "MapCreateDisplaySet");
        var validation = Hint("表示セット名を入力してください。");
        validation.IsVisible = false;
        create.Click += (_, _) => validation.IsVisible =
            string.IsNullOrWhiteSpace(_groupName.Text) && menu.IsOpen;
        menu.Opening += (_, _) => validation.IsVisible = false;
        menu.Content = new StackPanel { Spacing = 6,
            Children = { SectionTitle("新しい表示セット"), _groupName, validation, create } };
        var button = new Button { Content = "新規セット…", Flyout = menu, IsEnabled = !_preferencesBlocked };
        AutomationProperties.SetAutomationId(button, "MapNewDisplaySet");
        return new StackPanel { Spacing = 4, Children = { SectionTitle("表示セット"), _groups, button } };
    }

    /// @brief 名前を登録し、作ったセットをその場で選ぶ。
    private bool NewGroup()
    {
        string name = _groupName.Text?.Trim() ?? "";
        if (name.Length == 0 || name == "（プロセスを選択）")
        {
            _status.Text = "新しい表示セット名を入力してください。";
            return false;
        }
        if (_preferences.Groups.TryAdd(name, []))
        {
            PersistOrganization();
        }
        ReloadGroups(name);
        _groupName.Text = "";
        return true;
    }

    private void OpenGroupMenu(Button box, string member)
    {
        string? group = SelectedGroup;
        bool registered = group is not null && _preferences.Groups[group].Contains(member, StringComparer.OrdinalIgnoreCase);
        var add = new MenuItem
        {
            Header = group is null ? "先に表示セットを選択してください"
                : registered ? "表示セットに追加済み" : "表示セットに追加",
            IsEnabled = group is not null && !registered && !_preferencesBlocked
        };
        add.Click += (_, _) =>
        {
            if (add.IsEnabled && SelectedGroup == group) UpdateGroup(member);
        };
        var menu = new ContextMenu { Items = { add } };
        _nodeGroupMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (_nodeGroupMenu != menu) return;
            _nodeGroupMenu = null;
            // メニューが閉じるまではアンカーの箱を描き直さない。
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Render(true));
        };
        menu.Open(box);
    }

    private void UpdateGroup(string member, bool remove = false)
    {
        if (SelectedGroup is not { } name)
        {
            _status.Text = "先に表示セットを選んでください。";
            return;
        }
        var members = _preferences.Groups[name].ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool changed = remove ? members.Remove(member) : members.Add(member);
        if (changed)
        {
            var previous = _preferences.Groups[name];
            _preferences.Groups[name] = members.Order(StringComparer.OrdinalIgnoreCase).ToArray();
            var layout = CurrentSetLayout;
            bool Keep(string key) => members.Contains(MapSetLayout.MemberOf(key));
            var next = new MapSetLayout
            {
                Boundary = layout?.Boundary,
                Positions = (layout?.Positions ?? []).Where(pair => Keep(pair.Key)).ToDictionary(StringComparer.OrdinalIgnoreCase),
                Sizes = (layout?.Sizes ?? []).Where(pair => Keep(pair.Key)).ToDictionary(StringComparer.OrdinalIgnoreCase)
            };
            if (!remove && _lastDrawing is { } drawing && _graph is { } graph)
            {
                foreach (var node in graph.Nodes.Where(n => n.Key == member ||
                             string.Equals(n.Process?.Path, member, StringComparison.OrdinalIgnoreCase)))
                {
                    if (node.Historical || !drawing.Boxes.TryGetValue(node.Key, out var box) ||
                        !_temporaryPositions.ContainsKey(node.Key)) continue;
                    string key = IsExternal(node) ? node.Key :
                        MapSetLayout.Key(member, _instanceSlots.GetSlot(member, node.Process!));
                    next.Boundary ??= _temporaryBoundary is null ? drawing.ExternalZoneStart : _preferences.MapBoundary;
                    next.Positions[key] = MapSetLayout.Clamp(new(box.X, box.Y));
                    if (_temporarySizes.TryGetValue(node.Key, out var size)) next.Sizes[key] = size.Normalize();
                }
            }
            if (layout is not null || next.Positions.Count != 0) _preferences.SetLayouts[name] = next;
            if (!PersistOrganization())
            {
                _preferences.Groups[name] = previous;
                if (layout is null) _preferences.SetLayouts.Remove(name);
                else _preferences.SetLayouts[name] = layout;
            }
            else
            {
                // セットから外した対象だけで構成される古い通信を再表示しない。
                _linkHistory.ClearScopes(SetHistoryKey(name));
            }
        }
        Render(true);
    }

    private async Task DragProcess(PointerPressedEventArgs e, string member)
    {
        _draggedMember = member;
        _dragToken = Guid.NewGuid().ToString("N");
        try
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(GroupDrag, _dragToken));
            await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Copy);
        }
        finally
        {
            _draggedMember = null;
            _dragToken = null;
        }
    }

    private static string? AliasKey(MapNode n, MapPin pin) => n.Process is { Path: { } path }
        ? path.ToUpperInvariant() + "|" + pin.Key
        : n.Key.StartsWith("remote:", StringComparison.Ordinal) ? n.Key + "|" + pin.Key : null;

    private string PinText(MapNode node, MapPin pin) => AliasKey(node, pin) is { } key &&
        _preferences.Aliases.TryGetValue(key, out var alias) ? alias + " · " + MapPortNames.Describe(pin) : MapPortNames.Describe(pin);

    private void AddAliasEditor(MapNode node, MapPin pin)
    {
        if (AliasKey(node, pin) is not { } key)
        {
            return;
        }
        var input = new TextBox { MaxLength = 80, PlaceholderText = "用途名（例：データ受信）",
            Text = _preferences.Aliases.GetValueOrDefault(key) ?? "" };
        _details.Children.Add(input);
        _details.Children.Add(ActionButton("用途名を保存", () =>
        {
            string name = input.Text?.Trim() ?? "";
            if (name.Length == 0)
            {
                _preferences.Aliases.Remove(key);
            }
            else
            {
                _preferences.Aliases[key] = name;
            }
            PersistOrganization();
            Render(true);
        }));
    }

    private string NodeDisplayName(MapNode node) =>
        node.Process is { } process ? _preferences.ProcessDisplayName(process) :
        HostNameKey(node) is { } key && _preferences.HostNames.TryGetValue(key, out var name) && !string.IsNullOrWhiteSpace(name)
            ? name : node.Name;

    /// @brief 監視更新で入力を失わないよう、インスペクターとは別のダイアログで編集する。
    private Task EditProcessName(MapProcess process) => process.Path is { } path
        ? EditNodeName("EXE の表示名", path, process.Name, path, _preferences.ProcessNames,
            "同じパスから起動したすべてのプロセスに適用します。空欄で元の名前に戻ります。")
        : Task.CompletedTask;

    /// @brief 従来の外部ホスト設定を保ち、所有者不明のノードにも同じIPの名前を適用する。
    internal static string? HostNameKey(MapNode node)
    {
        // IPで識別されるライブ表示の箱だけが対象。プロセス名の設定とは分ける。
        if (IsExternal(node))
        {
            return node.Key;
        }
        const string unknown = "unknown:";
        if (node.Key.StartsWith(unknown, StringComparison.Ordinal))
        {
            return "remote:" + node.Key[unknown.Length..];
        }
        return null;
    }

    private Task EditHostName(string key)
    {
        string address = key["remote:".Length..];
        return EditNodeName("IP の表示名", key, address, address,
            _preferences.HostNames, "同じIPに適用します。空欄にすると元の表示に戻ります。");
    }

    private async Task EditNodeName(string title, string key, string fallbackName, string identity,
        Dictionary<string, string> names, string help)
    {
        if (_preferencesBlocked) return;
        var dialog = new Window
        {
            Title = title, Width = 480, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        string? previous = names.GetValueOrDefault(key);
        var input = new TextBox { Text = previous, PlaceholderText = fallbackName, MaxLength = 80 };
        var notice = Label("");
        var save = ActionButton("保存", () =>
        {
            string name = input.Text?.Trim() ?? "";
            if (name.Length == 0)
            {
                names.Remove(key);
            }
            else
            {
                names[key] = name;
            }
            if (!PersistOrganization())
            {
                if (previous is null)
                {
                    names.Remove(key);
                }
                else
                {
                    names[key] = previous;
                }
                notice.Text = "表示名を保存できませんでした。";
                return;
            }
            FillProcesses();
            Render(true);
            dialog.Close();
        });
        save.IsDefault = true;
        var cancel = ActionButton("キャンセル", dialog.Close);
        cancel.IsCancel = true;
        dialog.Content = new StackPanel { Spacing = 9, Margin = new Thickness(20), Children =
        {
            new SelectableTextBlock { Text = identity, TextWrapping = TextWrapping.Wrap },
            Hint(help),
            input, notice,
            new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 8, Children = { cancel, save } }
        } };
        dialog.Opened += (_, _) => input.Focus();
        await dialog.ShowDialog(this);
    }

    private string? OrganizationPath
    {
        get
        {
#if KAWATTAYO_SMOKE
            if (DesktopApp.SmokeFolder is { } folder) return Path.Combine(folder, CommunicationMapSettings.FileName);
#endif
            return null;
        }
    }

    private bool PersistOrganization()
    {
        if (_preferencesBlocked)
        {
            return false;
        }
        try
        {
            CommunicationMapSettings.Save(_preferences, OrganizationPath);
            _preferencesNotice = "";
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _preferencesNotice = " · 表示設定を保存できません";
            AppLog.Warning("map.preferences.save_failed", e);
            return false;
        }
    }
}
