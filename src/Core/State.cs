using System.Text.Json.Serialization;

namespace ShareFileWatch;

// 1件の監視状態。通信エラーと、最後に成功した比較基準を別々に持つ。
/// @brief 監視対象一件の基準値・未読・直近の観測結果。
internal sealed class WatchItem
{
    public Guid Id { get; set; } = Guid.NewGuid(); //!< 登録を識別する ID または対象の絶対パス。
    public string Path { get; set; } = ""; //!< 監視対象の絶対パス。
    public string DisplayName { get; set; } = ""; //!< 空なら実際のファイル・フォルダ名。
    public bool IsFolder
    {
        get; set;
    } //!< フォルダ種別および配下を再帰監視する設定。
    public bool? RecursiveOverride { get; set; }
    public bool? WaitForStableOverride { get; set; }
    public bool Recursive
    {
        get; set;
    } //!< フォルダ種別および配下を再帰監視する設定。
    [JsonIgnore]
    public int Revision
    {
        get; set;
    } //!< 範囲変更前の観測結果を捨てるための世代番号。
    // フォルダの比較基準。同じフォルダでも監視範囲を変えたときは新しい基準を作る。
    [JsonIgnore]
    public string[]? InventoryExclusions { get; set; } //!< 最後に成功した一覧を作った除外ルール。
    internal long? QueryStart, QueryMs;
    internal bool QueryStopped;
    [JsonIgnore]
    public Dictionary<string, Fingerprint>? Inventory
    {
        get; set;
    } //!< 前回正常に取得した比較基準。
    [JsonIgnore]
    public ProbeState? Baseline
    {
        get; set;
    } //!< 前回正常に取得した比較基準。
    [JsonIgnore]
    public Fingerprint? Fingerprint
    {
        get; set;
    } //!< ファイル本体を読まずに前回と比較する時刻・サイズの組。
    [JsonIgnore]
    public DateTimeOffset? LastChecked
    {
        get; set;
    } //!< 照会・変更・既読・実ファイル更新の各時刻。
    [JsonIgnore]
    public DateTimeOffset? LastChanged
    {
        get; set;
    } //!< 照会・変更・既読・実ファイル更新の各時刻。
    [JsonIgnore]
    public DateTimeOffset? AcknowledgedAt
    {
        get; set;
    } //!< 照会・変更・既読・実ファイル更新の各時刻。
    [JsonIgnore]
    public DateTimeOffset? LatestFileWriteAt
    {
        get; set;
    } //!< 照会・変更・既読・実ファイル更新の各時刻。
    [JsonIgnore]
    public DateTimeOffset? LastModified
    {
        get; set;
    } //!< 照会・変更・既読・実ファイル更新の各時刻。
    [JsonIgnore]
    public Dictionary<string, FileChange> PendingFiles { get; set; } = new(StringComparer.OrdinalIgnoreCase); //!< 未読の子ファイルまたは最後に検知した変化。
    [JsonIgnore]
    public string LastChange { get; set; } = ""; //!< 未読の子ファイルまたは最後に検知した変化。
    [JsonIgnore]
    public int Unread
    {
        get; set;
    } //!< 未確認の変更件数、またはそれを示すテーマ色。
    [JsonIgnore]
    public string? Error
    {
        get; set;
    } //!< 取得できなかった理由。正常なときは null。

    /// @brief 前回成功時の基準と比較し、通信断を削除と区別する。
    [JsonIgnore]
    public long? DirectoryStamp { get; set; }

    public string? Observe(ProbeResult result, DateTimeOffset now, Action<string, string>? onChange = null, bool notifyDeleted = true)
    {
        LastChecked = now;
        // 照会不能は消失と区別し、最後に成功した比較基準を保持する。
        if (result.State == ProbeState.Unavailable)
        {
            Error = result.Error ?? "確認不可";
            return null;
        }
        Error = null;
        var change = DetectChange(result);
        if (!notifyDeleted && change == "消失") change = null;
        // 変更があったときだけ、その変更に対応する実ファイルの更新時刻を見直す。
        if (change is not null)
        {
            LastModified = change == "更新" && result.Fingerprint is { } version && version.Modified != Fingerprint?.Modified
                ? FileChange.GetModifiedTime(version.Modified, now) : null;
        }

        Baseline = result.State;
        Fingerprint = result.Fingerprint;
        LatestFileWriteAt = result.Fingerprint is { } present ? FileChange.GetModifiedTime(present.Modified, now) : LatestFileWriteAt;
        // 基準に差分があるときだけ、新しい履歴と未読状態を記録する。
        if (change is not null)
        {
            onChange?.Invoke(Path, change);
            RecordChange(change, 1, now);
        }
        return change;
    }

