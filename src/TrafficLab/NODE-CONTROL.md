# 模擬ノード制御API v1

`TrafficNode.exe --config <node.json> --control-stdin` を起動し、標準入力と標準出力をパイプへリダイレクトします。制御ポートをネットワークに公開しません。画面なしの単体運用では `--control-stdin` を指定せず、`--config` または `--headless` を渡します。引数なしは単体ノード画面を表示します。

## 設計

- **設定**: `NodeConfiguration` が永続設定とメッセージ定義を検証します。通常はこの内容で動作します。
- **制御**: GUI や他のランチャーは同じ要求を送ります。`NodeControlProtocol` は JSON の解釈と応答だけを行い、`INodeControl` が状態変更・送信・再読込を担います。
- **画面**: `PortableNodeView` はノード1台分の WinForms 部品です。単体EXEと「かわったよ」の通信模擬は同じ部品をホストします。Avalonia の Dock に別プロセスのウィンドウを貼り付けません。
- **通信**: 既存の送受信処理を使い、メッセージ定義指定では共通エンコーダーでバイト列にします。手動送信は定期送信や応答シーケンスの状態を変更しません。

## 入出力

制御要求は UTF-8 の1行 JSON（最大16,384文字）、`version: 1` と正の整数 `id` を指定します。応答も1行 JSON で、`id` と `operation` を対応づけ、`success` と `paused` を返します。失敗時は `errorCode` と `error` を返し、次の要求を引き続き処理します。JSON でない READY、STATE、TX/RX/WARN の行は起動通知やログです。応答まで読み続け、別の行を応答とみなさないでください。制御パイプを閉じると、パイプ付きで起動したノードだけが停止します。

| 操作 | 追加の項目・動作 |
| --- | --- |
| `status` | 待ち受けポートと TCP/UDP の送信先一覧を返す。 |
| `pause` / `resume` | 自動送信・自動応答・中継を一時停止／再開する。受信と手動送信は継続する。すでに処理中の通信は完了することがある。 |
| `apply` | `paused`・`intervalMs`・`data` の指定項目だけを一時変更する。 |
| `sendOnce` | `status` の `destinations` の0始まり番号を `destination` に指定する。本文は下記の3方式のどれか一つ。 |
| `sendStep` | `sendOnce` と同じ指定で、接続・UDP送信元ポートを維持する。返信はRXログに出す。 |
| `resetManual` | 手動操作の接続だけを閉じ、次の手動送信で新しい会話を始める。 |
| `reload` | 起動時と同じパスの設定を再検証して反映する。停止状態は維持する。 |
| `shutdown` | 応答を返してノードを終了する。 |

```json
{"version":1,"id":1,"operation":"status"}
{"version":1,"id":2,"operation":"pause"}
{"version":1,"id":3,"operation":"sendOnce","destination":0,"text":"test"}
{"version":1,"id":4,"operation":"sendOnce","destination":0,"hex":"0041FF"}
{"version":1,"id":5,"operation":"sendOnce","destination":0,"formatName":"request","fields":{"type":"1","flags":"0","body":"test"}}
{"version":1,"id":6,"operation":"reload"}
```

送信先は設定に登録した宛先に限定します。自動運転には使わず手動送信だけに使う宛先は `Destinations` に `"ManualOnly": true` を設定します。TCP の手動送信は新規接続で1回送ります。フレーミングは接続先の `Raw` に従います。成功応答の `bytesSent` はローカルで送信を受け付けた本文の長さであり、相手側の受信確認ではありません。

再読込は送信データ・周期、応答シーケンス、メッセージ定義、SNMP/NTP 設定、手動専用の宛先を反映します。シーケンスの会話は初期状態に戻り、旧ルールの TCP 接続は終了します。待ち受け・ノード種別・自動接続先を変えた場合は再起動が必要です。設定が不正なら既存の動作は変更しません。手動送信・一時設定はファイルへ書き戻しません。
