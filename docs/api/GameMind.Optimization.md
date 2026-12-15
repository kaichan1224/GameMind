# GameMind.Optimization

[← index](README.md)

<a id="combinationspace"></a>
## class CombinationSpace

品目の組み合わせの空間：N 種類の品目から、合計 `Optimization.CombinationSpace.Size` 個を、品目ごとの上限の枚数まで選ぶ （パーティの編成、デッキ、装備の組み合わせなど）。 候補は `int[]`（長さ N、品目ごとの枚数、合計は `Optimization.CombinationSpace.Size`）。順番は区別しない。近傍は「1 枚抜いて別の品目を 1 枚入れる」入れ替えを、strength に比例した回数（1 回以上）行う。

| メンバー | 説明 |
| --- | --- |
| `CombinationSpace(int itemCount, int size, int maxCopies = 1, IReadOnlyList<string> names = null, int[] initial = null)` |  |
| `CombinationSpace(int[] maxCopies, int size, IReadOnlyList<string> names = null, int[] initial = null)` |  |
| `int[] Initial { get; }` |  |
| `int ItemCount { get; }` | 品目の種類の数。 |
| `int Size { get; }` | 選ぶ合計の数。 |
| `int[] Crossover(int[] a, int[] b, IRng rng)` | 両親に共通の枚数を残し、残りを両親のどちらかにある品目から、それでも足りなければ全体から埋める。 |
| `string Describe(int[] candidate)` |  |
| `List<int[]> EnumerateAll(int limit = 100000)` | すべての組み合わせを列挙する（番号の辞書順）。limit を超えるなら例外（総当たりの答え合わせ用。数が多い空間では使わない）。 |
| `int[] FromItems(IReadOnlyList<int> items)` | 品目の番号の並びを枚数の組にする（条件を満たさなければ例外）。 |
| `bool IsValid(int[] counts)` | 枚数の組が、長さ・上限・合計の条件を満たすか。 |
| `string Key(int[] candidate)` |  |
| `int MaxCopies(int item)` | 品目 i の上限の枚数。 |
| `string Name(int item)` | 品目 i の名前。 |
| `int[] Neighbor(int[] candidate, double strength, IRng rng)` |  |
| `int[] Sample(IRng rng)` |  |
| `int[] ToItems(int[] counts)` | 枚数の組を、品目の番号の並び（枚数ぶん繰り返す、番号の小さい順）にする。 |

<a id="delegateobjective-t"></a>
## class DelegateObjective<T>

関数から作る目的関数。

| メンバー | 説明 |
| --- | --- |
| `DelegateObjective(Func<T, EvaluationRequest, double> evaluate)` |  |
| `double Evaluate(T candidate, EvaluationRequest request)` |  |

<a id="dimension"></a>
## class Dimension

数値の組の 1 項目（名前・範囲・出発点・整数か）。

| メンバー | 説明 |
| --- | --- |
| `Dimension(string name, double min, double max, double initial, bool isInteger = false)` |  |
| `double Initial { get; }` | 出発点。 |
| `bool IsInteger { get; }` | 整数の項目か。 |
| `double Max { get; }` | 上限。 |
| `double Min { get; }` | 下限。 |
| `string Name { get; }` | 名前。 |
| `double Clamp(double v)` | 範囲に切り詰め、整数なら四捨五入する（NaN は出発点）。 |
| `double Denormalize(double u)` | 0〜1 の値を元の尺度に戻す（切り詰めと四捨五入つき）。 |
| `double Normalize(double v)` | 値を 0〜1 に正規化する。 |

<a id="evaluationrequest"></a>
## struct EvaluationRequest

評価の依頼。

| メンバー | 説明 |
| --- | --- |
| `EvaluationRequest(int budget, ulong seed, int round, TrialKind kind)` |  |
| `int Budget { get; }` | 評価にかける量（対局数など）。 |
| `TrialKind Kind { get; }` | 評価の種類。 |
| `int Round { get; }` | 回。 |
| `ulong Seed { get; }` | 種。 |

<a id="evolutionstrategy"></a>
## class EvolutionStrategy

進化戦略（重み付き組み換えの (μ/μ_w, λ)-ES と累積ステップ幅調整 CSA）。数値の組の空間で、正規化した値（0〜1）の上で動く。 各回 λ = `Optimization.OptimizerSettings.Population` 個を平均の周りに作り、上位 μ = λ/2 個の重み付き平均に平均を動かし、 探索の幅 σ（最初は `Optimization.OptimizerSettings.Strength`、0.005〜0.5）を進み具合で調整する。

