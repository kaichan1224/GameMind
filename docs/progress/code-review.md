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
- 点検の中程度 6 件・軽微 9 件（`AdvisedRules` が拡張インターフェースを隠す、ルート並列の統合で証明と難易度が失われる、打ち切り対局の価値教師、`PolicyTemperature = 0` など）。
- H3 の変更後、コマンドバトルを学習し直して強さと較正を比べていない。
