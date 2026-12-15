# バトルのバランス調整と面白さ（Balance 層）

調査のまとめ（artifact「バトルのバランスと面白さ」）の計画 P1〜P5 を実装した。AI どうしの対局で公平さと面白さを数え、ゲームの数値を自動で調整し、説明し、Claude に案を出させて対局で確かめる。

## やったこと

### データを調整できるようにする（コマンドバトル）
- `BattleTable`（`Samples~/CommandBattle/Logic/BattleData.cs`）：技・種類・相性の倍率を 1 つの表にした。`With(key, value)` は書き換えたコピーを返す（範囲に丸める）。キーは `move.HeavyBlow.power` / `species.Craghorn.hp` / `rule.superEffective`。`Diff` で差分。
- `BattleState.Table` に表を持たせ、ルール・評価器・貪欲ボット・推測モデルが表を引く。既定の表は従来の `BattleData` と同じ値（既存のテスト・Unity サンプルはそのまま動く）。
- `BattleTableJson`（`dotnet/GameMind.Samples/Training/BattleBalance.cs`）：表の書き出しと読み込み。読み込みは名前で項目を探して数値だけを書き換える。`{"overrides": {...}}` でキーを直接指定もできる。`BattleGame.Configure` の `data` でも読める（`--settings`）。
- `BattleBalance`：コマンドバトルの調整の対象（数値 52 個。威力・ステータスは今の値の 50〜150%、命中 0.5〜1、優先度 0〜2、倍率は妥当な範囲）。

### P1 バランスのレポート（`Runtime/Balance`、新しい層）
- `BalanceSimulator`：AI どうしの対局を並列で回す。対局 i の乱数の種は (種, i) から決まり、スレッド数で結果が変わらない（共通乱数：数値を変えた案どうしを同じ種で比べられる）。
- `BalanceReport`：席・選択肢（コマンドバトルでは種類）の得点と Wilson 区間、Bradley–Terry の強さ（Elo）、選択肢の相性行列とナッシュ均衡（RM+）・循環の割合、行動の使用率、面白さ（勝率の推移から：逆転の回数、劣勢からの勝ち、揺れ、不確かさ、勝負が決まる位置、考える余地のない手番、最善と次善の差、手数、洗練度 GR）、強い AI 対弱い AI の得点（腕前の差）。しきい値（`BalanceThresholds`）で問題点を挙げる。

### P2 目的関数と自動調整
- `BalanceObjective`：選択肢・席の得点のずれ、相性の目標、指標の下限・上限、変更の小ささを重みつきで足す。JSON でも書ける。
- `BalanceTuner`：正規化した空間での (μ/μ_w,λ)-ES（歩幅の自動調整）。世代内の候補は同じ種で比べ、世代の最良は多めの対局で確かめ直す。最後に**調整に使わなかった種**で今の値と最良案を測り直す（`BaselineHoldout` / `BestHoldout` / `ConfirmedOnHoldout`）。

### P3 探索と説明
- `BalanceExplorer`：感度（数値を ±割合）、境界（指標がしきい値をまたぐ値を二分探索）、MAP-Elites（2 つの指標の格子ごとに良い案を集め、性格の違う案を並べる）、案の比較。
- `BalanceSurrogate`：調整中に測った案から 2 次の代理モデルを当てはめ、Shapley 値で「どの数値の変更が効いたか」を出す（Explainability の `ShapleyValues`）。

### P4 接戦を狙う AI・適応する難易度（Search）
- `SearchConfig.TargetWinRate`：選んだ手の推定勝率が目標を上回るとき、十分に読んだ手（訪問が最大の `PlausibleVisitFraction` 以上、同時手番は混合戦略の重みで判定）の中から推定勝率が目標にいちばん近い手を選ぶ。負けが証明された手は選ばない。最善手が目標を下回るときは最善手（わざと負けない）。自己対戦・Reanalyse では無効にする。
- `Difficulty.Rival`（400 回、目標 0.6）、`AdaptiveDifficulty`（プレイヤーの得点の移動平均で強さを上下）。

### P5 Claude による調整案
- `LlmBalanceAdvisor`（Llm 層）：レポート・調整できる数値・感度を事実の JSON にし、構造化出力のスキーマつきで要求を作る。応答は範囲に丸め、知らない数値は警告して捨てる。
- CLI は API を呼ばない：`balance advise --prompt-out` で要求を書き、応答を `--answer` で読んで、今の値と同じ種で対局させて比べる。

### CLI
`gamemind balance data|report|tune|sensitivity|boundary|explore|advise`（`dotnet/GameMind.Cli/BalanceCommand.cs`）。battle 以外のゲームは `PlainBalanceSubject`（数値なし）でレポートだけ出せる。

