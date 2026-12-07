# 通信マップの技術資料

操作は [通信マップの使い方](communication-map.md)、全体の開発手順は [開発者向け資料](DEVELOPMENT.md) を参照。

## ライブ・図の配置

- Windows の接続一覧と ETW の通信イベントは別の入力。常時観測中も PID・待ち受け照合のために接続一覧を3秒周期で取得する。TCPの成立だけでデータ方向は判定しない。
- 図の配置・配線は Core、Windows の収集は Windows プロジェクト、操作と描画は Avalonia。折れ線は箱の周囲を候補として曲がり・距離・交差・重なりを評価する。直線はピンの組み替えでも回避できなければ交差が残る。箱とピンは登録・未検出・一時移動の状態を区別して扱う。
- 自動配置は列と行（`(Lane, Slot)`）で決め、`CommunicationRoutes.Route` が `MapGridShape`（列数・外部の区画が始まる列・確保する行数）に従って座標へ直す。ピンの面は、別の列の相手には左右、同じ列の相手には上下を向ける（`PinSideFor`）。行が離れていても列の間の通路を縦に通れるため、上下の面から箱を回り込む線を作らない。
- つながる箱をまとめる配置は `MapClusterLayout.Plan`。どの線も片側が「中心」になるように中心を選び（プロセス、記録した PC の中、相手の多い順。残りは中心の「相手」）、つながっている集まりごとに、相手を共有する中心・直接つながる中心が近くなる順へ並べる（1つずつ場所を移す探索、上限 4000 回）。集まりを大きい順に縦へ積み、縦横比が目安（1.6）に最も近い段数に分ける。集まりを段の途中で切る分け方は重く評価する。相手は中心の左右に置き、複数の中心と通信する相手は並び順で中央の中心の横に置く。中心の同じピン（通信口）につながる相手は同じ側にまとめる（ピンは箱の片側にしか出せず、反対側への線が箱を回り込むため。組の大きい順に、相手の少ない側へ入れる）。片側が 8 を超えたら、その側だけ2列に分ける。配置の材料は箱とピンの組（`MapLink`）で渡す。結果は入力の並びに依存しない。
- ライブ（`CommunicationMapLayout.Place`）は最初の配置と再整列のときだけ `Plan(zoned: true)` を使い、外部と通信する中心（列1）と外部の相手（列2以降、最大3列）を先に置く。この PC の中だけで通信する箱は従来どおり、つながる箱に近い空きへ置き、入れ替えで交差を減らす（プロセス間の通信が多い図を縦1列にしない）。以後の更新では置いた箱を動かさず、新しい箱だけ空きへ置く。
- 図の背景の右ドラッグは `CommunicationMapWindow.Pan.cs` が `ScrollViewer.Offset` を動かす。ポインターは表示領域で捕捉し、箱・線・ピン・境界のつまみ・スクロールバーの上では始めない。動かした直後の `ContextRequested` は処理済みにして、右クリックメニューを開く操作と区別する。
- ライブ・再生のパネルは Dock.Avalonia を共用する。パネルの分割・選択タブ・表示状態はライブ用と再生用で独立して保存し、表示セット内の箱の位置は変更しない。図は同じ操作部品を表示中のドックへ移す。パネルは Dock の別ウィンドウ（HostWindow）にも出せる。見出しのドラッグでは Dock がパネルを収めたグループ（ToolDock）ごと動かすことがあるため、パネルとグループの両方で CanFloat を許可する。表示メニューは開くたびに項目を作り直すと描画されないため、項目は一度だけ作り、開くときはチェックだけを更新する。別ウィンドウはモードの切り替えで隠し、配置は保存しない（保存時は本体の右側のタブとして残す）。部品は表示中の入れ物へ移して、Avalonia の親を一つに保つ。

## 採取・再生