| メンバー | 説明 |
| --- | --- |
| `EvolutionStrategy(VectorSpace space, OptimizerSettings settings)` |  |
| `string Name { get; }` |  |
| `double Step { get; }` | 今の探索の幅 σ（正規化した値の標準偏差）。 |
| `void Ask(List<double[]> batch)` |  |
| `void Start(double[] initial, IRng rng)` |  |
| `void Tell(IReadOnlyList<double[]> batch, IReadOnlyList<double> losses)` |  |

<a id="geneticalgorithm-t"></a>
## class GeneticAlgorithm<T>

遺伝的アルゴリズム：集団 `Optimization.OptimizerSettings.Population` 個を毎回評価し、上位 `Optimization.OptimizerSettings.Elites` 個をそのまま残し、 残りをトーナメント選択した親の交叉（確率 `Optimization.OptimizerSettings.CrossoverRate`）と突然変異で作る。 残した上位も次の回の種で評価し直す（ぶれで偶然良く見えた個体が居座らない）。

| メンバー | 説明 |
| --- | --- |
| `GeneticAlgorithm(ISearchSpace<T> space, OptimizerSettings settings)` |  |
| `string Name { get; }` |  |
| `double Step { get; }` |  |
| `void Ask(List<T> batch)` |  |
| `void Start(T initial, IRng rng)` |  |
| `void Tell(IReadOnlyList<T> batch, IReadOnlyList<double> losses)` |  |

<a id="iobjective-t"></a>
## interface IObjective<T>

目的関数（小さいほど良い）。ゲームなら、候補で対局させて指標から損失を作る。 評価は結果がぶれてよい（ぶれは `Optimization.NoisyOptimizer` が共通乱数・確かめ直し・測り直しで抑える）。

| メンバー | 説明 |
| --- | --- |
| `double Evaluate(T candidate, EvaluationRequest request)` | 候補 candidate を request の量と種で評価し、損失を返す（NaN は不可）。 |

<a id="ioptimizer-t"></a>
## interface IOptimizer<T>

最適化のアルゴリズム（ask / tell 形式）。`Optimization.IOptimizer.Ask` で 1 回分の候補を出し、評価の結果を `Optimization.IOptimizer.Tell` で受け取る。 評価のしかた（対局数・種・確かめ直し）は `Optimization.NoisyOptimizer` が決めるので、アルゴリズムは候補の選び方だけを持つ。 1 回分の候補は同じ種で評価される（共通乱数）。今の最良（現職）を比べ直したいアルゴリズムは、それも候補に含めて出す。

| メンバー | 説明 |
| --- | --- |
| `string Name { get; }` | アルゴリズムの名前（`Optimization.Optimizers` の名前）。 |
| `double Step { get; }` | 探索の幅・温度など、今の状態を表す 1 つの数（途中経過の表示用）。 |
| `void Ask(List<T> batch)` | 次に評価する候補を batch に足す（1 つ以上）。 |
| `void Start(T initial, IRng rng)` | 出発点 initial から始める。rng はこのアルゴリズム専用。 |
| `void Tell(IReadOnlyList<T> batch, IReadOnlyList<double> losses)` | 直前の `Optimization.IOptimizer.Ask` の候補の損失（小さいほど良い、batch と同じ並び）を受け取る。 |

<a id="isearchspace-t"></a>
## interface ISearchSpace<T>

探索する候補の空間。最適化のアルゴリズムは、この操作だけを使って候補を作る。 候補 T は値として扱う（作った候補を後から書き換えない）。`Optimization.ISearchSpace.Neighbor` と `Optimization.ISearchSpace.Crossover` は新しい候補を返す。用意している空間：数値の組（`Optimization.VectorSpace`）、品目の組み合わせ（`Optimization.CombinationSpace`）、 並び順（`Optimization.PermutationSpace`）。自分のゲームの構造（デッキ＋技構成など）は、このインターフェースを実装して表す。

| メンバー | 説明 |
| --- | --- |
| `T Initial { get; }` | 出発点（今の値・今の編成）。最適化の結果はこれと比べる。 |
| `T Crossover(T a, T b, IRng rng)` | 2 つの候補の性質を受け継いだ候補を作る（交叉）。 |
| `string Describe(T candidate)` | 候補を人が読める形にする（結果の表示用）。 |
| `string Key(T candidate)` | 候補を見分けるキー（同じ候補なら同じ文字列）。同じ候補を何度も評価しないために使う。 |
| `T Neighbor(T candidate, double strength, IRng rng)` | candidate の近くの候補を作る。strength（0〜1）が大きいほど遠くまで動かす（数値なら正規化した幅、組み合わせなら入れ替える数）。 candidate と同じ候補を返してもよいが、なるべく違う候補を返す。 |
| `T Sample(IRng rng)` | 空間から一様に近い形で候補を 1 つ選ぶ。 |

