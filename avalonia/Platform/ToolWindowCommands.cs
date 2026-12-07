using Avalonia.Controls;

namespace ShareFileWatch;

/// @brief どの画面のタイトルバーにも置く共通の部品（共通設定・ツール）。
/// 画面ごとの部品（表示・設定）は各画面が作り、WindowCommandBar.WrapTool でこの部品の前に並べる。
internal sealed record ToolWindowCommands(Func<Window, Button>? CommonSettings = null, Func<Button>? Tools = null)
{
    /// @brief 共通の部品を置かない画面（ダイアログや単独の試験）で使う。
    internal static ToolWindowCommands None { get; } = new();

    /// @brief 共通設定・ツールの順に、この画面用のボタンを作る。
    internal IEnumerable<Button> Create(Window window)
    {
        // 共通設定の入口を渡されていない画面では出さない。
        if (CommonSettings is not null)
        {
            yield return CommonSettings(window);
        }
        // ツールメニューを渡されていない画面では出さない。
        if (Tools is not null)
        {
            yield return Tools();
        }
    }
}