- パケットと EXE 照合用の選択は別に扱う。両方が netsh trace のときだけ単一セッションにまとめる。選択の失敗時に別方式に切り替えない。
- 記録元ごとに ETL のイベントを識別する。Logman は照合用で、単独では本文を再生できない。補助のプロセス一覧は採取元と同じフォルダから読み取る。確定できない PID の所有者を推測で表示しない。
- Pktmon ETL は Windows 標準コマンドで変換し、netsh パケット ETL は NDIS のパケット断片イベントを直接読んで組み立てる（外部ツールは使わない。イベントの形式は Microsoft etl2pcapng を参照した）。Hyper-V 仮想スイッチ専用のイベントは対象外。原本を変更せず、記録元フォルダ内の再生成可能なキャッシュか一時領域に出力する。IP・PID が同じでも、機器別の記録は分ける。時計のずれは自動補正しない。
- 安定版 0.3.0 から外した Windows WFP 採取の選択肢を、開発版で復元した。実機での開始は未確認で、WFP 形式の ETL は識別するがパケット本文は再生しない。採取用のドライバー（`wfpcapture.sys`）もイベントプロバイダーの登録もない Windows では、開始前に使えない旨を表示して開始しない。再評価では試験専用 PC の合成 TCP／UDP 記録で、開始・停止・読み込み・本文の一致と、原本が変化しないことを確認する。
- 再生の図の配置は、記録（表示範囲）が変わったときに `MapReplayTopology.Participants` と `Links`（表示する線の上限 42 本に関係なく、記録全体の線）から `MapClusterLayout.Plan` で一度だけ決め、`CommunicationMapLayout.UsePlan` に渡す。再生位置までに出た箱だけを計画の場所に描き、まだ出ていない箱の列と行も確保して図の大きさを変えない。計画にない箱（端点の上限 160 を超えた分）は計画の下の行へ置く。再生は外部の区画を持たないので、`MapGridShape.ExternalLane` は列数と同じ（境界はすべての箱の右）。装置枠のある記録と、保存済み・移動済みの箱は従来どおり座標で置く。
- 再生の端点は `replay:` のキーのまま、`MapReplayTopology` が別ホストかを `MapNode.ReplayExternal` に記録する。所有者（EXE 照合）が付いたアドレスを記録した PC のものとし、所有者がなく、ループバック・リンクローカルでもなく、そのアドレスに所有者が一度も付かない端点を別ホストとする。所有者が一件もない記録では判断しない。図では箱の色だけをライブの外部の箱（`remote:`）にそろえ、表示セットや経路調査など `remote:` のキーに依存する処理（`IsExternal`）には含めない。
- 登録メッセージの照合とデコードは TrafficLab の Core を共有する。判別条件に合い、単一の定義でペイロード全体を読み切れたときだけ確定する。UDP データグラム、TCP 1セグメント内の1メッセージが対象で、IPv4/IPv6 の断片や TCP ストリームの再構成は行わない。
- 採取は `MapCaptureSelection.Start` が手順（netsh 共有、または EXE 照合＋パケット、PC 内の同時記録 `loopback`）を並べ、2つ以上なら手順ごとのサブフォルダに並行して記録する。PC 内の同時記録は netsh trace・Pktmon のときだけ選べる（`MapCapturePlan.CanAddLoopback`）。保存先は `captures<日時>` の1フォルダで、記録中は `.recording` に書き、保存後に削除する。再生の取り込みは `.recording` を読まない。

## メッセージ定義の共有

