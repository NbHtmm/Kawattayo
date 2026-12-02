# 通信模擬（TrafficLab）

- `src/Core`：シナリオ、プロセス管理、メッセージ形式検証、エンコーダ／デコーダ。通信マップもこのライブラリを参照し、別のデコーダ実装は持たない。
- `src/Desktop`：既存の WinForms 編集画面。かわったよの「ツール → 通信模擬」から別プロセスで開く。
- `src/Worker`：テスト用の対向通信プロセス。C# の Native AOT EXE としてビルドする。

リポジトリルートで `powershell -NoProfile -File tool/build-trafficlab.ps1` を実行すると、本体と同じ `bin/tools/TrafficLab` に配置できます。配布ZIPは `powershell -NoProfile -File tool/package-avalonia.ps1 -IncludeTrafficLab` で作ります。通信模擬は Windows Desktop ランタイムも同梱するため、通信模擬付きの配布は単体EXEではありません。既存の本体単体配布はそのまま利用できます。

通信マップ向け定義は、メッセージ編集画面の「通信マップに登録…」でヘッダの識別条件、ポート番号、先頭バイト列から必要なものを指定して保存します。登録ファイル `*.tlcapture.json` は本体の隣の `traffic-definitions` に置かれます。既存の `*.tlproto.json` は登録画面で読み込むメッセージ定義のままで、照合ルールは別形式です。配布物と一緒に、利用者の定義ファイルや試験データを収録しないでください。
