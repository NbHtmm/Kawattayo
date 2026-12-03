#if KAWATTAYO_SMOKE
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    /// @brief 遅延構築されるドックの表示を待ち、選択変更と配置の引き継ぎを検証する。
    private async Task VerifyReplayPaneDockForSmoke()
    {
        var surface = FindReplayControl<DockControl>("MapReplayPaneDock");
        var split = (IProportionalDock)surface.Layout!.VisibleDockables!.Single();
        var panes = split.VisibleDockables!.OfType<IToolDock>().ToArray();
        var packet = panes[0].VisibleDockables!.Single();
        var details = panes[1].VisibleDockables!.Single();
        int selected = _packetReplay.PacketIndex;
        surface.Factory!.MoveDockable(panes[1], panes[0], details, packet);
        await WaitForReplayDockVisual("MapReplayDecoded");
        CheckCaptureSmoke(_packetReplay.PacketIndex == selected, "タブ変更でパケットの選択が失われました。");

        _packetReplay.SavePanes();
        var settings = CommunicationMapSettings.Load(OrganizationPath);
        CheckCaptureSmoke(settings.ReplayPanes is { Mode: "tabs", DetailsActive: true },
            "分割をタブにした配置が保存されません。");

        var reopened = new ReplayPaneDock(new TextBlock(), new TextBlock(), settings.ReplayPanes);
        CheckCaptureSmoke(reopened.Snapshot() == settings.ReplayPanes,
            "ファイルから読み込んだタブ配置を復元できません。");

        FindReplayControl<Button>("MapReplayResetPanes").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForReplayDockVisual("MapReplayPacketList");
        CheckCaptureSmoke(FindReplayControl<ListBox>("MapReplayPacketList").SelectedIndex == selected &&
            CommunicationMapSettings.Load(OrganizationPath).ReplayPanes == new MapReplayPaneLayout(),
            "初期化で既定値またはパケットの選択が失われました。");
    }

    /// @brief Dock が次の描画フレームで部品を作るため、目的の部品が見えるまで待つ。
    private async Task WaitForReplayDockVisual(string id)
    {
        for (int attempt = 0; attempt < 60; attempt++)
        {
            if (_packetReplay.Body.GetVisualDescendants().OfType<Control>()
                .Any(child => AutomationProperties.GetAutomationId(child) == id && child.IsEffectivelyVisible))
            {
                return;
            }
            await Task.Delay(25);
        }
        throw new InvalidOperationException($"再生パネルに {id} が表示されません。");
    }
}
#endif
