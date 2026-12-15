# 最適化の層（Optimization）とビームサーチ

設計は [docs/design/optimization.md](../design/optimization.md)。

## やったこと
- **Balance 層を main にマージ**（PR #19）。`claude/battle-balance` のコミット 297caf5 を取り込んだ。
  衝突は docs/progress.md の索引だけだった。
- **新しい層 `Runtime/Optimization/`**（`GameMind.Optimization.asmdef`。参照は Core だけ）：
  - 探索空間 `ISearchSpace<T>`：
    - `VectorSpace`：数値の組。範囲・整数の指定つき。近傍は正規化した値へのガウス雑音で、端では折り返す。
    - `CombinationSpace`：品目ごとの枚数。合計は一定で、品目ごとに上限がある。総当たりの `EnumerateAll` つき。
    - `PermutationSpace`：順列。交叉は順序交叉（OX）。
  - アルゴリズム `IOptimizer<T>`（ask / tell）：
    - `EvolutionStrategy`（es）：`BalanceTuner` から移した CSA-ES。
    - `LocalBeamSearch`（beam）
    - `SimulatedAnnealing`（sa）
    - `GeneticAlgorithm`（ga）
    - `RandomSearch`（random）
    - 名前から作る `Optimizers.Create`。
  - 実行器 `NoisyOptimizer.Run`：
    - 回ごとの共通乱数で評価する。同じ回の重複は 1 度だけ評価する。
    - 回の最良を確かめ直す（候補ごとに 1 度）。
    - 最後に、探索に使わなかった種で測り直す。
    - 答え合わせ用の `NoisyOptimizer.Exhaustive` も用意した。
- **`BalanceTuner` を載せ替え**：
  - `NoisyOptimizer` の上で動くようにした。`TunerOptions.Algorithm`（既定 es）と `Settings` を追加した。
  - `ParameterSpace.ToVectorSpace()` を追加した。
  - 種の作り方と ES の更新式は以前と同じ。
- **手のビームサーチ（Search 層）**：
  - `BeamSearch<TState, TAction, TRules, TEval>` と `BeamSearchAgent` を追加した。
  - 相手の手の決め方：Greedy（相手にとって 1 手先が最良）、Prior、Random。
  - 共通の窓口 `ISearchAgent` を追加し、`MctsAgent` にも実装させた。
- **サンプル（`dotnet/GameMind.Samples/Optimization/`）**：
  - `BattleTeamProblem`：コマンドバトルで、無作為な相手チームへの得点率を測る問題。
  - `BattleBuildSpace`：種類・先頭・技構成を 1 つの候補にした独自の空間（`ISearchSpace` を自分で実装する例）。
- **CLI**：
  - `gamemind optimize team`：`--algorithm beam|sa|ga|random|all`、`--species-only`、`--exhaustive`。
  - `gamemind balance tune --algorithm`。
- **資料**：
  - 設計書（`GameMind-design.html` の 08 章に Optimization、全体図の説明、パッケージ構成）。
  - `docs/design/optimization.md`、CLAUDE.md の層の規則。
  - API リファレンスの再生成。Balance・Llm・Optimization のページが増えた。
  - サイト：解説ページに「数値と組み合わせの探索」の節、使い方ページに `balance`・`optimize` の節を追加した。

## 判断とその理由
- **新しい層にした**：
  - 編成・ステージの並び・AI のパラメータなど、数値の調整（Balance）以外にも用途がある。
  - ゲームの状態を知らない層なら Core だけを参照でき、Search と同じ高さに置ける。
  - Balance は Optimization を使う側にした。
- **ask / tell と実行器の分離**：
  - ゲームの最適化は「評価がぶれる・重い」ので、ぶれ対策（共通乱数・確かめ直し・測り直し）を 1 か所に集めた。
  - アルゴリズムは候補の選び方だけを持つ。
  - ビームサーチ・焼きなまし法・遺伝的アルゴリズムは、今の最良も毎回の候補に入れ直す。前の回の運の良い値で選ばないため。
- **1 回の候補数をそろえた**：どのアルゴリズムも 1 回の評価数が `Population` に近くなるよう既定値を決め、同じ設定で比べられるようにした。
  - beam：幅 = Population / 3、近傍の数 = Population / 幅 − 1。
  - sa：近傍の数 = Population − 1。
- **手のビームサーチは Search 層に別に置いた**：
  - 候補の空間の局所探索（`LocalBeamSearch`）と、局面の木の探索（`BeamSearch`）は別物。
  - 相手の応手を広く読む対戦では MCTS の方が強いので、MCTS の置き換えではなく選択肢にした（`ISearchAgent`）。