    /// @brief 前回成功時の基準と比較し、通信断を削除と区別する。
    public string? ObserveFolder(FolderResult result, DateTimeOffset now, Action<string, string>? onChange = null,
        bool notifyDeleted = true, List<FileChange>? preparedChanges = null)
    {
        LastChecked = now;
        // フォルダを列挙できない場合は前回一覧を残し、子ファイルの消失にしない。
        if (result.Files is null)
        {
            Error = result.Error ?? "フォルダを確認できません";
            return null;
        }
        Error = null;
        Baseline = ProbeState.Found;
        var priorStamp = DirectoryStamp;
        DirectoryStamp = result.DirectoryStamp;
        // 初回照会または監視範囲変更後は、現在の一覧を基準にして通知しない。
        if (Inventory is null)
        {
            ReplaceInventory(result.Files, result.Exclusions, now);
            return null;
        }

        bool scopeChanged = !FileExclusions.Same(InventoryExclusions, result.Exclusions);
        var changes = preparedChanges ?? FolderComparison.Compare(Inventory, result.Files, now,
            scopeChanged ? InventoryExclusions : null, scopeChanged ? result.Exclusions : null);
        if (!notifyDeleted && changes.RemoveAll(x => x.Kind == "消失") != 0)
            ReplaceInventory(result.Files, result.Exclusions, now);
        if (priorStamp.HasValue && DirectoryStamp is long stamp && stamp != priorStamp)
            changes.Add(new(".", "更新", now, FileChange.GetModifiedTime(stamp, now)));
        // 子ファイルに差分がなければ、未読も履歴も増やさない。
        if (changes.Count == 0)
        {
            // 表示用の日時だけが欠けていれば、既存ファイルから補う。
            if (scopeChanged || (LatestFileWriteAt is null && result.Files.Count != 0))
            {
                ReplaceInventory(result.Files, result.Exclusions, now);
            }

            return null;
        }

        ReplaceInventory(result.Files, result.Exclusions, now);
        foreach (var change in changes)
        {
            onChange?.Invoke(System.IO.Path.Combine(Path, change.Relative), change.Kind);
            AddPending(change);
        }
        var summary = FolderComparison.Summary(changes);
        RecordChange(summary, changes.Count, now);
        return $"{changes.Count}件：{summary}";
    }

    /// @brief フォルダの比較基準と最新時刻を更新する。
    private void ReplaceInventory(Dictionary<string, Fingerprint> files, string[] exclusions, DateTimeOffset now)
    {
        Inventory = files;
        InventoryExclusions = exclusions;
        LatestFileWriteAt = files.Count == 0 ? null : FileChange.GetModifiedTime(files.Values.Max(x => x.Modified), now);
    }

    // 未読はパスごとにまとめる。最終イベントと、まだ読んでいない変化の件数を残す。
    /// @brief 同一相対パスの未読をまとめる。
    private void AddPending(FileChange change)
    {
        // すでに未読の子パスへの変更は、新しい行を増やさず同じ記録にまとめる。
        if (PendingFiles.TryGetValue(change.Relative, out var prior))
        {
            change = change with
            {
                Count = (int)Math.Min((long)prior.Count + 1, int.MaxValue)
            };
        }

        PendingFiles[change.Relative] = change;
    }

    /// @brief 子ファイル単位では表示しない未読件数。
    [JsonIgnore]
    public int SavedUnreadWithoutDetails => (int)Math.Max(0, Unread - PendingFiles.Values.Sum(x => (long)x.Count));

    /// @brief 対象範囲の未読を消し既読時刻を記録する。
    public void AcknowledgeFile(FileChange expected)
    {
        // フォルダを開く間に同じファイルへ新しい変更が来たら、古い操作で消さない。
        // 操作開始時と異なる変更に置き換わっていた場合は、新しい未読を消さない。
        if (!PendingFiles.TryGetValue(expected.Relative, out var latest) || latest != expected)
        {
            return;
        }

        PendingFiles.Remove(expected.Relative);
        Unread = Math.Max(0, Unread - expected.Count);
        AcknowledgedAt = DateTimeOffset.Now;
    }

    /// @brief 範囲変更時に比較基準を作り直す。
    public void SetRecursive(bool recursive)
    {
        // 再帰設定が同じなら比較基準を破棄せず、そのまま監視を続ける。
        if (Recursive == recursive)
        {
            return;
        }

        Recursive = recursive;
        Revision++;
        Inventory = null; // 監視範囲の変更をファイルの追加・削除として扱わない。
        Baseline = null;
        Error = null;
    }

    /// @brief 変更の種類・時刻・未確認件数を記録する。
    private void RecordChange(string change, int count, DateTimeOffset now)
    {
        LastChange = change;
        LastChanged = now;
        Unread = (int)Math.Min((long)Unread + count, int.MaxValue);
    }

