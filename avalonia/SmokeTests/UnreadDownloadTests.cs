#if KAWATTAYO_SMOKE
namespace ShareFileWatch;

internal static class UnreadDownloadTests
{
    internal static async Task TestDownloads(string root, Func<DownloadConflict, bool, Task<bool>> confirmDialog)
    {
        var source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        var destination = Directory.CreateDirectory(Path.Combine(root, "copies")).FullName;
        var doc = Path.Combine(source, "図面.txt");
        const string tag = "[ZoneTransfer]\r\nZoneId=3\r\n";
        File.WriteAllText(doc, "sample");
        File.WriteAllText(doc + ":Zone.Identifier", tag);

        DownloadRequest[] requests = [new(doc, @"資料\図面.txt"), new(doc, "図面.txt")];
        var existing = Path.Combine(destination, "図面.txt");
        File.WriteAllText(existing, "existing");
        var result = new LocalDownloads().Save(destination, requests, CancellationToken.None);
        Require(result[0].Saved == Path.Combine(destination, requests[0].Relative) && result[1].Error is not null,
            "一括保存は相対階層を保持し、成功と同名失敗を区別する");
        Require(File.ReadAllText(result[0].Saved!) == "sample" && File.ReadAllText(existing) == "existing"
            && File.ReadAllText(result[0].Saved! + ":Zone.Identifier") == tag, "既存ファイルと元のゾーン情報を保持");
        Require(!LocalDownloads.CanOpen("x.exe") && !LocalDownloads.CanOpen("x.lnk") && LocalDownloads.CanOpen("x.PDF"),
            "自動で開く形式を文書と画像などに限定");

        DownloadRequest[] single = [requests[1]];
        var canceled = await DesktopWindow.DownloadWithConfirmation(destination, single, true, CancellationToken.None,
            conflict =>
            {
                Require(conflict.Destination == existing, "上書き対象は選択されたローカルファイルだけ");
                return confirmDialog(conflict, false);
            });
        Require(canceled is null && File.ReadAllText(existing) == "existing", "キャンセルでは既存ファイルを変更しない");

        var declinedForSaveOnly = await DesktopWindow.DownloadWithConfirmation(destination, single, false,
            CancellationToken.None, _ => throw new InvalidOperationException("通常保存には上書き確認を出さない"));
        Require(declinedForSaveOnly?.Single().Saved is null && File.ReadAllText(existing) == "existing",
            "通常保存は上書きしない");

        var changed = await DesktopWindow.DownloadWithConfirmation(destination, single, true, CancellationToken.None,
            _ =>
            {
                File.WriteAllText(existing, "edited by another process before confirmation");
                return Task.FromResult(true);
            });
        Require(changed?.Single().Error is not null &&
            File.ReadAllText(existing) == "edited by another process before confirmation", "確認後に変化した保存先は置き換えない");

        var changedSource = await DesktopWindow.DownloadWithConfirmation(destination, single, true, CancellationToken.None,
            _ =>
            {
                File.WriteAllText(doc, "new source differs");
                return Task.FromResult(true);
            });
        Require(changedSource?.Single().Error is not null && File.ReadAllText(existing) == "edited by another process before confirmation",
            "確認後に変化した共有元では既存ファイルを置き換えない");

        using (File.Open(existing, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var lockedDestination = await DesktopWindow.DownloadWithConfirmation(destination, single, true, CancellationToken.None,
                _ => Task.FromResult(true));
            Require(lockedDestination?.Single().Error is not null, "使用中で書き換えられない保存先では失敗を返す");
        }
        Require(File.ReadAllText(existing) == "edited by another process before confirmation", "コピー失敗時は既存ファイルを保持");

        File.WriteAllText(doc + ":Zone.Identifier", tag);
        var replaced = await DesktopWindow.DownloadWithConfirmation(destination, single, true, CancellationToken.None,
            conflict => confirmDialog(conflict, true));
        Require(replaced?.Single().Saved == existing && File.ReadAllText(existing) == "new source differs"
            && File.ReadAllText(doc) == "new source differs" && File.ReadAllText(existing + ":Zone.Identifier") == tag,
            "確認して上書きするとローカルコピーだけを更新し、元のゾーン情報を保持");

        var directoryCollision = Path.Combine(destination, "同名ディレクトリ.txt");
        Directory.CreateDirectory(directoryCollision);
        var folderResult = await DesktopWindow.DownloadWithConfirmation(destination, [new(doc, "同名ディレクトリ.txt")], true,
            CancellationToken.None, _ => throw new InvalidOperationException("フォルダを上書きしてはならない"));
        Require(folderResult?.Single().Error is not null && Directory.Exists(directoryCollision),
            "同名フォルダは上書きできず確認選択肢も出さない");

        var locked = Path.Combine(source, "書き込み中.txt");
        File.WriteAllText(locked, "busy");
        using (File.Open(locked, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            var failed = new LocalDownloads().Save(destination, [new(locked, "書き込み中.txt")], CancellationToken.None).Single();
            Require(failed.Error is not null && !File.Exists(Path.Combine(destination, "書き込み中.txt")),
                "排他的に編集中なら保存せず、共有元を変更しない");
        }
        var aborted = new LocalDownloads().Save(destination, [new(doc, "中止.txt")], new CancellationToken(true)).Single();
        Require(aborted.Error == "キャンセル" && !Directory.EnumerateFiles(destination, "*.part", SearchOption.AllDirectories).Any()
            && !File.Exists(Path.Combine(destination, "中止.txt")), "中止後に途中ファイルや完成品を残さない");
    }

    private static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }
}
#endif