- 定義の正本は本体の隣の `traffic-definitions/messages.tllibrary.json`（`MessageLibrary`、形式 `trafficlab-message-library`）。一覧の分類 `groups`、共通型・メッセージ順でない並び `order` のどちらかを使うときだけ v2 で書き、使わなければ v1 のまま書く（v1 しか読めない旧版を不要に壊さない）。共通ヘッダはアプリの仕組みとして持たない。利用者がメッセージの1つ目の項目に Struct（共通型の埋め込み）を選んで表す。開発版が一時的に書いた `commonHeader` は読み込み時に無視し、書き出さない（知らない項目を拒否する設定のため、ファイルの型には残してある）。中身は tlproto 形式の定義（最大128件）と通信マップの識別条件（最大128件）。保存は一時ファイルからの置き換えで行い、壊れたファイルは空として扱わない（編集画面は保存を止め、通信マップは警告にする）。
- 定義 JSON は v4 で繰り返し（`repeat`）と初期値（`default`）を持つ。繰り返しは `FormatSchema.Expand` で最大回数まで `name[i]` の葉に展開し、回数を数値項目で決めるときは各要素に「回数 > 番号」の条件（`Repeats`）、回数の項目に上限（`RepeatLimit`）を付ける。これにより、既存の平坦なコーデック・TrafficNode・C/Python のテーブルを同じ仕組みのまま使う。名前付きコードでは、C# は配列プロパティ、C は固定長配列、Python は list として出す。v4 の定義は v3 以前の TrafficLab・TrafficNode では読めない。
- 編集画面は部品 `MessageDefinitionView`（UserControl）で、`MessageDefinitionWindow` が置き場所になる（ツール → メッセージ定義）。部品はウィンドウを前提にせず、確認画面の親は `TopLevel` から求め、未保存の状態は `DirtyChanged`、離れる前の確認は `ConfirmLeave` で置き場所に渡す。タイトルバーは `WindowCommandBar.WrapTool` で、部品の「表示」「設定」（`TitleCommands`）と、置き場所から渡す共通の「共通設定」「ツール」（`ToolWindowCommands`）を並べる。通信マップ・試験票・収集の画面も同じ `ToolWindowCommands` を使う。部品は一覧（`.List.cs`：グループ・ドラッグ・Alt+↑/↓）、項目（`.Editor.cs`：分岐ブロック・繰り返し・初期値・範囲表示・必須の色）、お試し入力（`.Trial.cs`：`MessageCodec.ActiveFields(values, tolerant: true)` で送る項目を求め、並びが変わったときだけ入力欄を作り直す）、名前の翻訳（`.Translation.cs`）、タイトルバーの部品（`.Commands.cs`）に分ける。分岐ブロックは保存形式を変えず、同じ `WhenField`／`WhenEquals` が連続する項目をまとめて表示するだけである。右側は基本情報を上に固定し、項目（表）・図で編集・お試し入力・識別条件を `TabControl` で切り替える。行の操作（移動・挿入・分岐・削除）は「⋯」と右クリックの同じ `MenuFlyout` にまとめ、項目の英名の列は既定で隠して既定幅（1180）で横スクロールなしに収める。
- 和名・英名の翻訳は `NameTranslator`（OpenAI 互換の chat/completions）で、名前の配列だけを送る。機種の候補は同じ階層の `models`（`data[].id`、または `models[].name`）から取得し、取得できない接続先では機種名を直接入力する。設定画面のキー欄は保存済みのとき固定の印（●表示）だけを入れ、平文のキーを画面に戻さない（印のままなら保存済みのキー、空欄ならキーなし）。APIキーは DPAPI（現在のユーザー）で暗号化して `settings.json` の `NameTranslation` に保存し、http は localhost だけに許す。依頼には `model` と `messages` だけを入れ、`temperature` は送らない（既定値以外を拒否する機種が HTTP 400 を返すため）。エラー応答の本文は原則表示しない。依頼の内容が原因の 400・404・422 だけ、`error.message`（または文字列の `error`）を制御文字の除去・APIキーの伏せ字・240 文字までの切り詰めをして添える（`NameTranslator.ErrorReason`）。通信マップの `CaptureMessageCatalog` は従来の `*.tlcapture.json` に加えてこのファイルの識別条件を読む。
- 通信模擬・TrafficNode のノードは形式の写しを持ち続け（単独配布の TrafficNode と既存構成のため）、`MessageLibrary.Refresh`／`RefreshNodes` で名前ごとに共有の定義から取り直す。共有の定義にない名前は写しを使う。通信模擬では起動・ノードの書き出し・構成の保存の前に更新する。共有の定義を1件も参照しないノードは書き換えない。
- `ScenarioEditor` は定義フォルダがあり、ノードの形式がすべて共有の定義と一致するとき、形式タブを表示専用にする。独自の形式を持つノードを編集で開くと、移行（`MessageLibrary.Import`、同名で内容が違うものは上書きか共有側を残すかを選択）を確認する。断った場合は従来どおりノードの中で編集する。
- 「図で編集」（`.Diagram.cs`・`.DiagramDrag.cs`）は、表と同じ `MessageFormat.Fields` を直接書き換える別の見せ方で、図だけの保存データは持たない。図からの編集は `EditDiagram` を通し、`Fingerprint`（定義の JSON）が変わったときだけ `RebuildFields`・`RebuildRules`・`MarkChanged` を呼ぶ。表からの編集は `MarkChanged`・`ShowDefinition`・`CommitFieldName` の最後で `RefreshDiagram` を呼ぶ。`RefreshDiagram` は「定義の JSON＋各項目の大きさ＋升目の幅」が前回と同じなら描き直さない（入力中の欄・ドラッグ中の表示を保つため）。
  - 割り付けは `MessageDiagramLayout.Arrange`（画面に依存しない）。`FixedBits` で項目の大きさを求め、決まる項目は 32 ビットの行に左から詰める升目（`DiagramPiece`。行をまたぐと分割し、途中が 2 行を超えると `Folded` の 1 行にたたむ）、決まらない項目（可変長・回数を値で決める繰り返し・分岐や可変長を含む共通型・未設定の値）は行いっぱいの帯にする。帯と分岐の後ろは `Relative`（そこからの位置）で数える。分岐は、同じ `WhenField`／`WhenEquals` が続く項目を 1 つの `DiagramBranch` にし、どの分岐も分岐の手前の位置から始める。値がどれにも当てはまらなければ分岐の項目は送らないため、分岐の大きさがそろっていても後ろは `Relative` にする。
  - 入れられる場所は `DiagramGap`（行・ビット位置・`Fields` への挿入位置・分岐の条件）。項目の前後、帯の左右、分岐の見出し（その分岐の先頭）、末尾（`End`）に置く。ドラッグ中は `NearestDiagramGap` が、縦のずれを重く見た距離で最も近い場所を選ぶ。分岐ごと動かすときは条件のない場所だけを候補にする。
  - 部品と編集操作は `MessageDiagramParts`（画面に依存しない）。`Create` は部品から 1～2 個の `MessageField` を作り（長さ・回数を伴う部品は数値の項目と本体。本体が最後）、`Insert`／`Move` は挿入位置と条件を反映し、`Resize` は種類に応じてビット数・バイト数・回数を変える。部品の一覧は `For` が基本の部品に共通型（編集中の定義自身を除く）を足して作る。
  - ドラッグは OS のドラッグ＆ドロップを使わず、タブ全体（`_diagramRoot`）でポインターをつかむ。押した時点では `ArmDiagramDrag` で覚えるだけにし、5 px 動いてから始める（クリック・ダブルクリックと両立させるため）。部品のボタンは押下を自分で処理するため、トンネルの `PointerPressed` で受ける。大きさの変更は動かした分をその場で定義に反映して図だけを描き直し、離したときに表と未保存の状態へ反映、取り消し（Esc・つかみの喪失）で押した時点の値に戻す。表示領域の端では `DispatcherTimer`（40 ms）で `ScrollStep` の分だけ図を送る。
  - 選択の表示はブロックの枠を書き換えるだけで、図を描き直さない（押したブロックを消さないため）。名前と分岐の値は、図の上に重ねた `TextBox`（`BeginInlineEdit`）で入力する。図の下の欄（名前・和名・大きさ）は Enter か欄を離れたときに確定する。
  - 選択は表と図で 1 つ（`_diagramSelected`）を共有する。表の行は枠（`FieldRow.Frame`）へのフォーカスと押下で `SelectFromTable` を呼ぶ。つながり（長さ・回数・分岐の決める側と決められる側）は `MessageFieldLinks.Related` で求め、図は `ShowDiagramSelection`、表は `ShowTableSelection` で色を付ける。
  - ブロックのダブルクリック・Enter は `OpenDetail` で「項目の中身」を開く（`.Detail.cs`）。図のタブの上に重ねた層（`_detailLayer`）に置く自前の部品で、ポップアップのウィンドウは使わない（図の描き直しで閉じず、画像にも写る）。入力欄は表の行と同じ `FieldRow` を `NewFieldRow(field, detail: true)` で作って縦に並べるだけで、編集の処理は表と共通。片方で変えた内容は `SyncPeer` → `BindRow` でもう片方の入力欄へ流し込み、種類の変更などで表を作り直したときは `SyncDetailAfterRebuild` で合わせる。定義の切り替え・タブの切り替え・項目の削除で閉じる。
