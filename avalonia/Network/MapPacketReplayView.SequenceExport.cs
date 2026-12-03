using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MapPacketReplayView
{
    private static string IdentifyExportPacket(CaptureMessageCatalog? catalog, MapReplayPacket packet)
    {
        // 出力は背景処理なので、再生画面のキャッシュには触れない。
        if (catalog is null || packet.Source is null || packet.Destination is null || packet.CompleteMessagePayload is not { } payload)
        {
            return "";
        }
        return catalog.Match(packet.Protocol, packet.Source.Port, packet.Destination.Port, payload, out _)?.Name ?? "";
    }

    private sealed partial class SequenceDialog
    {
        private static readonly FilePickerFileType PlantUmlFile = new("PlantUML (.puml)") { Patterns = ["*.puml"] };
        private readonly string _scope;
        private readonly Func<MapReplayPacket, string> _identifyExport;
        private readonly TextBlock _exportStatus = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };

        private Button BuildExportButton()
        {
            var button = new Button { Content = "PlantUMLで保存…", IsEnabled = _positions.Length != 0 };
            AutomationProperties.SetAutomationId(button, "MapReplaySequenceExport");
            AutomationProperties.SetAutomationId(_exportStatus, "MapReplaySequenceExportStatus");
            button.Click += async (_, _) => await ExportSequence(button);
            return button;
        }

        private async Task ExportSequence(Button button)
        {
            if (_positions.Length > MapReplayPlantUml.MaxPackets)
            {
                ShowExportStatus($"PlantUMLの出力上限は {MapReplayPlantUml.MaxPackets:N0} パケットです。再生対象を絞ってください。");
                return;
            }
            button.IsEnabled = false;
            _exportStatus.IsVisible = false;
            try
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "通信シーケンス図をPlantUMLで保存",
                    SuggestedFileName = "communication-sequence.puml",
                    DefaultExtension = "puml",
                    FileTypeChoices = [PlantUmlFile]
                });
                if (file is null)
                {
                    return;
                }
                string content = await Task.Run(() => MapReplayPlantUml.Build(_scope, _rows, _positions, _identifyExport, _hostNames));
                await using (var stream = await file.OpenWriteAsync())
                {
                    if (stream.CanSeek)
                    {
                        stream.SetLength(0);
                    }
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(content));
                }
                ShowExportStatus($"{_positions.Length:N0} パケットの図を保存しました。");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                ShowExportStatus("PlantUMLを保存できませんでした: " + error.Message);
                AppLog.Warning("map.replay.sequence_export_failed", error);
            }
            finally { button.IsEnabled = true; }
        }

        private void ShowExportStatus(string message)
        {
            _exportStatus.Text = message;
            _exportStatus.IsVisible = true;
        }
    }
}
