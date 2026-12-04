# かわったよ：Avalonia版のアーキテクチャ

## 依存関係

```text
Avalonia GUI                  CLI
  └──────────┬────────────────┘
             ▼
  Kawattayo.Windows ──→ Kawattayo.Core
  Win32 / SQLite / JSON    判定・ユースケース・境界の型
```

GUIとCLIは共有プロジェクトを参照する。CLIはAvaloniaを参照しない。Native AOT配布では共有マネージドDLLを別途利用者に配布しない。機能を追加するときは、先にどの層が責任を持つかを決める。

| 場所 | 責務 | 主な入口 |
|---|---|---|
| `src/Core/Monitoring` | 照会結果から未読・履歴・通知候補・フック候補を決める | `MonitoringReducer` |
| `src/Windows/Monitoring` | 巡回、購読、登録・除外、並行処理、保存と外部フックへの振り分け | `MonitorSession` |
| `src/Core/Trial` | 試験の固定ID・仕様版・実施履歴と、改訂CSVの照合 | `TrialReconcile`、`ITrialProjectStore` |
| `src/Core/Network` | 通信口とプロセスの突き合わせ、方向、配置・配線の計算 | `CommunicationMap`、`CommunicationRoutes` |
| `src/Windows/Network` | OSのTCP・UDP一覧読み取りと、明示操作で開始する送受信観測 | `WindowsMapSnapshot`、`WindowsTrafficEvents` |
| `src/Core/Operations` | 更新通知の集約、同じキーの並行実行を避ける予約、外部EXE呼び出し口 | `ChangeBatch`、`KeyedWork`、`ICommandRunner` |
| `src/Windows/Persistence` | JSON設定の検証・復旧と、SQLite監視キャッシュ・試験票の復元・保存 | `SettingsFile`、`MonitoringCache`、`InventoryDb` |
| `src/Windows/Trial` | 試験票のDB保存、CSV出力、エビデンスの整理・復元 | `WindowsTrialProjectStore` |
| `src/Windows/Operations` | ファイルの差し替え、SQLiteトランザクション、EXE起動 | `DurableFile`、`SqlTransaction`、`WindowsCommandRunner` |
| `avalonia` | 画面、ダイアログ、通知領域、Win32の画面呼び出し | `DesktopEntry` |
| `cli` | 引数、標準出力、終了コード | `Program` |

## 守る境界

- **監視**：OS照会はワーカーで行う。観測の反映とイベントの配信はアプリの直列コンテキストで行う。タイマーはGUI起動時に渡すため、監視ランタイムはAvaloniaの型を持たない。設定変更後の古い照会は破棄し、通信失敗を削除と混同しない。未読通知の抑止はフックへの振り分けに影響しない。
- **永続化**：監視設定と登録は `settings.json`、照会の比較基準・未読・履歴は `cache.sqlite3` に保存する。実際の共有パスを含むため、これらのファイルは配布物や公開リポジトリに含めない。

試験票ではDB保存とエビデンス・CSVの外部出力を分ける。ワーカーで順に処理し、GUIには「DB未保存」と「出力待ち」を別々に表示する。運用・復元手順は [試験ワークスペースの保存形式](docs/trial-workspace-storage.md)、共通処理の選び方は [共通処理と依存関係](docs/architecture-boundaries.md) を参照。

通信マップの設計と試験は [通信マップの技術資料](docs/communication-map-dev.md) を参照。

## 確認

必須テストの選び方と完了基準は [テスト規約](TESTING.md) を参照。

- `test\run_ut.bat`：純粋な判定の単体試験と、Windows・SQLiteなどを使う小規模な実装試験。
- `test\run_sct.bat`：配布用ZIPに含まれるGUI／CLIの実行ファイルを外部から起動する試験。
- `tool\test.bat`：UTとWindows上のAvaloniaスモークテストを実行。配布用SCTは含まない。検証データは `build\` 内に分離する。
- 配布経路を変更した場合、Native AOTのZIPと単体EXEも個別に起動する。CLaunch本体、実SMB、Windowsシェル通知は必要に応じて別途確認する。