- 項目の入力欄は `FieldRow`（`.Editor.cs`）にまとめ、`NewFieldRow` が部品と編集の処理を作り、`BindRow`（`.Fields.cs`）が値を流し込む。種類の選択肢は役割つきの数値を「UInt:役割」の値で持ち（`Kinds`・`KindKey`）、定義では `Kind = "UInt"` と `Role` に分ける。大きさの欄は 1 行目に大きさ、2 行目に繰り返しの回数（`CountLine`）かメッセージサイズの数え方（`ScopeLine`）を出し、折り返さない。範囲の表示は 1 行に収まる長さにし（`RangeText`）、収まらない説明はツールチップに出す（`RangeTip`）。
- 役割（`MessageField.Role`：`ProtocolId`・`MessageId`・`Size`）は数値項目だけが持つ。役割のある項目は展開後に常にヘッダになる。`Size` は `SizeBody`（ヘッダを除く）と `SizeUnit`（1・2・4 バイト。0 は 1）を持ち、`FormatSchema.Expand` が数え始める項目の番号 `SizeStart`（全体なら 0、ヘッダを除くときはその項目を含む最上位の項目より後ろの最初の項目）を決める。`MessageCodec` は送信時に、送る項目の大きさの合計から値を入れ（単位で割り切れなければ例外）、受信時は読み終えたあとに値と実際の大きさを照合する。`Size` の項目は初期値・メッセージごとの値を持てず、長さ・回数・分岐の選択にも使えない。C・Python の実行時は未対応のため、`PortableCodecGenerator` は該当する定義の書き出しを断る。
- メッセージごとの値は、共通型を埋め込む項目（`Kind = "Struct"`）の `Values`（キーは共通型の中での経路。`msg_id`・`inner.id`・`items[0].id`）に持つ。`FormatSchema.Expand` が展開後の項目の `Default` を置き換える（入れ子では外側の定義を優先）。当たる項目がないキーは誤りにする。画面では `MessageFieldLinks.InnerFields` で共通型を展開して並べ（`BuildInnerValues`）、共通型の項目名の変更・削除は `FollowStructureField` が `RenameValueKeys`（値のキー）と `RenamePath`（埋め込み先のメッセージの識別条件）で追従させる。埋め込む共通型を変えたときは `PruneValues` で、ない項目の値を落とす。
- 予備の項目は `MessageDiagramParts` の `OffsetAt`（挿入位置までのビット数。可変長と分岐の後ろは数え直す）・`PaddingBits`・`PaddingIndex`（入れる場所。選択がなければ、ビットの並びがバイト単位の数値・共通型・繰り返しの手前か末尾で終わる場所。バイト列・文字列は詰めて送れるため、その手前は選ばない。選んだ項目の直後がバイト列・文字列のときも、間には入れず、その並びの終わりを探す）・`CreatePadding` で作る。表のボタンと部品のクリックは `AddPadding`、部品のドラッグは放した場所への `InsertPadding`。
- バイト列・文字列（`Hex`・`Text`）は、バイトの途中からでも前の項目の直後のビットに詰める（定義 JSON v6）。`MessageCodec` は書くときに各バイトを 2 バイトへまたがせて OR で入れ、読むときは必要なバイト数（`(bits + count * 8 + 7) / 8`）まで読み足してからずらして取り出す。`ValidateLayouts` は分岐・回数のすべての組み合わせを調べ、全体の終わりと LE の数値の開始がそろっていなければ例外にし、どれかの組み合わせでバイト列・文字列が途中から始まれば `UnalignedBytes` を立てる。`ProtocolDocument.Write` はこのときだけ v6 で書き、`Parse` は v6 未満の版番号が付いた同じ配置を拒否する（旧版が拒否していた配置を、版によって違う意味に読まないため）。C# の生成コードは `MessageCodec.cs` をそのまま埋め込むため対応済みで、C・Python の実行時は未対応のため `PortableCodecGenerator` が書き出しを断る。図では `MessageDiagramLayout.PlaceBand` が、埋めている途中の行があればその行の残り（前の項目のすぐ後ろ）を帯にし、行の先頭から始まるときだけ `Band` の行を作ってバイトの中の位置（`_position % 8`）から始める。帯の後ろも同じ位置から数え直す。`MessageDiagramParts.OffsetAt` も可変長の後ろで同じ位置を引き継ぐため、予備の大きさはバイトの中の位置に合う。
- 設計の検査（`MessageDesignCheck`、画面に依存しない）は、定義 1 件を調べて `DesignFinding`（決まり・定義名・直下の項目名・説明）を返す。決まりは `Rules` に番号・重さ・題・もとにした慣習を持たせ、設定の画面と文書の表はこの一覧に合わせる。保存できない理由（`FormatSchema.Expand` と `MessageCodec` の例外）は MD001 のエラーにし、展開できた定義は、分岐の値（使っている値と「どれでもない」）と回数（0 ～ 最大）のすべての組み合わせ（4096 通りまで）で葉の開始位置を求めて（`Measure`）、バイトの中の位置・先頭からの位置・全体の大きさ・メッセージサイズの数える範囲を調べる。コーデックには手を入れない（生成コードに埋め込むため）。葉から直下の項目へは `ExpandedFormat.RootRows` で戻す。ほかの定義との比較（同じ ID・同じ先頭の並び・使われていない共通型）は、1 回の検査（`Run`）の中で展開の結果を使い回す。
  - 画面（`.Check.cs`）は `Revalidate` のたびに開いている定義だけを調べてタブの見出しを直し、一覧と「ほかの定義」の件数（`CheckAll`）は「検査」タブを開いている間だけ作る。外した決まりの番号は親の画面（`Root`）が持ち、`DesignChecksOff`／`SaveDesignChecksOff` で `settings.json` の `MessageDesignChecksOff` と行き来する（すべて検査する既定の状態は書かない）。タブの見出しは長さが変わるため、`SetTabHeader` でタブの並びの測り直しを頼む（頼まないと、前の幅のまま文字が切れることがある）。
