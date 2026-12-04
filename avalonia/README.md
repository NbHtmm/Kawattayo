# かわったよのビルド・配布

ここは開発者向けです。アプリの操作は [取扱説明書](../docs/QUICKSTART.md)、ほかの技術資料は [開発者向け資料](../docs/DEVELOPMENT.md) を参照してください。

## 開発環境

- Windows x64、.NET 10 SDK
- 同梱する模擬ノードと軽量 Native AOT 版のビルドには、Visual Studio の「C++ によるデスクトップ開発」が必要
- IDE では [Kawattayo.Avalonia.csproj](Kawattayo.Avalonia.csproj) を開く。依存パッケージの取得元は NuGet.org

## ビルド方法

リポジトリ直下で、目的に合わせて実行します。

| 目的 | コマンド | 出力 |
| --- | --- | --- |
| 開発用に起動する | `tool\build.bat` | `bin\かわったよ.exe`（通信模擬を内蔵） |
| 標準の配布 ZIP を作る | `pwsh -NoProfile -File tool/package-avalonia.ps1` | `build\Kawattayo_v<Version>_Avalonia_Windows_x64.zip` |
| 軽量版の Native AOT ZIP を作る | `pwsh -NoProfile -File tool/package-avalonia.ps1 -NativeAot` | 専用の通信模擬画面を含まない `.NativeAOT.zip` |
| 単体 EXE を作る | `tool\build-single.bat` | `bin-single\Kawattayo.Avalonia.exe` |

標準 ZIP の本体と単体 EXE は自己完結型の .NET ビルドです。**「ツール → 通信模擬」** は同じプロセスの専用ウィンドウを開きます。WinForms のデザイナーを共有し、模擬ノードのみ、内蔵した実行ファイルから必要数を起動します。通信マップの観測・再生や、箱から作る簡易対向模擬は軽量版でも使えます。

SDK 依存のロックは `obj/packages.sdk.lock.json` で管理します。単独の通信模擬を開発する方法は [通信模擬の開発](../src/TrafficLab/README.md) を参照してください。

## 検証・ライセンス

- xUnit試験（単体と小規模な実装試験）: `test\run_ut.bat`
- 配布用 ZIP の実行ファイルで結合試験: `test\run_sct.bat`。指定した ZIP のみを試す場合はパスを引数に渡します。
- [試験規約](../TESTING.md) と [リリース前チェック](../VERSIONING.md#4-リリース前チェック) に従い、出荷する形式を実際に起動します。

ライセンスは [埋め込み設定](EmbeddedLicenses.targets) で、ビルド時に選ばれた依存パッケージの原文と、リポジトリに置いた原文から取り込みます。依存更新時は両配布形式の「ヘルプ…」で本文を確認してください。MicroCom.Runtime の [原文](https://github.com/kekekeks/MicroCom/blob/76785efcafd91b5902fd19dd11145f6dd655b7b4/LICENSE) は `MicroCom-LICENSE.txt` に置いています。