- **編成の問題は技構成まで含めた**：種類だけ（既定の表で 20 通り）では、どのアルゴリズムも数十回の評価で総当たりと同じ答えに届き、比較にならない。
  そこで先頭と技構成を足して約 40 万通りにした。

## テスト結果
- `cd dotnet && dotnet test GameMind.sln -c Release`：全件合格（件数は下の「最終確認」）。追加したテストは次のとおり。
  - `Optimization/OptimizationTests.cs`：
    - 空間の不変条件（標本・近傍・交叉）、総当たりの列挙、品目の並びの往復、整数の項目と端の扱い。
    - 雑音のある組み合わせ問題で beam・sa・ga が最適かその隣に届き、random も大きく改善すること。
    - 雑音のある 4 次元の問題で es・beam・sa・ga が損失を 1/10 未満にすること。
    - 実行器の性質：回の種がそろう、同じ回の重複なし、確かめ直しは 1 度、測り直しの種は探索と別、同じ種で同じ結果。
    - 出発点より良くなければ出発点のまま。名前の検査。総当たりの順位。
  - `Search/BeamSearchTests.cs`：
    - 貪欲法（幅 1）が落ちる罠をビーム（幅 2）が避ける。
    - 三目並べで即勝ちと受け（Greedy の相手）。
    - 決定的で、ルートを変えない。手番でないときは手なし。`MctsAgent` も `ISearchAgent`。
  - `Samples/BattleTeamProblemTests.cs`：編成の空間の不変条件、共通乱数（同じ種で同じ得点率）。
- 既存の Balance のテスト 19 件は、載せ替え後もそのまま合格。
- `python3 tools/unity_meta.py --check` 合格。
- **種類だけの総当たり**（`optimize team --species-only --exhaustive --confirm-games 1000`、20 通り、8 秒）：
  - 1 位：Solwing, Lunaroc, Craghorn と Lunaroc, Craghorn, Dawnback（ともに 66.2%）。
  - 最下位：Lunaroc, Galeling, Duskmoth（35.4%）。
  - `--species-only` で 6 回 × 8 候補 × 100 局の探索をすると、beam・sa・ga は 66.2%（1 位）、random は 63.0%（3 位）に届いた。
- **種類・先頭・技構成**（`optimize team --algorithm all --rounds 10 --candidate-games 100 --confirm-games 1000`。Apple M2、1 つ 7〜9 秒）：
  得点率は、探索に使わなかった種で出発点と最良を測り直した値。

  | 種 | 出発点 | beam | sa | ga | random |
  |---|---|---|---|---|---|
  | 1 | 40.9% | **71.6%** | 69.5% | 71.5% | 71.5% |
  | 2 | 39.1% | **73.5%** | 70.1% | 71.6% | 68.4% |
  | 3 | 42.6% | **71.5%** | 67.1% | 65.9% | 66.6% |
  | 4 | 41.0% | 68.2% | 71.4% | 66.7% | **72.4%** |
  | 5 | 43.6% | **72.9%** | 69.4% | 68.2% | 70.4% |
  | 平均 | 41.4% | **71.5%** | 69.5% | 68.8% | 69.9% |

  1 回の探索は、評価 80〜93 回・対局 1.4〜2.1 万局。
  beam が平均で最良で、5 回中 4 回 1 位だった。ただし random との差は 1.6 ポイントで、評価の雑音（1000 局で標準誤差 約 1.4 ポイント）と同じくらい。
  この問題では、どのアルゴリズムも出発点から約 30 ポイント上げられる、というのが確かな結論。

## 残課題
- 編成の問題は、良い編成がたくさんある（7 割前後が多い）ので、アルゴリズムの差が小さい。
  差が出るのは、良い解が少なく近傍に構造がある問題（相性の強い組み合わせ、大きなデッキ）。
  デッキ構築のサンプルを足して比べるとよい。
- 評価は順に回す（1 回の評価の中の対局は並列）。候補ごとに並列にすると、候補数の多い回が速くなる。
- 手のビームサーチは、CLI の `arena`・`explain` から選べない（今はライブラリとテストだけ）。
  `PlayerModel` が MCTS 前提なので、`ISearchAgent` で対局を回す形に広げる必要がある。
- CMA-ES（共分散の学習）、多目的（公平さと面白さを別々に）、ベイズ最適化は入れていない。
