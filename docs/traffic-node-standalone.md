# TrafficNode

Windows x64 の通信模擬ノードです。ZIPをフォルダーに展開して使います。かわったよの起動や管理者権限でのインストールは必要ありません。

- **単体で開く**：`TrafficNode.exe` を開き、`node.json` を選択します。EXEの隣にある場合は自動で開きます。**設定で起動** を押すと通信を始めます。
- **画面なしで起動**：PowerShellで `./TrafficNode.exe` に `--nogui` を付けます。設定フォルダーの指定例：`./TrafficNode.exe --nogui --config-dir "./設定A"`。そのフォルダーの `node.json` が使われます。
- **起動済みのノードを開く**：同じ設定でGUIを開くと既存ノードの画面を表示します。×で閉じても通信は継続します。終了は **停止して閉じる** を選びます。
- **かわったよと連携**：かわったよの **共通設定 → 外部プログラム連携 → TrafficNode** で展開した `TrafficNode.exe` を登録します。

配布元：[GitHub Releases](https://github.com/NbHtmm/Kawattayo/releases)