    /// @brief 前回と今回の観測を比較して変化の種類を返す。
    private string? DetectChange(ProbeResult result)
    {
        // 前回の基準がない初回観測を追加・消失とはみなさない。
        if (Baseline is null)
        {
            return null;
        }

        // 存在状態が変わった場合は、内容の更新とは区別して出現・消失を返す。
        if (Baseline != result.State)
        {
            return result.State == ProbeState.Found ? "出現" : "消失";
        }

        return result.State == ProbeState.Found && Fingerprint != result.Fingerprint ? "更新" : null;
    }

    /// @brief 対象範囲の未読を消し既読時刻を記録する。
    // 一覧の比較基準は作成後に変更せず、差分取得時も新しい辞書へ書く。
    // 大きな一覧を複製せず、UI が書き換える未読辞書だけをコピーする。
    internal WatchItem CaptureForSave()
    {
        var copy = (WatchItem)MemberwiseClone();
        copy.PendingFiles = new(PendingFiles, PendingFiles.Comparer);
        return copy;
    }

    public void Acknowledge()
    {
        // すでに既読なら確認時刻や未読情報を書き換えない。
        if (Unread == 0)
        {
            return;
        }

        Unread = 0;
        PendingFiles.Clear();
        AcknowledgedAt = DateTimeOffset.Now;
    }
}

/// @brief exe と同じ場所に保存するアプリ全体の状態。
internal sealed class AppState
{
    public bool Pinned { get; set; }
    public int MonitorEntryLimit { get; set; } = AppDefaults.DefaultEntryLimit;
    public bool CollectorPinned { get; set; }
    public bool CollectorRecursive { get; set; } = true;
    public string CollectorExclusions { get; set; } = "";
    public string WinMergeExecutable { get; set; } = ""; //!< 外部比較ツールとして明示的に選んだローカル実行ファイル。
    public string TrafficNodeExecutable { get; set; } = ""; //!< 別途導入した通信模擬ノードの実行ファイル。
    public bool LowServerLoad { get; set; } = true;
    public bool WatchDirectoryTime { get; set; }
    public bool NotifyDeleted { get; set; }
    public bool WaitForStable { get; set; } = true;
    public int StableSeconds { get; set; } = 15;
    [JsonIgnore]
    public Queue<HistoryEntry> History { get; set; } = new(); //!< 保存する履歴の上限または検知順の履歴。
    public string[] ExcludedFilePatterns { get; set; } = ["~$*"]; //!< Office のロックファイルを既定で除外する。
    public int TextSizePoints { get; set; } = 10; //!< UI の基準文字サイズ（pt）。
    public bool RenotifyUnread { get; set; } //!< 未読パスの再更新でも通知する。
    public bool ReadOnFileOpen { get; set; }
    public bool? RecursiveFolders { get; set; } = true;
    public bool DarkMode
    {
        get; set;
    } //!< 永続化する操作・監視・表示の設定。
    public int Version { get; set; } = 1; //!< 保存形式のバージョン。
    public int PollSeconds { get; set; } = AppDefaults.DefaultPollSeconds; //!< 監視間隔（秒）。
    public bool Paused
    {
        get; set;
    } //!< 監視一時停止・通知領域への常駐設定。
    public bool KeepInTray { get; set; } = true; //!< 監視一時停止・通知領域への常駐設定。
    public List<WatchItem> Items { get; set; } = []; //!< 登録した監視対象の一覧。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NameTranslationOptions? NameTranslation { get; set; } //!< メッセージ定義の和名・英名を補う翻訳AI。未設定なら保存しない。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? MessageDesignChecksOff { get; set; } //!< メッセージ定義の設計の検査のうち、外した項目の番号。すべて検査するなら保存しない。

    internal AppState CaptureForSave()
    {
        var copy = (AppState)MemberwiseClone();
        copy.History = new(History);
        copy.Items = Items.Select(item => item.CaptureForSave()).ToList();
        return copy;
    }
}

/// @brief OpenAI 互換の翻訳AIの接続先。APIキーは Windows のユーザー単位で暗号化した値だけを持つ。
internal sealed class NameTranslationOptions
{
    public string BaseUrl { get; set; } = ""; //!< 例: https://api.openai.com/v1
    public string Model { get; set; } = "";
    public string ProtectedKey { get; set; } = ""; //!< DPAPI で暗号化した APIキー（Base64）。キー不要の接続先では空。
    public bool AutoTranslate { get; set; } = true; //!< 入力欄を離れたときに、片方だけの和名・英名を自動で補う。
}

/// @brief 検知時刻・パス・変更種別を記録する履歴項目。
internal sealed record HistoryEntry(DateTimeOffset At, string Path, string Kind);