<a id="localbeamsearch-t"></a>
## class LocalBeamSearch<T>

局所ビームサーチ：上位 `Optimization.OptimizerSettings.BeamWidth` 個の候補を残し、それぞれから `Optimization.OptimizerSettings.Expansions` 個の近傍を作って、残した候補と一緒に同じ種で比べ、また上位を残す。 最初の回は出発点とその近傍から始める。近傍の幅は毎回 `Optimization.OptimizerSettings.StrengthDecay` 倍に狭める。

| メンバー | 説明 |
| --- | --- |
| `LocalBeamSearch(ISearchSpace<T> space, OptimizerSettings settings)` |  |
| `int Expansions { get; }` | 候補 1 つから作る近傍の数。 |
| `string Name { get; }` |  |
| `double Step { get; }` | 今の近傍の幅。 |
| `int Width { get; }` | 残す候補の数。 |
| `void Ask(List<T> batch)` |  |
| `void Start(T initial, IRng rng)` |  |
| `void Tell(IReadOnlyList<T> batch, IReadOnlyList<double> losses)` |  |

<a id="noisyoptimizer"></a>
## static class NoisyOptimizer

結果がぶれる目的関数（対局のシミュレーション）を、アルゴリズムを差し替えて最適化する。 1 回分の候補は同じ種（共通乱数）で `Optimization.OptimizationOptions.Budget` ずつ評価する。同じ回の同じ候補は 1 度だけ評価する。各回の最良の候補を、出発点と同じ種で `Optimization.OptimizationOptions.ConfirmBudget` かけて確かめ直し、出発点・これまでの最良と比べる （偶然良く見えた候補を採らないため）。確かめ直しは候補ごとに 1 度だけ。最後に、出発点と最良の候補を、探索にも確かめ直しにも使わなかった種で測り直す（選択の偏りの確認）。 評価は順に行う（目的関数の中で並列にしてよい）。種の作り方は `Optimization.SeedMix.Mix`：回 r は (Seed, r)、確かめ直しは (Seed, 0xC0F1)、 測り直しは (Seed, 0x40D0)、アルゴリズムの乱数は (Seed, 0x7E57)。

| メンバー | 説明 |
| --- | --- |
| `static List<Trial<T>> Exhaustive<T>(ISearchSpace<T> space, IEnumerable<T> candidates, IObjective<T> objective, int budget, ulong seed)` | 空間のすべての候補（candidates）を同じ種・同じ量で評価し、損失の小さい順に返す。 候補が少ない空間（全部で数十〜数百）で、アルゴリズムの答え合わせに使う。 |
| `static OptimizationResult<T> Run<T>(ISearchSpace<T> space, IOptimizer<T> optimizer, IObjective<T> objective, OptimizationOptions options = null)` | space の上で optimizer を回し、objective を小さくする候補を探す。 |

<a id="optimizationoptions"></a>
## class OptimizationOptions

最適化の回し方の設定。

| メンバー | 説明 |
| --- | --- |
| `OptimizationOptions()` |  |
| `int Budget { get; set; }` | 探索中の候補 1 つにかける量（対局数など）。 |
| `int ConfirmBudget { get; set; }` | 出発点と、各回の最良の候補を確かめ直す量（多いほど偶然の当たりを採りにくい）。 |
| `int MaxEvaluations { get; set; }` | 評価の回数の上限（0 なら上限なし）。超えたら回の区切りで止める。 |
| `Action<OptimizationProgress> Progress { get; set; }` | 途中経過を受け取る（null 可）。 |
| `int Rounds { get; set; }` | 回数（世代数）。 |
| `ulong Seed { get; set; }` | 種。同じ種・同じ設定なら同じ結果になる。 |

<a id="optimizationprogress"></a>
## class OptimizationProgress

途中経過。

| メンバー | 説明 |
| --- | --- |
| `double BestLoss { get; }` | これまでの最良の損失（確かめ直した値）。 |
| `long BudgetUsed { get; }` | ここまでに使った量（対局数など）の合計。 |
| `int Evaluations { get; }` | ここまでの評価の回数。 |
| `int Round { get; }` | 終わった回（1 から）。 |
| `double RoundBest { get; }` | この回の最良の候補の、確かめ直した損失。 |
| `int Rounds { get; }` | 回の総数。 |
| `double Step { get; }` | アルゴリズムの状態（`Optimization.IOptimizer.Step`）。 |

