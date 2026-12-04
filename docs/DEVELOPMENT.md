# 開発者向け資料

アプリを使う場合は [取扱説明書](QUICKSTART.md) を参照してください。このページはソースの変更・検証・配布を行う人向けです。

| 目的 | 資料 |
| --- | --- |
| 開発環境・ビルド・配布 ZIP | [ビルド・配布](../avalonia/README.md) |
| コーディング規約 | [開発規約](../CONTRIBUTING.md) |
| 全体設計・プロジェクトの責務 | [アーキテクチャ](../ARCHITECTURE.md)、[共通処理と依存関係](architecture-boundaries.md) |
| 通信マップ・記録・再生を変更する | [通信マップの技術資料](communication-map-dev.md) |
| 試験データの保存や復元を変更する | [試験ワークスペースの保存形式](trial-workspace-storage.md) |
| 通信模擬・メッセージ定義を変更する | [TrafficLab の構成](../src/TrafficLab/README.md)、[メッセージ定義 JSON](../src/TrafficLab/PROTOCOL-JSON.md) |
| 試験を実装・実行する | [テスト規約](../TESTING.md)、[実行手順と証跡](../test/README.md)、[専用環境が必要な試験](../test/SCT/ENVIRONMENT.md) |
| 外部ツールやランチャーと連携する | [ランチャー連携](../avalonia/Launcher.md) |
| バージョン変更・公開 | [バージョンアップ方針](../VERSIONING.md) |

## TrafficNode の別配布

かわったよの配布 ZIP に TrafficNode は入れません。別配布用に `powershell -File tool/package-traffic-node.ps1` を実行し、生成された `TrafficNode_Windows_x64.zip` を対応する通常の GitHub Release に同名で添付します。かわったよの「GitHubからダウンロード」は、最新の通常リリースにあるこのアセットだけを取得します。GitHub が返す SHA-256 と一致しない場合は導入しません。ZIP のビルドだけでは公開されません。

配布 ZIP の利用者向け文書は [取扱説明書](QUICKSTART.md)、[通信マップ](communication-map.md)、[採取手順](../tool/support-capture/README.md) を正本とします。古い操作、実装の説明、試験結果、未提供の機能はこれらの文書に書かず、必要に応じてこの一覧からたどれる技術資料へ記載してください。

取扱説明書の画面例は原則ダークモードで、配布対象のアプリを架空のデータで操作して撮影します。
