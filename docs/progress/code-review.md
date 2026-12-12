# コード点検と修正（2026-12-12）

点検の全体（重大 3・中 6・軽微 9）は artifact「GameMind コード点検」にまとめた。各指摘の番号（H/M/L）はその artifact のもの。


## H1〜H3：やったこと
- **H1 ツリー並列が NaN で止まる**（`Search/TreeParallelMcts.cs` の `AtomicAdd`）：CAS の成否を float の `!=` ではなくビット列（`BitConverter.SingleToInt32Bits`）で判定する。以前は和が一度 NaN になると NaN != NaN が常に真で、交換が成功してもループを抜けず `Search` が戻らなかった。
- **H2 チェックポイントの保存が原子的でない**（`Training/Pipeline.cs`）：「消してから移す」をやめ、既存のファイルは `File.Replace` で差し替える（`ReplaceFile`）。書き込み後に `Flush(true)`。同じ経路を `SaveModel`（.gmm、点検の L10）にも使う。
- **H3 WDL の価値教師が端数を勝ち負けに丸める**（`Training/NetworkTrainer.cs`）：z を符号で one-hot にするのをやめ、q と同じ連続の写像 W = max(z,0)、D = 1 − |z|、L = max(−z,0) にした（`NetworkTrainer.WdlTarget`、公開）。

## H1〜H3：判断とその理由
- H1 は NaN を例外にする案もあったが、まず「止まらない」ことを優先した。単一スレッドの `Mcts` は NaN でも止まらず、挙動を揃えるため。評価器の出力の検査は点検の M4 と一緒に扱う。
- H3 の写像は ±1・0 の結果では従来と完全に同じ教師になるので、決着のつくゲーム（五目並べ・三目並べ）の学習は変わらない。変わるのは端数を返すゲーム（コマンドバトルの時間切れの HP 差など）だけで、期待値 W − L が z に一致する。
- `ReplaceFile` は netstandard2.1 の `File.Replace` を使う（Unity でも使える）。

## H1〜H3：テスト
- 追加：`TreeParallelFinishesWhenValuesBecomeNaN`（修正前のコードでは 30 秒の待ちで失敗することを確認）、`SavingOverAnExistingCheckpointReplacesItAndLeavesNoTempFile`、`WdlTargetMapsOutcomesContinuously`（6 例）、`WdlTargetMixesSearchValueAndKeepsTheExpectation`。
- `dotnet test GameMind.sln -c Release`：320 件すべて通過（main の最新に載せ替えた後）。

## H1〜H3：残課題
- （中程度・軽微は下の節で対応した）
- H3 の変更後、コマンドバトルを学習し直して強さと較正を比べていない。