<a id="optimizationresult-t"></a>
## class OptimizationResult<T>

最適化の結果。

| メンバー | 説明 |
| --- | --- |
| `string Algorithm { get; }` | アルゴリズムの名前。 |
| `Trial<T> Baseline { get; }` | 出発点の評価（確かめ直しと同じ種・量）。 |
| `Trial<T> BaselineHoldout { get; }` | 出発点を、探索に使わなかった種で測り直した評価。 |
| `Trial<T> Best { get; }` | 確かめ直した損失がいちばん小さい候補（出発点より良くなければ出発点）。 |
| `Trial<T> BestHoldout { get; }` | 最良の候補を、探索に使わなかった種で測り直した評価（最良が出発点なら `Optimization.OptimizationResult.BaselineHoldout`）。 |
| `long BudgetUsed { get; }` | 使った量（対局数など）の合計（測り直しを含む）。 |
| `bool ConfirmedOnHoldout { get; }` | 探索に使わなかった種でも、最良の候補が出発点より良いか。 |
| `int Evaluations { get; }` | 評価の回数（測り直しを含む）。 |
| `bool Improved { get; }` | 出発点より良い候補が見つかったか（確かめ直した値で）。 |
| `int RoundsCompleted { get; }` | 終えた回数。 |
| `IReadOnlyList<Trial<T>> Trials { get; }` | 測り直しを除く、すべての評価（評価した順）。 |

<a id="optimizers"></a>
## static class Optimizers

名前からアルゴリズムを作る。

| メンバー | 説明 |
| --- | --- |
| `static IOptimizer<T> Create<T>(string name, ISearchSpace<T> space, OptimizerSettings settings = null)` | 名前 name のアルゴリズムを作る。知らない名前・使えない空間なら例外。 |
| `static string Describe(string name)` | 名前の説明（CLI の表示用）。 |
| `static bool Supports<T>(string name, ISearchSpace<T> space)` | 空間 space で使えるか。 |
| `static string[] Names` | 使える名前（es は数値の組の空間だけ）。 |

<a id="optimizersettings"></a>
## class OptimizerSettings

アルゴリズムの設定（使う項目はアルゴリズムによる）。

| メンバー | 説明 |
| --- | --- |
| `OptimizerSettings()` |  |
| `int BeamWidth { get; set; }` | beam：残す候補の数（0 なら `Optimization.OptimizerSettings.Population` から決める）。 |
| `double Cooling { get; set; }` | sa：1 回ごとに温度に掛ける係数。 |
| `double CrossoverRate { get; set; }` | ga：交叉する確率（残りは親の複製に突然変異だけ）。 |
| `int Elites { get; set; }` | ga：次の世代にそのまま残す上位の数。 |
| `int Expansions { get; set; }` | beam：残した候補 1 つから作る近傍の数（0 なら `Optimization.OptimizerSettings.Population` から決める）。 |
| `int Population { get; set; }` | 1 回に評価する候補の数の目安（random・ga・es の集団の大きさ。sa・beam もこれに近い数になるよう決める）。 |
| `double Strength { get; set; }` | 近傍・突然変異の強さ（0〜1。数値なら正規化した幅、組み合わせなら入れ替える割合）。es は最初の探索の幅。 |
| `double StrengthDecay { get; set; }` | beam・sa：1 回ごとに `Optimization.OptimizerSettings.Strength` に掛ける係数（1 なら一定）。 |
| `double Temperature { get; set; }` | sa：最初の温度（損失の単位）。0 以下なら最初の回の損失の差から決める。 |
| `int TournamentSize { get; set; }` | ga：トーナメント選択で比べる数。 |
| `OptimizerSettings Clone()` | 複製。 |

<a id="permutationspace"></a>
## class PermutationSpace

並び順の空間：0〜N−1 の順列（行動の順番、ステージの並び、ビルド順など）。 近傍は 2 点の入れ替えか 1 つの挿し直しを、strength に比例した回数（1 回以上）行う。交叉は順序交叉（OX）。

| メンバー | 説明 |
| --- | --- |
| `PermutationSpace(int length, IReadOnlyList<string> names = null, int[] initial = null)` |  |
| `int[] Initial { get; }` |  |
| `int Length { get; }` | 要素の数。 |
| `int[] Crossover(int[] a, int[] b, IRng rng)` | 順序交叉（OX）：a の連続した区間をそのまま残し、残りを b の順に埋める。 |
| `string Describe(int[] candidate)` |  |
| `bool IsValid(int[] order)` | 0〜N−1 をちょうど 1 回ずつ含むか。 |
| `string Key(int[] candidate)` |  |
| `int[] Neighbor(int[] candidate, double strength, IRng rng)` |  |
| `int[] Sample(IRng rng)` |  |