- 条件分岐の部品（`MessageDiagramParts.Branch`）は、種別の数値と、その値が 1・2 のときだけ送る項目の 3 つを作る。`Insert` は通常、挿入先の条件を入れた項目すべてに付けるが、この部品だけは `keepOwnConditions` で部品自身の条件を残す。分岐の中に別の分岐は作れない（選択に使えるのは条件のない数値だけ）ため、`AfterBranches` で続いている分岐の後ろへ挿入位置をずらし、ドラッグでは分岐の中の場所を候補から外す。
- 定義ごとの別ウィンドウ（`.Detached.cs`）は、親の画面（一覧のある `MessageDefinitionView`）と同じリスト（`_definitions`・`_rules`・`_groups`・`_groupOf`・`_retireOnSave`）を参照で共有する `MessageDefinitionView` を、`owner` 付きで作って `MessageDefinitionWindow` に置く。未保存の印・元に戻すための控え・保存は `Root`（親の画面）だけが持ち、別ウィンドウの `Save`・`Undo`・`Redo` は親へ回す。
  - 編集は `MarkChanged` → `Root.OnEdited(編集した画面)` に集まる。編集した画面は自分で表示を直してあるため検証だけを行い、ほかの画面は `FollowSharedChange` で追従する。追従では `ViewKey`（開いている定義の JSON＋埋め込める共通型の JSON と定義の名前＋その定義の識別条件）が表示時の値（`_shownKey`）と違うときだけ編集欄を作り直す。関係のない定義の編集で、入力中の欄を作り直さないためである。
  - 定義の実体をまとめて入れ替える操作（元に戻す・やり直すの `ApplyState`、`Reload`、`ImportFile`）は、入れ替える前に `DetachedPlaces` で各ウィンドウの定義を名前と位置で覚え、入れ替えたあと `RestoreDetached` で同じ名前の定義を開き直す。名前が見つからず定義の数が同じとき（改名を戻したとき）は同じ位置の定義を開き、それ以外は `CloseRequested` でウィンドウを閉じる。定義の削除は `FollowSharedChange` が「開いている定義が一覧にない」ことで検出して閉じる。
  - 別ウィンドウは一覧・読み込み直し・取り込みを持たず（`ConfigureDetached`）、タイトルは `Caption`（一覧と同じ表記の定義名）を `CaptionChanged` で `MessageDefinitionWindow` に伝える。親のウィンドウの `Closed` で `CloseDetached` を呼び、別ウィンドウを残さない。別ウィンドウを閉じても定義は親に残るため、閉じるときの確認はしない。