## M1〜M6・L1〜L9：やったこと
- **M1 デコレータが拡張インターフェースを隠す**：`Core/RuleExtensions.cs` を追加。`IRuleExtensionSource`（包んでいる中身を返す）と `RuleExtensions.Find<T>` で、ルールそのもの → 中身の順に拡張（`IStateHasher`・`IChanceOutcomes`・`IPlayerOutcomes`・`IActionHints`・`IActionSampler`）を探す。`AdvisedRules` が実装し、`Mcts` は `Find` で拡張を探す。以前は LLM の助言で包むとグラフ探索・チャンスノードが黙って無効になった。
- **M2 ルート並列の統合で証明・難易度・Gumbel が失われる**：`RootParallelMcts` が各スレッドの `IsProven`/`ProvenValues`/`UsedGumbel` と手ごとの証明を引き継ぎ、最終手を `Mcts` と同じ順（証明済みの勝ち → 同時手番の平均方策 → Gumbel の改善方策 → 温度 → LCB/最多訪問 → 意図的なミス）で選ぶ。
- **M3 打ち切り対局の価値教師**：`SelfPlayConfig.TruncatedGames`（`Returns`＝従来どおり / `SearchValue`＝探索の値 / `Drop`＝使わない、JSON は "truncatedGames"）。
- **M4 `PolicyTemperature = 0`**：正の有限値以外は `ArgumentOutOfRangeException`。
- **M5 壊れた .gmm で巨大な割り当て**：ヘッダーの必須項目、宣言された形から求めた最小パラメーター数と残りバイト数、件数（標本・補助）とテンソルの長さを、割り当ての前に確かめる。失敗は `ModelFormatException`。
- **M6 LLM キャッシュがクライアント側の設定を区別しない**：`ILlmClientIdentity` を追加し、`ClaudeLlmClient` が「モデル｜effort｜fallback」を返す。`CachingLlmClient` は識別子の違う記録を使わずに送り直す（識別子のない記録と再生専用では問わない）。
- **L1** 温度での選択を `(v/maxN)^(1/t)` にして、小さな温度でのオーバーフローをなくした（`Search/FinalSelection.cs`、ルート並列と共有）。
- **L2** 木を再利用したルートにもディリクレ雑音を入れる。
- **L3** Solver・グラフ探索で、同じノードに終局と非終局の局面が来たら（乱数・隠し情報のあるゲーム）`InvalidOperationException`。展開済みのノードに終局で来た場合と、終局で証明したノードに非終局で来た場合を検出する（ベストエフォート）。
- **L4** `TreeParallelMcts.IgnoredSettings`：ツリー並列で効かない設定の名前を返す。
- **L5** 手番のプレイヤーに合法手がないとき、分かりやすい `InvalidOperationException`。
- **L6** `ReplayBuffer`：容量×標本の大きさが int を超える構成を拒み、読み込みでマスクが足りなければ `EndOfStreamException`。
- **L7** まとめ推論の自己対戦で、バッチ非対応のモデルの手番は `LockstepScheduler.Suspend`/`Resume` で一時的に抜け、他のワーカーの推論を止めない。
- **L8** `Mcts.RequestStop`（`MctsAgent` にも）。Unity の `GameMindRunner` は取り消し・`Dispose` で探索を打ち切る。
- **L9** 辺の領域の断片化：配列の末尾にあるスロットはその場で伸ばす。あわせて、同時手番の子のキーを辺の通し番号ではなく（席、スロット内の位置）で作るようにした。以前はスロットを移すと同じ共同行動が別の子になり、統計が分かれていた。
- main 由来のドキュメント警告 4 件（CS1573・CS0419）を直した。ビルドの警告は 0。

## M1〜L9：判断とその理由
- M1 は「Mcts がリフレクションで中身を探す」案もあったが、規則（Reflection を使わない）に合わせて明示のインターフェースにした。自分で実装した拡張が優先される（`AdvisedRules` 自身の `IActionSampler`）。
- M3 の既定は従来どおり `Returns`（既存の学習結果を変えないため）。
- L3 は決定的なゲームでは起きないので、既存の設定を壊さない。検出は「食い違う局面に出会えば」なので、根が先に証明されると気づかないことがある（テストは複数のシードで確かめる）。
- L9 は古い領域の再利用（空き領域の管理）まではしない。探索ごとに作り直すので漏れは 1 回の探索の中に限られ、末尾での伸長で多くの場合を防げるため。
- 点検の L6「リプレイの重みが価値の損失に効かない」は誤りだった（重みは方策だけの AWR で、設計どおり文書化されている）。L8「`busy` が volatile でない」も誤りだった（すでに volatile）。この 2 点は artifact で訂正した。
- 割り当て測定のテスト（`SearchLoopDoesNotAllocate`）は、BeginSearch が保持するルートの複製までリングから借りていて、探索中にルートの局面が書き換わっていた。L3 の検査がこれを見つけたので、ルートの複製は借りないように直した。

## M1〜L9：テスト
- 追加：`SearchRobustnessTests`（11 件：M1・M2・L1〜L5・L8）、`TrainingRobustnessTests`（M3・L6・L7）、`NeuralRobustnessTests`（M4・M5）、`LlmCacheIdentityTests`（M6）、`CacheIdentityChangesWithModelAndEffort`。
- `dotnet test GameMind.sln -c Release`：342 件すべて通過。警告 0。`python3 tools/unity_meta.py --check` 通過。

## M1〜L9：残課題
- Unity の `GameMindRunner` の変更は dotnet のビルドに入らないため、Unity エディターでのコンパイルを確かめていない（CI にも Unity のジョブはない。差分は目で確認した）。
- L9 の古い辺の領域は再利用していない。