<a id="randomsearch-t"></a>
## class RandomSearch<T>

ランダムサーチ：毎回 `Optimization.OptimizerSettings.Population` 個を空間から選ぶ。2 回目からは今の最良も比べ直す。 ほかのアルゴリズムの比較の基準。

| メンバー | 説明 |
| --- | --- |
| `RandomSearch(ISearchSpace<T> space, OptimizerSettings settings)` |  |
| `string Name { get; }` |  |
| `double Step { get; }` |  |
| `void Ask(List<T> batch)` |  |
| `void Start(T initial, IRng rng)` |  |
| `void Tell(IReadOnlyList<T> batch, IReadOnlyList<double> losses)` |  |

<a id="seedmix"></a>
## static class SeedMix

種（シード）の混ぜ合わせ。同じ入力なら同じ値になる（SplitMix64 の仕上げ）。

| メンバー | 説明 |
| --- | --- |
| `static ulong Mix(ulong a, ulong b)` | a と b から新しい種を作る。 |

<a id="simulatedannealing-t"></a>
## class SimulatedAnnealing<T>

焼きなまし法：今の候補とその近傍を同じ種で比べ、近傍の最良が良ければ移り、悪くても確率 exp(−差 / 温度) で移る。 温度は毎回 `Optimization.OptimizerSettings.Cooling` 倍に下げる。近傍の数は Population − 1。

| メンバー | 説明 |
| --- | --- |
| `SimulatedAnnealing(ISearchSpace<T> space, OptimizerSettings settings)` |  |
| `string Name { get; }` |  |
| `double Step { get; }` | 今の温度（決まる前は NaN）。 |
| `void Ask(List<T> batch)` |  |
| `void Start(T initial, IRng rng)` |  |
| `void Tell(IReadOnlyList<T> batch, IReadOnlyList<double> losses)` |  |

<a id="trial-t"></a>
## class Trial<T>

評価 1 回の記録。

| メンバー | 説明 |
| --- | --- |
| `T Candidate { get; }` | 候補。 |
| `string Key { get; }` | 候補のキー（`Optimization.ISearchSpace.Key`）。 |
| `double Loss { get; }` | 損失。 |
| `EvaluationRequest Request { get; }` | 評価の依頼（量・種・回・種類）。 |

<a id="trialkind"></a>
## enum TrialKind

評価の種類。

| 値 | 説明 |
| --- | --- |
| `Baseline` | 出発点（確かめ直しと同じ種・回数）。 |
| `Search` | 探索中の候補（その回の種）。 |
| `Confirm` | その回の最良の候補を、出発点と同じ種・回数で確かめ直したもの。 |
| `Holdout` | 探索に使わなかった種での測り直し（選択の偏りを避ける）。 |

<a id="vectorspace"></a>
## class VectorSpace

数値の組の空間（候補は `double[]`、`Optimization.VectorSpace.Dimensions` と同じ並び）。 近傍は正規化した値（0〜1）にガウス雑音を足して作り、整数の項目は少なくとも 1 段動かす。

| メンバー | 説明 |
| --- | --- |
| `VectorSpace(IReadOnlyList<Dimension> dimensions)` |  |
| `int Count { get; }` | 項目の数。 |
| `IReadOnlyList<Dimension> Dimensions { get; }` | 項目の一覧。 |
| `double[] Initial { get; }` |  |
| `double[] Clamp(double[] values)` | 値の組を範囲に切り詰めた複製。 |
| `double[] Crossover(double[] a, double[] b, IRng rng)` | 項目ごとにどちらかの親の値を選ぶ（一様交叉）。 |
| `double[] Denormalize(double[] normalized)` | 0〜1 の値の組を元の尺度に戻す。 |
| `string Describe(double[] candidate)` |  |
| `string Key(double[] candidate)` |  |
| `double[] Neighbor(double[] candidate, double strength, IRng rng)` | 各項目を確率 max(1/項目数, 0.5) で選び（少なくとも 1 つ）、正規化した値に標準偏差 strength のガウス雑音を足す （範囲の端では折り返す）。整数の項目で値が変わらなければ ±1 動かす。それでも元と同じなら、選んだ 1 項目を端から内側へ動かす。 |
| `double[] Normalize(double[] values)` | 値の組を 0〜1 に正規化する。 |
| `double[] Sample(IRng rng)` |  |

