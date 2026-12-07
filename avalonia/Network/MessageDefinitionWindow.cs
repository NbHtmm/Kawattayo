using Avalonia.Controls;
using Avalonia.Threading;

namespace ShareFileWatch;

/// @brief メッセージ定義の部品（MessageDefinitionView）を置く独立ウィンドウ。
/// タイトルバーには部品の「表示」「設定」と、他のツール画面と共通の「共通設定」「ツール」を並べる。
internal sealed class MessageDefinitionWindow : Window
{
    private const string BaseTitle = "かわったよ | メッセージ定義";
    internal bool _closeConfirmed;

    /// @brief ウィンドウに置いた編集部品。
    internal MessageDefinitionView View { get; }

    /// @brief 共通設定・ツールのない単独のウィンドウとして開く（試験・単独利用）。
    internal MessageDefinitionWindow(string directory) : this(new MessageDefinitionView(directory), ToolWindowCommands.None)
    {
    }

    internal MessageDefinitionWindow(MessageDefinitionView view, ToolWindowCommands shared)
    {
        View = view;
        // 定義 1 件だけを出す別ウィンドウは、並べやすいように少し小さく開く（項目の表の右端の列まで収まる幅にする）。
        Width = view.IsDetached ? 1060 : 1180;
        Height = view.IsDetached ? 700 : 760;
        MinWidth = 640;
        MinHeight = 420;
        Content = WindowCommandBar.WrapTool(this, view, "collector-caption.png", shared, view.TitleCommands());
        view.DirtyChanged += ShowTitle;
        view.CaptionChanged += ShowTitle;
        view.CloseRequested += Close;
        ShowTitle();
        Closing += OnClosing;
        // 定義を持っている画面を閉じたら、その定義を出している別ウィンドウも閉じる。
        Closed += (_, _) => view.CloseDefinitionWindows();
    }

    /// @brief タイトルに、別ウィンドウなら開いている定義の名前を、未保存の変更があれば印を出す。
    private void ShowTitle()
    {
        string title = View.Caption is { Length: > 0 } caption ? caption + " | メッセージ定義" : BaseTitle;
        Title = View.IsDirty ? title + " ＊" : title;
    }

    internal Task Ready => View.Ready;

    internal event Action? Saved
    {
        add => View.Saved += value;
        remove => View.Saved -= value;
    }

    internal void SelectDefinition(string name) => View.SelectDefinition(name);

    /// @brief アプリ終了の前に、未保存の変更を保存するか捨てるかを確認する。キャンセルなら false。
    internal async Task<bool> ConfirmBeforeApplicationExit()
    {
        bool leave = await View.ConfirmLeave("終了");
        _closeConfirmed |= leave;
        return leave;
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // 確認済み、または未保存の変更がないときはそのまま閉じる。別ウィンドウは、閉じても変更が親の画面に残るため確認しない。
        if (_closeConfirmed || !View.IsDirty || View.IsDetached)
        {
            return;
        }
        e.Cancel = true;
        // 確認でキャンセルされたときは開いたままにする。
        if (!await View.ConfirmLeave("閉じる"))
        {
            return;
        }
        _closeConfirmed = true;
        Dispatcher.UIThread.Post(Close);
    }
}
