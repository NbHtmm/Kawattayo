using System.Diagnostics;
using Avalonia.Controls;
using TrafficLab;

namespace ShareFileWatch;

/// @brief タイトルバーに置く、この画面の「表示」と「設定」。共通設定・ツールは置き場所のウィンドウが並べる。
internal sealed partial class MessageDefinitionView
{
    private Control _leftPane = null!;
    private bool _showEnglish;
    private bool _showNumericRanges;

    /// @brief 共通設定の翻訳AIの欄を開く。置き場所が共通設定を持たないときは null。
    internal Action<Window>? OpenTranslationSettings { get; init; }

    /// @brief 翻訳AIの設定（自動翻訳の切り替え）を保存する。保存先を持たないときは null。
    internal Action<NameTranslationOptions>? SaveTranslationOptions { get; init; }

    /// @brief タイトルバーに並べる、この画面の部品（表示・設定）。
    internal Button[] TitleCommands() => [DisplayMenu(), SettingsMenu()];

    private Button DisplayMenu()
    {
        var items = new List<Control>
        {
            WindowCommandBar.Check("参照グラフ", "MessageDefinitionShowReferenceGraph", () => PaneShown(ReferencePaneId), ToggleReferenceGraph),
            WindowCommandBar.Check("定義エディター", "MessageDefinitionShowEditor", () => PaneShown(EditorPaneId),
                shown => SetDefinitionPane(EditorPaneId, shown)),
            WindowCommandBar.Check("定義エディターを別ウィンドウにする", "MessageDefinitionFloatEditor",
                () => _definitionDock?.IsFloating(EditorPaneId) == true, value => FloatDefinitionPane(EditorPaneId, value)),
            WindowCommandBar.Item("パネル配置を初期化", "MessageDefinitionResetPanes", () => _definitionDock?.ResetLayout()),
            WindowCommandBar.Item("項目と図を横に並べる", "MessageDefinitionShowBeside", () =>
            {
                if (_current is { } item && OpenBeside(item) is { } pane) pane._tabs.SelectedItem = InDiagram ? pane._fieldsTab : pane._diagramTab;
            }),
            WindowCommandBar.Check("項目の英名の列", "MessageDefinitionShowEnglish", () => _showEnglish, value => { _showEnglish = value; RebuildFields(); }),
            WindowCommandBar.Check("項目の値域の列", "MessageDefinitionShowNumericRanges", () => _showNumericRanges, SetNumericRangesVisible)
        };
        if (_owner is null)
        {
            items.Add(WindowCommandBar.Check("定義の一覧", "MessageDefinitionShowList", () => PaneShown(ListPaneId),
                shown => SetDefinitionPane(ListPaneId, shown)));
            items.Add(WindowCommandBar.Check("比較エディター", "MessageDefinitionShowComparison", () => PaneShown(ComparisonPaneId),
                shown =>
                {
                    if (!shown) SetDefinitionPane(ComparisonPaneId, false);
                    else if (_besideView is not null) SetDefinitionPane(ComparisonPaneId, true);
                    else if (_current is not null) OpenBeside(_current);
                    else SetStatus("先に、並べる定義を選んでください。");
                }));
            items.Add(new Separator());
            items.Add(WindowCommandBar.Check("比較エディターを別ウィンドウにする", "MessageDefinitionFloatComparison",
                () => _definitionDock?.IsFloating(ComparisonPaneId) == true, value =>
                {
                    if (value && _besideView is null && (_current is null || OpenBeside(_current) is null))
                    {
                        SetStatus("先に、並べる定義を選んでください。");
                        return;
                    }
                    FloatDefinitionPane(ComparisonPaneId, value);
                }));
            items.Add(WindowCommandBar.Item("すべてのグループを開く", "MessageDefinitionExpandGroups", () => SetAllCollapsed(false)));
            items.Add(WindowCommandBar.Item("すべてのグループを閉じる", "MessageDefinitionCollapseGroups", () => SetAllCollapsed(true)));
        }
        return WindowCommandBar.DropDown("表示", "MessageDefinitionDisplayMenu", [.. items]);
    }

    private void FloatDefinitionPane(string id, bool separate)
    {
        if (separate) _definitionDock?.Float(id);
        else _definitionDock?.DockBack(id);
    }

    private Button SettingsMenu()
    {
        var items = new List<Control>
        {
            WindowCommandBar.Check("入力欄を離れたら和名・英名を翻訳で補う", "MessageDefinitionAutoTranslate", () => AutoTranslateEnabled, SetAutoTranslate)
        };
        // 共通設定を開けるときだけ、翻訳AIの接続先への入口を出す。
        if (OpenTranslationSettings is not null)
        {
            items.Add(WindowCommandBar.Item("翻訳AIの接続先…（共通設定）", "MessageDefinitionTranslationSettings", () => OpenTranslationSettings(Host)));
        }
        items.Add(WindowCommandBar.Item("検査する項目…", "MessageDefinitionCheckSettingsMenu", () => _ = ShowCheckSettings()));
        items.Add(new Separator());
        items.Add(WindowCommandBar.Item("定義フォルダーを開く", "MessageDefinitionOpenFolder", OpenFolder));
        return WindowCommandBar.DropDown("設定", "MessageDefinitionSettingsMenu", [.. items]);
    }

    /// @brief 翻訳AIが設定済みで、自動の補完を止めていなければ true。
    private bool AutoTranslateEnabled => TranslationOptions() is { AutoTranslate: true } options && NameTranslator.IsConfigured(options);

    private void SetAutoTranslate(bool enabled)
    {
        var options = TranslationOptions();
        // 翻訳AIが未設定のときは切り替えられないため、設定場所を案内する。
        if (!NameTranslator.IsConfigured(options) || SaveTranslationOptions is null)
        {
            SetStatus("翻訳AIが未設定です。共通設定の「外部プログラム連携」→「名前の自動翻訳 · AI」で接続先と機種を設定してください。");
            return;
        }
        SaveTranslationOptions(new NameTranslationOptions
        {
            BaseUrl = options!.BaseUrl, Model = options.Model, ProtectedKey = options.ProtectedKey, AutoTranslate = enabled
        });
        SetStatus(enabled ? "入力欄を離れたときに、和名・英名を翻訳で補います。" : "自動の翻訳を止めました。「空欄を翻訳で補う」ではいつでも翻訳できます。");
    }

    private void SetAllCollapsed(bool collapsed)
    {
        _collapsed.Clear();
        // 閉じるときは未分類を含むすべてのグループを閉じる。
        if (collapsed)
        {
            _collapsed.UnionWith(_groups.Append(Ungrouped));
        }
        RefreshList(_current?.Name);
    }

    /// @brief 定義を保存しているフォルダーをエクスプローラーで開く。まだないときは理由を表示する。
    private void OpenFolder()
    {
        // 一度も保存していないと、フォルダーがまだないことがある。
        if (!Directory.Exists(_directory))
        {
            SetStatus("定義フォルダーはまだありません。保存すると作成します。");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { Path.GetFullPath(_directory) }, UseShellExecute = false });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SetStatus("定義フォルダーを開けませんでした：" + e.Message);
        }
    }
}