- 元に戻す・やり直す（`.Undo.cs`）は、編集のたびに画面が持つ内容の全体（定義の写し・識別条件・グループと所属・保存時に消す旧ファイル・選んでいる定義）を控える方式。`MarkChanged` が `RecordUndo` を呼び、内容の文字列（`Key`）が変わっていれば、変わる前の内容を積む。同じ `TextBox` への入力が 800 ms 以内に続き、構成（`Shape`：項目の数・種類・役割・条件、識別条件の数、グループ）が同じ間は 1 回分にまとめる。未保存の印を立てずに行う追従（改名に合わせた参照の付け替え）は `SyncUndo` でいまの内容に含める。`SetClean` が保存時点の `Key` を覚え、そこまで戻ると未保存の印を消す。`Reload` は積んだ内容を捨てる。キーは部品のトンネルの `KeyDown` で受け、確定するまで定義に反映しない欄（`LocalUndoClass` の印）では欄自身の取り消しに任せる。戻したあとは、開いていた「項目の中身」や入力していた表の欄を、同じ位置の項目で開き直す（`RestoreEditingPlace`）。

## サポート採取の扱い

- 標準の `capture-support.bat` はパケット用の netsh を優先し、条件が整う場合だけ Pktmon を使用する。EXE 照合用は別に試みる。個別の netsh バッチは EXE 照合を保証しない。
- 採取が強制終了された場合、担当者は管理者ターミナルで `pktmon status`／`netsh trace show status` の出力先、または `logman query -ets` のセッション名を照合する。今回の採取が作ったものと確認できた場合だけ停止する。
- 所有者の照合には同じ機器・同じ再現のパケット原本と照合用 ETL を使う。別時刻の採取を同じ機器フォルダで混ぜない。変換結果の PID コメントは送受信元 PID の保証ではない。