## 判断とその理由
- **新しい層 Balance**（Training / Explainability の上、Llm の下）：対局（Search）・Shapley（Explainability）を使い、LLM の案は Balance の型を受け取るため。CLAUDE.md の層の行を更新した。
- **GameRunner を使わず軽い対局を自前で回す**：`RecordedSample` はエンコーダの入力を作り、全探索の手だけを記録するので、数千局を回す集計には重い。
- **表を状態に持たせる**（静的データを書き換えない）：並列の対局で別々の表を使えるようにするため。既定の表は共有の読み取り専用。
- **調整の結果は別の種で測り直す**：同じ種で最良を選ぶと、その種の上では良く見える（選択の偏り）。最初の試行では「選択肢の偏り 10.5% → 3.5%」と出たが、別の種で測ると改善が小さかったので、検証を必須にし、表示も別の種の数値にした。候補の対局数の既定も 120 → 400 に増やした。
- **均衡の相性行列は 0.5 へ寄せる**（仮想 20 局）：件数の少ないマスの雑音で、ナッシュ均衡が 1 つの選択肢に偏って「均衡で使われる選択肢が 1/6」と出続けたため。偏りが有意な選択肢がないときはこの問題を出さない。
- **使われない行動の検出は既定で無効**：五目並べのようなマスの行動では意味がない（45 件の誤検出が出た）。battle では有効、`--dead-actions` で切り替え。
- **TargetWinRate は同時手番にも効かせる**：コマンドバトルは同時手番なので、最初の実装（同時手番を除外）では効果がなかった（得点 73.2% → 72.6%）。混合戦略の重みで候補を絞るようにした。

## 実測（コマンドバトル、ヒューリスティック評価器、1 手 100 回）
- `balance report --games 200 --sims 100 --skill 60`：0.6 秒。Craghorn が強すぎる（得点 58.5%）。腕前の差 66.7%（Elo +120）。
- `balance tune --params 'species.*.hp,species.*.speed' --range 0.3 --games 2000 --candidate-games 400`（10 世代 × 10 候補、46 秒）：別の種で測り直すと、選択肢の得点の最大のずれは 9.7% → 5.8%、Craghorn は 59.7% → 53.0%。逆転・勝負が決まる位置はほぼ変わらない。いちばん効いたのは Craghorn の HP 120 → 97（Shapley -0.123）。Galeling は 44〜45% のまま残った（HP・素早さだけでは足りない。技の威力を対象に含めるのが次の候補）。
- `balance boundary --param species.Craghorn.hp --metric option:Craghorn --threshold 0.55`：境界はおよそ HP 97。
- `balance sensitivity`（Craghorn と Heavy Blow）：Craghorn の防御・攻撃・HP がどれも Craghorn の得点を上げ、素早さは効かない（いちばん遅く、±10% では順番が変わらない）。Heavy Blow の威力を上げると逆転が増える（+0.068）。
- 接戦を狙う AI（弱い AI と 1000 局）：

| AI | 弱い AI からの得点 | 逆転の回数 | 劣勢からの勝ち |
|---|---|---|---|
| 強い AI（最善手） | 73.2% | 0.72 | 11.1% |
| `--target 0.6` | 60.7% | 1.17 | 27.2% |
| `--target 0.5` | 53.0% | 1.62 | 24.7% |

目標の勝率に近づき、逆転と劣勢からの勝ちが増えた（強さを落としても、ランダムに間違えるのではなく「まだ勝負になる手」を選ぶ）。

## テスト
`cd dotnet && dotnet test GameMind.sln -c Release`：339 件すべて合格。追加は `dotnet/GameMind.Tests/Balance/` の 19 件：
- 数値の空間の選択・展開・丸め、統計の関数（Wilson、じゃんけんの均衡・循環、Bradley–Terry）。
- 強さが偏った小さな対戦（テスト内の `DuelGame`）で、強すぎる選択肢の検出、スレッド数によらない結果、調整で偏りが別の種でも減ること、代理モデルの説明、感度・境界・MAP-Elites・比較、`TargetWinRate` で得点が下がること、`AdaptiveDifficulty`。
- `BattleTable` の書き換え・JSON の往復・overrides・不正な入力、`Configure`、LLM の案の解析（範囲への丸め・知らない数値）、CLI（data / report / tune / advise、battle 以外のゲーム、不正な操作）。

`python3 tools/unity_meta.py --check`：合格（.meta を 12 個追加）。Unity の asmdef（Unity・Unity.Tests）に Balance を追加した。

## 残課題
- Unity 上での確認はしていない（EditMode テストは追加していない。Balance は Unity に依存しない）。
- Galeling の弱さは HP・素早さの範囲では直りきらない。技（Gale Slash の威力など）を含めた調整と、MAP-Elites の案を人が見比べる UI が次の候補。
- 腕前の差（スキルの深さ）を目的関数に入れると、1 案あたり弱い AI との対局が増えて遅い。今は `--skill` でレポートに出すだけ。
- 評価器はヒューリスティック。学習済みモデルで回すと AI の強さに近いバランスになるが、1 局が重い（`--model` は未対応）。
- `TargetWinRate` は勝率の推定が正確なほど効く。ロールアウトの雑音が大きいゲームでは目標からずれる。
