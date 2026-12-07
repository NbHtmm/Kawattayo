# 通信模擬（TrafficLab）

- `src/Core`：シナリオ、プロセス管理、メッセージ形式検証、エンコーダ／デコーダ。通信マップもこのライブラリを参照し、別のデコーダ実装は持たない。
- `src/Desktop`：既存の WinForms 編集画面。かわったよの「ツール → 通信模擬」から別プロセスで開く。
- `src/Worker`：テスト用の対向通信プロセス。C# の Native AOT EXE としてビルドする。

リポジトリルートで `powershell -NoProfile -File tool/build-trafficlab.ps1` を実行すると、本体と同じ `bin/tools/TrafficLab` に配置できます。配布ZIPは `powershell -NoProfile -File tool/package-avalonia.ps1 -IncludeTrafficLab` で作ります。通信模擬は Windows Desktop ランタイムも同梱するため、通信模擬付きの配布は単体EXEではありません。既存の本体単体配布はそのまま利用できます。

メッセージ形式と通信マップの識別条件は、かわったよの「ツール → メッセージ定義」で登録し、本体の隣の `traffic-definitions/messages.tllibrary.json` に保存します。通信模擬のノードはこの定義を名前で参照し、形式タブは表示専用になります（定義フォルダを持たない単独起動や、移行を断ったノードは従来どおりノードの中で編集します）。以前の「通信マップに登録…」で作った `*.tlcapture.json` も引き続き読み込み、メッセージ定義の画面から取り込めます。定義 JSON は v4 で繰り返し・初期値を扱います（[PROTOCOL-JSON.md](PROTOCOL-JSON.md)）。v4 の定義を使うノードは、この版以降の TrafficNode で動かしてください。配布物と一緒に、利用者の定義ファイルや試験データを収録しないでください。