## 確認方法

- `tool\test.bat` で UT と GUI スモーク、`test\run_sct.bat` で配布物上の結合試験を実行する。模擬コマンドによる試験を、管理者権限・ドライバーを使う実採取の代わりにしない。
- 解析・索引の比較は `dotnet run -c Release --project test/tools/ReplayBenchmark`。架空データを使う。画面描画、実採取、ETL 変換は測定対象外。

## 送受信イベントの向き

- Kernel の TCP/IP イベント（リアルタイムの NT Kernel Logger と、記録の Microsoft-Windows-Kernel-Network）は、TCP の受信も送信と同じ接続の組（daddr＝相手、saddr＝自PC）で記録する。UDP の受信はパケットの向き（saddr＝相手）で記録する。`WindowsTrafficEvents.Decode` は TCP 受信だけ入れ替えて、送信元・宛先をパケットの向きにそろえる。入れ替えないと自PCのアドレスが相手になり、「PC内・相手不明」の箱ができる。
- ライブ観測は受信コールバックで流れ（PID・プロトコル・送信元・宛先・向き）ごとにまとめ（`TrafficBatch`）、上限は流れの数（4,096）でかける。停止時に `map.etw.session_stats`（受信件数・欠落・OS 側の取りこぼし）を DEBUG ログに残す。
