# GameMind

[← index](README.md)

<a id="actionbuffer-t"></a>
## class ActionBuffer<T>

探索のホットパスで使い回す可変長バッファ。`System.Collections.Generic.List` と違い、 要素への ref アクセスと Span 化ができ、Clear しても容量を保つ。 合法手・アクティブプレイヤーなどの受け渡しに使う。

| メンバー | 説明 |
| --- | --- |
| `ActionBuffer(int capacity = 16)` |  |
| `int Capacity { get; }` | 確保済みの容量。 |
| `int Count { get; }` | 要素数。 |
| `void Add(T item)` | 末尾に追加する。容量が足りないときだけ配列を拡張する。 |
| `ReadOnlySpan<T> AsReadOnlySpan()` |  |
| `Span<T> AsSpan()` |  |
| `void Clear()` | 要素数を 0 にする（容量は保つ）。 |
| `void CopyFrom(ActionBuffer<T> other)` | 他のバッファの内容で置き換える。 |
| `void EnsureCapacity(int capacity)` | 少なくとも capacity 個を割り当てなしで保持できるようにする。 |
| `int IndexOf(T item)` | 等価な要素の位置。見つからなければ -1。 |
| `void Truncate(int newCount)` | 先頭の newCount 個だけを残す（容量は保つ）。newCount が要素数以上なら何もしない。 |

<a id="actionstats-taction"></a>
## struct ActionStats<TAction>

ルートでのある行動の統計。

| メンバー | 説明 |
| --- | --- |
| `ActionStats(TAction action, int visits, float meanValue, float prior)` |  |
| `ActionStats(TAction action, int visits, float meanValue, float prior, float improvedPolicy, ProofStatus proof)` |  |
| `ActionStats(TAction action, int visits, float meanValue, float prior, float improvedPolicy, ProofStatus proof, float valueStdError)` | 標準誤差つきで作る（valueStdError は平均価値の標準誤差、求められなければ NaN）。 |
| `TAction Action { get; }` |  |
| `float ImprovedPolicy { get; }` | 探索による改善方策（合計 1）。Gumbel 有効時は softmax(logits + σ(completed Q))、 同時手番の Regret Matching では平均方策、それ以外は訪問回数の分布。学習の方策教師に使う。 |
| `float MeanValue { get; }` | この手を選んだプレイヤーから見た平均価値 [-1, 1]。未訪問なら 0。 |
| `IReadOnlyList<ChanceOutcomeStats> Outcomes { get; }` | この手の直後の乱数の結果（グループ）ごとの確率と価値（確率の高い順）。明示チャンスノード（`SearchConfig.UseChanceNodes`）を使い、 ルールが `IChanceOutcomes` を実装したときだけ、ルートの視点プレイヤーの手に付く。結果が 1 通りなら null。 |
| `float Prior { get; }` | 評価器が与えた事前確率（正規化済み）。 |
| `ProofStatus Proof { get; }` | MCTS-Solver による、この手を選んだプレイヤーから見た証明済みの結果。 |
| `float ValueStdError { get; }` | `ActionStats.MeanValue` の標準誤差（シミュレーションごとの価値の標本標準偏差 ÷ √訪問回数）。 訪問が 2 回未満か、探索が求めていなければ NaN。MCTS のシミュレーションは独立ではない（方策が途中で変わる）ので目安の値。 |
| `int Visits { get; }` | この手が探索された回数。 |
| `float WinRate { get; }` | 価値を勝率 [0, 1] に換算した値。 |
| `float WinRateStdError { get; }` | `ActionStats.WinRate` の標準誤差（`ActionStats.ValueStdError` の半分。求められなければ NaN）。 |
| `static float StdError(double sum, double sumSquares, int visits)` | value の和・2 乗の和・回数から標準誤差を求める（2 回未満なら NaN）。 |
| `ActionStats<TAction> WithOutcomes(IReadOnlyList<ChanceOutcomeStats> outcomes)` | 結果別の統計を付けた複製を返す。 |

<a id="adaptivedifficulty"></a>
## class AdaptiveDifficulty

勝敗に合わせて難易度を動かす（動的難易度調整）。プレイヤーの得点（勝ち 1・引き分け 0.5・負け 0）を `AdaptiveDifficulty.Record` で渡すと、 プレイヤーの得点が `AdaptiveDifficulty.DesiredPlayerScore` に近づくように強さの水準 `AdaptiveDifficulty.Level`（0〜1）を上下させる。 水準が低いうちは「接戦を狙う」（`Difficulty.TargetWinRate`）で手を緩め、上がるほど読みを増やして目標を外す。 時刻や乱数を使わないので、同じ記録からは同じ難易度になる。

| メンバー | 説明 |
| --- | --- |
| `AdaptiveDifficulty(float desiredPlayerScore = 0.5f, float initialLevel = 0.5f, float learningRate = 0.15f)` |  |
| `float DesiredPlayerScore { get; }` | プレイヤーに取ってほしい得点。 |
| `int GamesRecorded { get; }` | 記録した対局数。 |
| `float LearningRate { get; }` | 1 局あたりの水準の動きやすさ。 |
| `float Level { get; }` | 強さの水準（0 = いちばん易しい、1 = いちばん強い）。 |
| `int MaxSimulations { get; set; }` | 強い側のシミュレーション回数。 |
| `int MinSimulations { get; set; }` | 易しい側のシミュレーション回数。 |
| `float RecentPlayerScore { get; }` | 最近のプレイヤーの得点（指数移動平均）。 |
| `Difficulty Current()` | 今の水準の難易度。 |
| `void Record(float playerScore)` | 1 局の結果（プレイヤーの得点 0〜1）を記録し、水準を動かす。 |

<a id="batchingevaluator-tstate-taction"></a>
## class BatchingEvaluator<TState, TAction>

複数スレッドからの評価要求をまとめて 1 回の `IBatchEvaluator.EvaluateBatch` にする評価キュー。 並列探索の各スレッドはこれを普通の `IEvaluator` として使い、呼び出しは結果が出るまで待つ。 要求が `BatchingEvaluator.BatchSize` 件たまるか、最初の要求から `BatchingEvaluator.MaxWaitMilliseconds` が過ぎたら、 その時点の要求をまとめて推論する（推論は待っていたスレッドの 1 つが行う。専用スレッドは作らない）。 中の評価器は同時に 1 つのスレッドからしか呼ばれない。定常状態では割り当てをしない。

| メンバー | 説明 |
| --- | --- |
| `BatchingEvaluator(IBatchEvaluator<TState, TAction> inner, int batchSize, int maxWaitMilliseconds = 2)` |  |
| `long BatchCount { get; }` | これまでに行った推論の回数（診断用）。 |
| `int BatchSize { get; }` | まとめる件数。 |
| `int MaxWaitMilliseconds { get; }` | 最初の要求からの最大待ち時間（ミリ秒）。 |
| `void Evaluate(TState state, EvaluationContext<TAction> context, IRng rng)` |  |

<a id="beamopponentmodel"></a>
## enum BeamOpponentModel

ビームサーチで、自分以外のプレイヤーの手をどう決めるか。

| 値 | 説明 |
| --- | --- |
| `Greedy` | 相手は 1 手先を読んで、相手にとって評価がいちばん良い手を選ぶ（1 人ずつ手番が回る局面）。 自分と同時に行動する局面では `BeamOpponentModel.Prior` と同じ。 |
| `Prior` | 相手は評価器の事前確率がいちばん高い手を選ぶ（評価 1 回で済む）。 |
| `Random` | 相手は一様ランダムに選ぶ。 |

<a id="beamsearch-tstate-taction-trules-teval"></a>
## class BeamSearch<TState, TAction, TRules, TEval>

ビームサーチ：自分の手で枝分かれし、各深さで評価器の価値の高い上位 `BeamSearchConfig.Width` 局面だけを残して読み進める。 相手の手は `BeamSearchConfig.Opponents` で 1 つに決める。 向いているもの：1 人用のパズル、1 ターンに自分が何回も行動するゲーム（カードを続けて出す、コンボの順番）、評価器が強く読みを浅くしたいとき。 相手の応手を広く読む必要がある対戦では MCTS の方が強い（`ISearchAgent` で比べられる）。隠し情報は探索の最初に 1 度だけ決定化する。偶然の結果は、同じ深さの兄弟局面で同じ乱数を使う（手の違いだけを比べる）。 局面の複製を作るので、MCTS と違って探索中に割り当てがある。

| メンバー | 説明 |
| --- | --- |
| `BeamSearch(TRules rules, TEval evaluator, BeamSearchConfig config = null)` |  |
| `BeamSearchConfig Config { get; }` | 設定。 |
| `SearchResult<TAction> Search(TState root, int player, ulong seed)` | player の視点で root から探索する。root は変更しない。 |

<a id="beamsearchagent-tstate-taction"></a>
## class BeamSearchAgent<TState, TAction>

インターフェース経由でルールと評価器を受け取る、ビームサーチのエージェント。

| メンバー | 説明 |
| --- | --- |
| `BeamSearchAgent(IGameRules<TState, TAction> rules, IEvaluator<TState, TAction> evaluator, BeamSearchConfig config = null)` |  |
| `BeamSearchConfig Config { get; }` | 設定。 |
| `SearchResult<TAction> Search(TState state, int player, ulong seed = 0)` |  |

<a id="beamsearchconfig"></a>
## class BeamSearchConfig

ビームサーチの設定。

| メンバー | 説明 |
| --- | --- |
| `BeamSearchConfig()` |  |
| `int Depth { get; set; }` | 読む深さ（局面を進める回数。同時手番の 1 回も 1 と数える）。 |
| `int MaxEvaluations { get; set; }` | 評価の回数の上限（0 なら上限なし）。超えたらその深さで打ち切る。 |
| `BeamOpponentModel Opponents { get; set; }` | 相手の手の決め方。 |
| `int Width { get; set; }` | 各深さで残す局面の数（ビーム幅）。1 なら貪欲法。 |
| `BeamSearchConfig Clone()` | 複製。 |

<a id="chanceoutcome"></a>
## struct ChanceOutcome

チャンス（乱数）結果の 1 つ。`ChanceOutcome.Key` はゲームが決める識別子で、同じ共同行動に対して 同じ結果なら同じ値を返す。似た結果をまとめた「グループ」を 1 つの結果として返してよい。

| メンバー | 説明 |
| --- | --- |
| `ChanceOutcome(int key, float probability)` |  |
| `int Key { get; }` | 結果（またはグループ）の識別子。 |
| `float Probability { get; }` | この結果が起こる確率。全結果の合計は 1。 |

<a id="chanceoutcomestats"></a>
## struct ChanceOutcomeStats

ある手の直後の乱数の結果（グループ）1 つの統計。

| メンバー | 説明 |
| --- | --- |
| `ChanceOutcomeStats(int outcome, float probability, int visits, float meanValue)` |  |
| `float MeanValue { get; }` | この結果のあとの、手を選んだプレイヤーから見た平均価値 [-1, 1]（未訪問なら NaN）。 |
| `int Outcome { get; }` | 結果の識別子（`IPlayerChanceOutcomes` があればプレイヤー自身の結果のグループ）。 |
| `float Probability { get; }` | この結果が起こる確率（同時手番なら相手の手の訪問の割合で重みづけ）。 |
| `int Visits { get; }` | この結果のあとを探索した回数。 |
| `float WinRate { get; }` | この結果のあとの推定勝率 [0, 1]（未訪問なら NaN）。 |

<a id="difficulty"></a>
## class Difficulty

難易度：シミュレーション数・最終手の温度・方策ノイズ・意図的なミス率を 1 つにまとめた設定（FR-12）。 `Difficulty.ApplyTo` で `SearchConfig` に反映する。強さはまず探索回数で、 「人間らしい揺らぎ」は温度とノイズで、「たまのうっかり」はミス率で調整する。

| メンバー | 説明 |
| --- | --- |
| `Difficulty()` |  |
| `Difficulty Beginner { get; }` | 初心者向け：ほとんど読まず、よく間違える。 |
| `Difficulty Easy { get; }` | 易しい。 |
| `Difficulty Expert { get; }` | 最強（読みの量だけ増やす）。 |
| `Difficulty Hard { get; }` | 難しい。 |
| `float MistakeRate { get; set; }` | 最善手以外を選ぶ意図的なミスの確率。 |
| `Difficulty Normal { get; }` | 普通。 |
| `float PolicyNoise { get; set; }` | ルートの事前確率に混ぜる Dirichlet ノイズの割合（読み筋のばらつき）。 |
| `Difficulty Rival { get; }` | 好敵手：よく読むが、勝ちすぎそうなら推定勝率 60% 前後の手を選び、終盤まで勝負を残す。 |
| `int Simulations { get; set; }` | 1 手あたりのシミュレーション回数。 |
| `float? TargetWinRate { get; set; }` | 接戦を狙う目標の推定勝率（null なら狙わない）。勝ちすぎそうな局面では、十分に読んだ手の中から推定勝率が目標に近い手を選ぶ （`SearchConfig.TargetWinRate`）。意図的なミスと違い、悪手を選ばずに手を緩めるので手加減が見えにくい。 |
| `float Temperature { get; set; }` | 最終手の温度（0 なら常に最善手、1 なら訪問回数に比例）。 |
| `void ApplyTo(SearchConfig config)` | config に難易度を反映する（予算・温度・ノイズ・ミス率を上書きする）。 |
| `SearchConfig CreateConfig(SearchConfig template = null)` | 難易度を反映した新しい設定を作る。 |

<a id="encodershape"></a>
## struct EncoderShape

状態エンコーダの出力の形。ネットワークの入力層の形と、.gmm の互換性の指紋に使う。 Tokens では、先頭 GridHeight × GridWidth 個のトークンを盤面のマス（行優先）として 2 次元位置埋め込みを付け、 残りのトークン（手札・観測履歴など）には系列位置の埋め込みを付ける。GridHeight = 0 なら全トークンが系列。 観測履歴は「過去の観測 1 件 = 1 トークン」として後ろに並べ、何手前かを特徴量に含めるとよい。

| メンバー | 説明 |
| --- | --- |
| `int Channels { get; }` | Spatial のチャンネル数。 |
| `int Features { get; }` | Vector の特徴数。Spatial ではチャンネル数。 |
| `int Height { get; }` | Spatial の高さ、Tokens の格子の高さ。 |
| `EncoderShapeKind Kind { get; }` | 形の種類。 |
| `int MaxTokens { get; }` | Tokens の最大トークン数。 |
| `int Size { get; }` | Encode の書き込み先に必要な float の数。 |
| `int TokenDim { get; }` | Tokens の 1 トークンの次元。 |
| `int Width { get; }` | Spatial の幅、Tokens の格子の幅。 |
| `static EncoderShape Spatial(int channels, int height, int width)` | 高さ × 幅 × チャンネルの格子。Encode は [y, x, c] の順（チャンネルが最も内側）に書く。 |
| `static EncoderShape Tokens(int maxTokens, int tokenDim, int gridHeight = 0, int gridWidth = 0)` | 最大 maxTokens 個、各 tokenDim 次元のトークン列。gridHeight × gridWidth を指定すると、 先頭のその数のトークンに 2 次元位置埋め込みを付ける。 |
| `static EncoderShape Vector(int features)` | 長さ n のベクトル。 |

<a id="encodershapekind"></a>
## enum EncoderShapeKind

エンコーダが出力する入力の形の種類。

| 値 | 説明 |
| --- | --- |
| `Vector` | 1 本のベクトル（長さ `EncoderShape.Features`）。ResMLP 向け。 |
| `Spatial` | 高さ × 幅 × チャンネルの格子（チャンネルが最も内側、NHWC）。畳み込み ResNet 向け。 |
| `Tokens` | トークン列（最大 `EncoderShape.MaxTokens` 個、各 `EncoderShape.TokenDim` 次元）。Transformer 向け。 |

<a id="evaluationcontext-taction"></a>
## class EvaluationContext<TAction>

評価器への入出力。探索側が 1 つを使い回し、割り当てを発生させない。 入力：アクティブプレイヤーとその合法手。出力：各合法手の事前確率と全席の価値。

| メンバー | 説明 |
| --- | --- |
| `EvaluationContext(int playerCount)` |  |
| `int ActivePlayerCount { get; }` | この局面で行動するプレイヤー数。 |
| `int PlayerCount { get; }` | 席の数。 |
| `bool PriorsWritten { get; set; }` | 評価器が事前確率を書いたか。false なら一様分布として扱う。 |
| `float[] Values { get; }` | 各席の価値（[-1, 1]、席番号は絶対）。評価器が必ず書き込む。 |
| `int ActivePlayer(int k)` | k 番目のアクティブプレイヤーの席番号。 |
| `ActionBuffer<TAction> AddActivePlayer(int player)` | アクティブプレイヤーを追加し、その合法手バッファを返す（呼び出し側が合法手を詰める）。 |
| `ActionBuffer<TAction> LegalActions(int k)` | k 番目のアクティブプレイヤーの合法手。 |
| `void PrepareSlot(int k)` | 合法手を詰め終えた後に呼び、事前確率の領域を確保する。 |
| `Span<float> Priors(int k)` | k 番目のアクティブプレイヤーの事前確率（長さは合法手数）。評価器が書き込み、 書き込んだら `EvaluationContext.PriorsWritten` を true にする。合計は 1 でなくてもよい（探索側で正規化する）。 |
| `void Reset()` | 探索側が新しい局面の評価を始める前に呼ぶ。 |

<a id="finalactionselection"></a>
## enum FinalActionSelection

温度 0 のときの最終手の選び方。

| 値 | 説明 |
| --- | --- |
| `MostVisits` | 最多訪問の手（同数なら価値の高い手）。 |
| `Lcb` | 価値の信頼下限（LCB）が最大の手（Leela Chess Zero / KataGo）。訪問が少なく価値がたまたま高い手を選ぶ事故を防ぐ。 |

<a id="iactionsampler-tstate-taction"></a>
## interface IActionSampler<TState, TAction>

連続値（または非常に多い）の行動空間のための拡張インターフェース（任意）。ルールが実装する。 `SearchConfig.SampledActions` が正のとき、探索はノードを展開するたびに `IGameRules.GetLegalActions` の代わりにこれを呼び、返された有限個の候補を枝にする。 実装の約束: `IGameRules.GetLegalActions` は粗い離散化（基底の手）を返すまま残す。 ロールアウト・検査・学習（固定長の方策）はそちらを使う。候補に基底の手を含めると、離散化より悪くならない。返す手はすべて state で合法であること（探索は候補の合法性を照合しない）。乱数は rng だけを使う。同じ state・rng なら同じ候補を返す。1 つ以上返す。返さなければ探索は `IGameRules.GetLegalActions` を使う。 Progressive Widening と組み合わせると、事前確率の高い候補から少しずつ読む（Sampled MuZero と同じ考え方）。

| メンバー | 説明 |
| --- | --- |
| `void SampleActions(TState state, int player, int count, IRng rng, ActionBuffer<TAction> result)` | player の候補の手を最大 count 個 result に追加する。 |

<a id="iactionspace-taction"></a>
## interface IActionSpace<TAction>

行動と方策ヘッドの出力位置の対応。

| メンバー | 説明 |
| --- | --- |
| `int Size { get; }` | 方策ヘッドの出力数。 |
| `int ToIndex(TAction action)` | 行動の出力位置（0..Size-1）。合法手以外の位置はマスクされる。 |

<a id="ibatchevaluator-tstate-taction"></a>
## interface IBatchEvaluator<TState, TAction>

複数の葉をまとめて評価できる評価器。ニューラルネットは 1 局面ずつより、まとめて推論するほうが行列積の効率が高い。 探索側（並列探索・複数対局の自己対戦）が葉を集めて `IBatchEvaluator.EvaluateBatch` を呼ぶ。

| メンバー | 説明 |
| --- | --- |
| `int MaxBatchSize { get; }` | 1 回の `IBatchEvaluator.EvaluateBatch` に渡せる最大の局面数。 |
| `void EvaluateBatch(TState[] states, EvaluationContext<TAction>[] contexts, int count, IRng rng)` | states[0..count) をまとめて評価し、contexts[i] に結果を書く。各 context は `IEvaluator.Evaluate` と同じく、 呼び出し側が Reset・AddActivePlayer・PrepareSlot を済ませておく。count が `IBatchEvaluator.MaxBatchSize` を超えたら分割して処理する。 |

<a id="ibeliefmodel-tstate"></a>
## interface IBeliefModel<TState>

信念モデル：観測者から見えない情報を「もっともらしく」サンプリングする。 `IGameRules.Determinize`（多くは一様ランダム）の代わりに探索の決定化で使われる。 使用率などの統計（`UsageStatistics`）や、学習した隠し情報予測ヘッドから実装する。 実装はスレッドセーフ（読み取り専用）にする。ルート並列探索では複数スレッドから同時に呼ばれる。

| メンバー | 説明 |
| --- | --- |
| `TState Sample(TState state, int observer, IRng rng)` | observer から見えない情報をサンプリングし直したコピーを返す。元の state を変更してはいけない。 observer の合法手と観測できる情報は保たなければならない。 |

<a id="ichanceoutcomes-tstate-taction"></a>
## interface IChanceOutcomes<TState, TAction>

乱数結果を列挙できるゲーム向けの拡張インターフェース（明示チャンスノード）。 ルールがこれを実装し `SearchConfig.UseChanceNodes` を有効にすると、探索は乱数結果ごとに枝を分け、 確率に比例して各枝を訪れる（期待値を少ない分散で取る）。無効なら既定の Open-Loop（毎回振り直し）になる。 チャンス結果のグループ化：ダメージ幅のように結果が多い乱数は、「外れ・弱・強」のようにまとめて少数の結果として返し、 `IChanceOutcomes.StepWithOutcome` でグループの中の具体的な値を rng でサンプリングする。枝の数を抑えつつ分布は保たれる。

| メンバー | 説明 |
| --- | --- |
| `void GetChanceOutcomes(TState state, ReadOnlySpan<TAction> jointAction, ActionBuffer<ChanceOutcome> outcomes)` | state に jointAction を適用したときに起こりうる乱数結果を outcomes に追加する。 乱数が絡まない（または列挙しない）場合は何も追加しない。そのときは通常の Step が使われる。 |
| `void StepWithOutcome(TState state, ReadOnlySpan<TAction> jointAction, int outcomeKey, IRng rng)` | 乱数結果 outcomeKey が起きたものとして jointAction を適用する。グループ内の具体値は rng で決めてよい。 |

<a id="ievaluator-tstate-taction"></a>
## interface IEvaluator<TState, TAction>

探索の葉で局面を評価する差し替え点。ランダムロールアウト・ヒューリスティック・ニューラルネットなど。 state は評価のためだけに渡される使い捨ての複製なので、評価器は自由に書き換えてよい （ロールアウトで最後まで進める、など）。実装はスレッドごとに作る。

| メンバー | 説明 |
| --- | --- |
| `void Evaluate(TState state, EvaluationContext<TAction> context, IRng rng)` |  |

<a id="igamerules-tstate-taction"></a>
## interface IGameRules<TState, TAction>

ゲームのルール。GameMind がゲームについて知る唯一の窓口で、AI の賢さには関わらない。 実装の約束: ルールはステートレス。状態はすべて TState に持つ。`IGameRules.Step` は state を破壊的に更新する。複製が必要なら探索側が `IGameRules.Clone` を呼ぶ。乱数は渡された `IRng` だけを使う（UnityEngine.Random・System.Random・時刻を使わない）。TAction は値の等価性を持つ型にする（enum・int・IEquatable を実装した readonly struct など）。`RulesValidator` でこれらを自動検査できる。

| メンバー | 説明 |
| --- | --- |
| `int PlayerCount { get; }` | プレイヤー数（席の数）。 |
| `TState Clone(TState state)` | 独立したコピーを返す。コピーを変更しても元の状態は変わってはいけない。 |
| `TState Determinize(TState state, int observer, IRng rng)` | observer から見えない情報を、もっともらしい値でサンプリングし直したコピーを返す。 完全情報ゲームでは `IGameRules.Clone` と同じでよい。元の state を変更してはいけない。 |
| `void GetActivePlayers(TState state, ActionBuffer<int> result)` | この局面で行動を選ぶプレイヤーを result に追加する。ターン制なら 1 人、同時手番なら複数。 終局ではだれも追加しない。 |
| `void GetLegalActions(TState state, int player, ActionBuffer<TAction> result)` | player の合法手を result に追加する。アクティブなプレイヤーには 1 つ以上必要。 |
| `void GetReturns(TState state, Span<float> result)` | 各プレイヤーの報酬を result（長さ `IGameRules.PlayerCount`）に書き込む。値は [-1, 1] を推奨。 終局でない局面で呼ばれた場合は、途中打ち切り用の見積もり（不明なら 0）を返す。 |
| `bool IsTerminal(TState state)` | 終局かどうか。 |
| `void Step(TState state, ReadOnlySpan<TAction> jointAction, IRng rng)` | 共同行動を適用して state を更新する。jointAction[i] は `IGameRules.GetActivePlayers` の i 番目のプレイヤーの行動。 |

<a id="iinfosetkey-tstate"></a>
## interface IInfoSetKey<TState>

情報集合（プレイヤーから見て区別できない局面の集まり）の識別子を返す拡張インターフェース。MCCFR が使う。 約束：player から見える情報（自分の手札・公開情報・行動履歴）だけからキーを作る。 同じキーの局面では合法手の数と順序が同じでなければならない。カードの抽象化（手の強さのバケット分け）をするなら、 抽象化後の情報からキーを作る。

| メンバー | 説明 |
| --- | --- |
| `ulong InfoSetKey(TState state, int player)` | state で player が行動するときの情報集合のキー。 |

<a id="iplayerchanceoutcomes"></a>
## interface IPlayerChanceOutcomes

同時手番のゲームで、乱数結果の識別子（`ChanceOutcome.Key`）が複数のプレイヤーの結果を合わせたものになっているとき、 その中の「あるプレイヤー自身の行動の結果」を取り出す（例：両者の命中・外れを合わせた結果から、自分の技の命中・外れだけ）。 ルールが実装すると、探索結果の手ごとの結果別の統計（`ActionStats.Outcomes`）がプレイヤー自身の結果でまとめられる。 実装しなければ識別子をそのまま使う。

| メンバー | 説明 |
| --- | --- |
| `int PlayerOutcome(int outcomeKey, int player)` | 結果 outcomeKey のうち、player の行動の結果（グループ）の識別子。 |

<a id="irng"></a>
## interface IRng

GameMind 全体で使う乱数源。ルール・探索・学習はすべてこれを外から受け取り、 シード固定で完全に再現できるようにする（System.Random はランタイムごとに実装が違うため使わない）。 実装はスレッドセーフではない。スレッドごとに作るか `Xoshiro256.Fork` で分ける。

| メンバー | 説明 |
| --- | --- |
| `double NextDouble()` | [0, 1) の一様な double。 |
| `float NextFloat()` | [0, 1) の一様な float。 |
| `int NextInt(int maxExclusive)` | [0, maxExclusive) の一様な整数。 |
| `ulong NextULong()` | 64bit の一様乱数。 |

<a id="irolloutpolicy-tstate-taction"></a>
## interface IRolloutPolicy<TState, TAction>

ロールアウトで使う行動の選び方。

| メンバー | 説明 |
| --- | --- |
| `int Choose(TState state, int player, ActionBuffer<TAction> legal, IRng rng)` | legal の中から player の行動の位置を返す。 |

<a id="iruleextensionsource"></a>
## interface IRuleExtensionSource

ルールのデコレータ（別のルールを包んで一部の振る舞いを変えるルール）が、中のルールの拡張インターフェース （`IStateHasher`・`IChanceOutcomes`・`ISolverHints` など）を 探索に見せるためのインターフェース。 探索は拡張インターフェースをまずルール自身から探し、見つからなければ `IRuleExtensionSource.ExtensionSource` をたどって探す。 デコレータが自分で実装した拡張はそのまま使われ、実装していない拡張は中のルールのものが使われる。 中のルールの拡張は、デコレータを通さずに同じ局面へ直接呼ばれるので、デコレータは局面の表現を変えないこと。

| メンバー | 説明 |
| --- | --- |
| `object ExtensionSource { get; }` | 拡張インターフェースを探す相手（通常は包んでいる中のルール）。null なら探さない。 |

<a id="isearchagent-tstate-taction"></a>
## interface ISearchAgent<TState, TAction>

局面から手を選ぶ探索の共通の窓口（MCTS・ビームサーチなど）。アルゴリズムを差し替えて比べるときに使う。

| メンバー | 説明 |
| --- | --- |
| `SearchResult<TAction> Search(TState state, int player, ulong seed = 0)` | player の視点で state から探索する。state は変更しない。 |

<a id="isolverhints-tstate-taction"></a>
## interface ISolverHints<TState, TAction>

MCTS-Solver を助ける拡張インターフェース（任意）。ルールが安く判定できる「確定した結果」と 「負けを避ける手の絞り込み」を探索に教える。どちらも厳密に正しいときだけ true を返すこと。 例（五目並べ）：手番側に五を作る手があれば勝ちが確定。相手に五の点が 2 つあり手番側に五がなければ負けが確定。 相手の五の点が 1 つだけなら、そこを止める手以外はすべて即負けなので、止める手だけに絞れる。

| メンバー | 説明 |
| --- | --- |
| `bool TryGetForcedActions(TState state, int player, ActionBuffer<TAction> result)` | player の合法手のうち、それ以外がすべて負けと確定している手だけを result に追加して true を返す。 絞り込めない場合は false（result は使われない）。 |
| `bool TryGetProvenReturns(TState state, Span<float> returns)` | 局面の結果が確定していれば各席の報酬を returns に書いて true を返す。 |

<a id="istateencoder-tstate"></a>
## interface IStateEncoder<TState>

状態をニューラルネットの入力に変換する（学習するときだけ実装する）。 隠し情報のゲームでは perspective から見える情報だけを書き込むこと。

| メンバー | 説明 |
| --- | --- |
| `EncoderShape Shape { get; }` | 出力の形。常に同じ値を返す。 |
| `int Encode(TState state, int perspective, Span<float> destination)` | state を perspective（席番号）から見た入力として destination（長さ `EncoderShape.Size`、呼び出し側が 0 クリア済み）に書く。 戻り値は使ったトークン数（Vector・Spatial は 1）。Tokens では使わなかった末尾のトークンは注意機構でマスクされる。 |

<a id="istatehasher-tstate"></a>
## interface IStateHasher<TState>

局面のハッシュ（Zobrist ハッシュなど）を返す拡張インターフェース。ルールがこれを実装していると、 探索は手順違いで合流した局面を 1 つのノードとして共有できる（Monte-Carlo Graph Search、 `SearchConfig.UseGraph`）。 約束：同じ局面（手番・観測できる情報を含む）なら同じ値、違う局面なら高い確率で違う値を返す。 差分更新できるハッシュを状態に持たせ、ここでは読むだけにすると速い。

| メンバー | 説明 |
| --- | --- |
| `ulong Hash(TState state)` | 局面の 64bit ハッシュ。 |

<a id="mccfr-tstate-taction-trules"></a>
## class Mccfr<TState, TAction, TRules>

MCCFR（外部サンプリング、Lanctot ほか 2009）＋ Discounted CFR（Brown & Sandholm 2019）。 2 人ゼロ和の不完全情報ゲームで、平均戦略がナッシュ均衡に近づく。ブラフを含む混合戦略を学べる。 対象：各局面で 1 人だけが行動し、ルールが `IInfoSetKey` を実装したゲーム。 チャンス（カードを引くなど）は Step の中の rng か、反復ごとに呼ばれる deal 関数で表す（どちらもサンプリングされる）。 走査する側のプレイヤーは全手を試すため状態を Clone する。それ以外の割り当ては情報集合の初出時だけ。3 人以上や一般和のゲームでも動くが、均衡への収束は保証されない。

| メンバー | 説明 |
| --- | --- |
| `Mccfr(TRules rules, MccfrConfig config = null)` |  |
| `MccfrConfig Config { get; }` |  |
| `int InfoSetCount { get; }` | 見つかった情報集合の数。 |
| `long Iterations { get; }` | これまでの反復回数（各反復で全プレイヤーを 1 回ずつ走査する）。 |
| `bool GetAverageStrategy(ulong key, Span<float> dest)` | 情報集合 key の平均戦略を dest（合法手の順）に書く。未知の情報集合なら一様分布にして false を返す。 |
| `bool GetAverageStrategy(TState state, int player, Span<float> dest)` | state で player が行動するときの平均戦略を dest（合法手の順、長さは合法手数）に書く。 |
| `bool GetCurrentStrategy(ulong key, Span<float> dest)` | 現在の戦略（後悔に比例した戦略。平均戦略ではない）を dest に書く。 |
| `int SampleAction(TState state, int player, ActionBuffer<TAction> legal, IRng sampler)` | 平均戦略から行動をサンプリングする（legal は state での player の合法手）。 |
| `void Train(Func<IRng, TState> deal, int iterations, ulong seed)` | iterations 回学習する。各反復で deal(rng) が新しい対局の初期局面を作り（カードを配るなどのチャンス）、 その複製で全プレイヤーを 1 回ずつ走査する。 |

<a id="mccfrconfig"></a>
## class MccfrConfig

MCCFR の設定（Discounted CFR の重み）。

| メンバー | 説明 |
| --- | --- |
| `MccfrConfig()` |  |
| `double Alpha { get; set; }` | 正の累積後悔の割引 t^α / (t^α + 1)。DCFR の推奨値 1.5。 |
| `double Beta { get; set; }` | 負の累積後悔の割引 t^β / (t^β + 1)。推奨値 0（毎回半分にする）。 |
| `int DiscountInterval { get; set; }` | 割引をかける間隔（反復回数）。外部サンプリングでは 1 反復で触れる情報集合が少ないので、 この回数ごとにまとめて全情報集合へ割引をかける（Pluribus と同じ考え方）。0 以下なら割引しない（素の CFR+ 的な平均）。 |
| `double Gamma { get; set; }` | 平均戦略の割引 (t / (t + 1))^γ。推奨値 2。 |
| `int MaxDepth { get; set; }` | 木の最大深さ（無限に続くゲームの安全装置）。 |

<a id="mcts-tstate-taction-trules-teval"></a>
## class Mcts<TState, TAction, TRules, TEval>

汎用 MCTS。PUCT・FPU・min-max 正規化・Open-Loop・Determinization（ISMCTS）に加え、 Gumbel ルート選択・LCB・MCTS-Solver・Monte-Carlo Graph Search・Progressive Widening・明示チャンスノード・ 同時手番の Regret Matching・信念モデル・木の再利用・フレーム分割を設定で切り替えられる。 性能のための設計: ルールと評価器はジェネリック型引数で受け取る。struct で実装すると JIT / IL2CPP が型ごとに特殊化し、 インターフェース呼び出しが直接呼び出しになる。ノード・辺は配列上の構造体（SoA）として整数インデックスで参照する。GC 対象を作らない。バッファはすべて使い回す。定常状態の割り当ては、利用者の Clone / Determinize によるものだけ（テストで検証）。木は「行動の列」だけで分岐する（Open-Loop）。乱数の結果は毎回のシミュレーションで振り直し、 見えない情報は `IGameRules.Determinize`（または `Mcts.BeliefModel`）で毎回サンプリングし直す。 そのため局面ごとに合法手が変わりうるので、辺ごとに「その手が選べた回数（availability）」を数え、 PUCT の親訪問数の代わりに使う（ISMCTS）。完全情報ゲームでは通常の PUCT と一致する。 このクラスはスレッドセーフではない。スレッドごとに作る（並列探索は `TreeParallelMcts` と `RootParallelMcts`）。

| メンバー | 説明 |
| --- | --- |
| `Mcts(TRules rules, TEval evaluator, SearchConfig config = null)` |  |
| `IBeliefModel<TState> BeliefModel { get; set; }` | 決定化に使う信念モデル。null なら `IGameRules.Determinize` を使う。 |
| `SearchConfig Config { get; }` | 探索設定。探索と探索の間なら変更してよい。 |
| `int NodeCount { get; }` | 木の中のノード数（木の再利用時は以前の探索の分も含む）。 |
| `bool AdvanceRoot(int player, TAction action)` | 木の再利用：直前の探索の後に実際に行われた行動（1 人だけが行動する局面）を伝える。 `SearchConfig.ReuseTree` が有効なら、次の探索はこの手の部分木から始まる。続けて何手でも呼べる。 |
| `bool AdvanceRoot(ReadOnlySpan<int> players, ReadOnlySpan<TAction> actions)` | 木の再利用：実際に行われた共同行動（players[i] が actions[i] を選んだ）を伝える。 |
| `SearchSession<TAction> BeginSearch(TState root, int player, ulong seed)` | フレーム分割探索を始める。root は複製して保持するので、呼び出し側はその後 root を変更してよい。 |
| `void ClearTree()` | 保持している木を捨てる（次の探索は必ず新しい木から始まる）。 |
| `void RequestStop()` | 実行中の探索を早めに終わらせる（別スレッドから呼んでよい）。探索は少なくとも 1 回のシミュレーションを終えてから、 それまでの読みで結果を返す。次の探索を始めると解除される。ワーカースレッドの探索の取り消し・破棄に使う。 |
| `SearchResult<TAction> Search(TState root, int player, ulong seed)` | player の視点で root から探索する。root は変更しない。 |

<a id="mctsagent-tstate-taction"></a>
## class MctsAgent<TState, TAction>

インターフェース経由でルールと評価器を受け取る、使いやすい MCTS エージェント。 最高速度が必要なら、ルールを struct で実装して `Mcts` を直接使う。

| メンバー | 説明 |
| --- | --- |
| `MctsAgent(IGameRules<TState, TAction> rules, IEvaluator<TState, TAction> evaluator, SearchConfig config = null)` |  |
| `IBeliefModel<TState> BeliefModel { get; set; }` | 決定化に使う信念モデル（null ならルールの Determinize）。 |
| `SearchConfig Config { get; }` |  |
| `bool AdvanceRoot(int player, TAction action)` | 木の再利用：実際に行われた行動を伝える（`SearchConfig.ReuseTree`）。 |
| `bool AdvanceRoot(ReadOnlySpan<int> players, ReadOnlySpan<TAction> actions)` | 木の再利用：実際に行われた共同行動を伝える。 |
| `SearchSession<TAction> BeginSearch(TState state, int player, ulong seed = 0)` | フレーム分割探索を始める（`SearchSession`）。 |
| `void ClearTree()` | 保持している木を捨てる。 |
| `void RequestStop()` | 実行中の探索を早めに終わらせる（別スレッドから呼んでよい。`Mcts.RequestStop`）。 |
| `SearchResult<TAction> Search(TState state, int player, ulong seed = 0)` | player の視点で state から探索する。state は変更しない。 |

<a id="parallelmcts"></a>
## static class ParallelMcts

並列探索を作る補助関数（インターフェース版。最高速度が必要なら struct のルールで直接作る）。

| メンバー | 説明 |
| --- | --- |
| `static RootParallelMcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>> Root<TState, TAction>(IGameRules<TState, TAction> rules, Func<int, IEvaluator<TState, TAction>> evaluatorFactory, int threads, SearchConfig config = null)` | ルート並列探索を作る。evaluatorFactory はスレッドごとに 1 回呼ばれる。 |
| `static TreeParallelMcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>> Tree<TState, TAction>(IGameRules<TState, TAction> rules, Func<int, IEvaluator<TState, TAction>> evaluatorFactory, int threads, SearchConfig config = null)` | ツリー並列探索を作る。evaluatorFactory はスレッドごとに 1 回呼ばれる。 |

<a id="playerpolicy-taction"></a>
## class PlayerPolicy<TAction>

あるプレイヤーのルートでの方策（同時手番では相手の予測方策にもなる）。

| メンバー | 説明 |
| --- | --- |
| `PlayerPolicy(int player, IReadOnlyList<ActionStats<TAction>> actions)` |  |
| `IReadOnlyList<ActionStats<TAction>> Actions { get; }` |  |
| `int Player { get; }` |  |
| `float[] VisitDistribution()` | 訪問回数の分布（合計 1）。 |

<a id="proofstatus"></a>
## enum ProofStatus

MCTS-Solver による証明の状態（その手を選んだプレイヤーから見た結果）。

| 値 | 説明 |
| --- | --- |
| `Unknown` | 未証明。 |
| `Win` | 勝ちが確定。 |
| `Draw` | 勝ちでも負けでもない値で確定（引き分けなど）。 |
| `Loss` | 負けが確定。 |

<a id="pvstep-taction"></a>
## struct PvStep<TAction>

想定進行の 1 手。

| メンバー | 説明 |
| --- | --- |
| `PvStep(int player, TAction action, int visits)` |  |
| `TAction Action { get; }` |  |
| `int Player { get; }` |  |
| `int Visits { get; }` |  |

<a id="realtimecontroller-tstate-taction"></a>
## class RealtimeController<TState, TAction>

連続時間のゲーム向けの、毎フレーム呼ぶ思考器。ルールの `IGameRules.Step` は 「1 意思決定周期ぶん（行動を保持して数フレーム）進める」ものとして書く。 決定点で局面を複製してフレーム分割探索（`SearchSession`）を始め、`RealtimeOptions.ThinkFrames` フレームかけて読み、 読み終えたら行動を切り替えてすぐ次の判断を始める。考えている間は直前の行動を返し続ける（行動の保持）。 探索のホットパスは従来どおり割り当てなし。割り当ては決定点ごとの複製と結果だけ。

| メンバー | 説明 |
| --- | --- |
| `RealtimeController(IGameRules<TState, TAction> rules, IEvaluator<TState, TAction> evaluator, SearchConfig config, RealtimeOptions options, TAction initialAction)` |  |
| `IBeliefModel<TState> BeliefModel { get; set; }` | 決定化に使う信念モデル（null ならルールの Determinize）。 |
| `SearchConfig Config { get; }` | 探索設定（判断の間なら変更してよい）。 |
| `TAction CurrentAction { get; }` | いま実行中の行動。 |
| `int Decisions { get; }` | これまでの判断の回数。 |
| `bool IsThinking { get; }` | 考え中か（次の判断の探索が進んでいる）。 |
| `SearchResult<TAction> LastResult { get; }` | 直前の判断の探索結果（説明に使える）。まだ判断していなければ null。 |
| `RealtimeOptions Options { get; }` | 設定。 |
| `Func<TState, TState> PredictState { get; set; }` | 反応遅延の補償（任意）。決定点の局面の複製を受け取り、判断が終わる時点の局面の予測を返す （例：今の行動を保持して `RealtimeOptions.ThinkFrames` フレーム進める）。null なら補償しない。 |
| `void Interrupt()` | 考え中の判断を捨てる（局面が大きく変わったとき、場面転換など）。行動はそのまま。 |
| `void Reset(TAction initialAction)` | 考え中の判断を捨て、木と行動を初期化する。 |
| `TAction Update(TState current)` | 毎フレーム呼ぶ。必要なら新しい判断を始め、このフレームの分だけ読み、判断が終われば行動を切り替える。 このフレームに実行すべき行動を返す。current は変更しない。 |

<a id="realtimeoptions"></a>
## class RealtimeOptions

`RealtimeController` の設定。

| メンバー | 説明 |
| --- | --- |
| `RealtimeOptions()` |  |
| `bool DecideWhenComplete { get; set; }` | 探索の予算（`SearchConfig.Budget`）を使い切ったら、`RealtimeOptions.ThinkFrames` を待たずに行動を切り替える。 false（既定）なら反応遅延を常に一定に保つ。 |
| `double MillisecondsPerFrame { get; set; }` | 1 フレームあたりの思考時間（ミリ秒）。正なら回数の代わりに時間で区切る（再現性はなくなる）。 |
| `int Player { get; set; }` | このコントローラーが操作するプレイヤー（席）。 |
| `ulong Seed { get; set; }` | 最初の判断のシード。判断ごとに 1 ずつ増やす（同じ入力なら同じ行動列になる）。 |
| `int SimulationsPerFrame { get; set; }` | 1 フレームあたりのシミュレーション回数（`RealtimeOptions.MillisecondsPerFrame` が 0 以下のとき）。 |
| `int ThinkFrames { get; set; }` | 1 回の判断に使うフレーム数（= 反応遅延）。決定点で局面のスナップショットを取り、このフレーム数だけ少しずつ読んでから行動を切り替える。 1 なら同じフレームで判断する（遅延なし）。人間らしい反応の遅さの調整にも使える。 |

<a id="rngextensions"></a>
## static class RngExtensions

乱数から各種分布をサンプリングする補助関数。

| メンバー | 説明 |
| --- | --- |
| `static void NextDirichlet(IRng rng, double alpha, Span<float> destination)` | 対称 Dirichlet(alpha) を destination に書き込む。 |
| `static double NextGamma(IRng rng, double alpha)` | Gamma(alpha, 1) 分布（Marsaglia-Tsang 法）。Dirichlet ノイズの生成に使う。 |
| `static float NextGaussian(IRng rng)` | 標準正規分布（Box-Muller）。 |
| `static float NextGumbel(IRng rng)` | 標準 Gumbel 分布。Gumbel AlphaZero のルート選択で使う。 |
| `static void Shuffle<T>(IRng rng, Span<T> items)` | Fisher-Yates シャッフル。 |

<a id="rolloutevaluator-tstate-taction"></a>
## class RolloutEvaluator<TState, TAction>

終局（または上限手数）まで行動を選んで進め、その報酬を価値とする評価器。事前確率は一様。 評価関数がなくても動く、最初の段階の AI に使う。

| メンバー | 説明 |
| --- | --- |
| `RolloutEvaluator(IGameRules<TState, TAction> rules, int maxSteps = 1000, IRolloutPolicy<TState, TAction> policy = null)` |  |
| `int MaxSteps { get; }` |  |
| `void Evaluate(TState state, EvaluationContext<TAction> context, IRng rng)` |  |

<a id="rootparallelmcts-tstate-taction-trules-teval"></a>
## class RootParallelMcts<TState, TAction, TRules, TEval>

ルート並列 MCTS：スレッドごとに独立した木（`Mcts`）を別のシードで探索し、 最後にルートの統計を合算する（Cazenave ほか 2007、Foul Play）。 隠し情報のゲームでは、スレッドごとに違う決定化を多く試せるので有利な場合がある。木を共有しないので同期のコストがなく、 `Mcts` のすべての機能（Gumbel を除く改善方策の合算、同時手番、チャンスノード、信念モデル）が使える。 各スレッドの探索は決定的なので、シードを固定すれば結果も再現する。

| メンバー | 説明 |
| --- | --- |
| `RootParallelMcts(TRules rules, TEval[] evaluators, SearchConfig config = null)` |  |
| `IBeliefModel<TState> BeliefModel { get; set; }` | 決定化に使う信念モデル（スレッドセーフであること）。 |
| `SearchConfig Config { get; }` | 全体の設定。探索のたびに各スレッドの設定へ写す。 |
| `int ThreadCount { get; }` |  |
| `SearchResult<TAction> Search(TState root, int player, ulong seed)` | player の視点で root から探索する。root は変更しない。 |

<a id="ruleextensions"></a>
## static class RuleExtensions

ルールの拡張インターフェースを探す補助関数。

| メンバー | 説明 |
| --- | --- |
| `static T Find<T>(object rules)` | rules 自身、または `IRuleExtensionSource` でたどった中のルールが実装している T を返す（なければ null）。 |

<a id="rulesvalidator"></a>
## static class RulesValidator

利用者の `IGameRules` 実装を、ランダム対局で自動検査する。 既存ゲームに後付けで導入するときに多い不具合（Clone の共有、非決定性、合法手の欠落、 行動型の等価性、終わらない対局など）を、再現用のシードと手数つきで報告する。

| メンバー | 説明 |
| --- | --- |
| `static ValidationReport Run<TState, TAction>(IGameRules<TState, TAction> rules, TState initialState, ValidatorOptions options = null)` |  |

<a id="searchbudget"></a>
## struct SearchBudget

探索に使える予算。シミュレーション回数と時間の両方を指定した場合は、先に尽きた方で止まる。

| メンバー | 説明 |
| --- | --- |
| `SearchBudget(int maxSimulations, double maxMilliseconds)` |  |
| `double MaxMilliseconds { get; }` | 経過時間の上限（ミリ秒、0 以下なら無制限）。 |
| `int MaxSimulations { get; }` | シミュレーション回数の上限（0 以下なら無制限）。 |
| `static SearchBudget Both(int count, double ms)` |  |
| `static SearchBudget Milliseconds(double ms)` |  |
| `static SearchBudget Simulations(int count)` |  |

<a id="searchconfig"></a>
## class SearchConfig

MCTS の設定。既定値は AlphaZero / KataGo / Leela Chess Zero の公開設定を参考にした、 価値が [-1, 1] のゲーム向けの値。

| メンバー | 説明 |
| --- | --- |
| `SearchConfig()` |  |
| `SearchBudget Budget { get; set; }` | 探索予算。 |
| `float CPuct { get; set; }` | PUCT の探索係数 c の基本値。 |
| `float CPuctBase { get; set; }` | `SearchConfig.CPuctFactor` の基準訪問数。 |
| `float CPuctFactor { get; set; }` | 訪問数に応じて c を増やす係数（KataGo）。c = CPuct + CPuctFactor * log((N + CPuctBase + 1) / CPuctBase)。0 で無効。 |
| `float DirichletFraction { get; set; }` | ルートに Dirichlet ノイズを混ぜる割合（学習時は 0.25 程度、対戦時は 0）。 |
| `float DirichletTotalAlpha { get; set; }` | Dirichlet ノイズの総量。alpha = DirichletTotalAlpha / 合法手数（KataGo 方式で、行動数が違っても多様性を一定に保つ）。 |
| `FinalActionSelection FinalSelection { get; set; }` | 最終手の選び方（温度 0 のとき）。 |
| `float FinalTemperature { get; set; }` | 最終手の選び方の温度。0 なら最多訪問の手（同数なら価値の高い手）。正の値なら訪問回数^(1/T) に比例して確率的に選ぶ。 |
| `float ForcedPlayoutsK { get; set; }` | Forced Playouts（KataGo）の係数 k。0 より大きいと、PUCT のルートで訪問回数が √(k·P·N) 未満の手を優先して読む （学習時の自己対戦用。Gumbel・同時手番では使わない）。教師からは Policy Target Pruning でその分を取り除く。 |
| `float FpuReduction { get; set; }` | First Play Urgency（Leela Chess Zero）：未訪問の手の価値を「親の価値 − 係数 × √(訪問済みの手の事前確率の和)」とする。 |
| `float GumbelCScale { get; set; }` | σ(q) の c_scale。 |
| `float GumbelCVisit { get; set; }` | σ(q) = (c_visit + max N) · c_scale · q の c_visit。 |
| `int GumbelDefaultSimulations { get; set; }` | 時間だけで予算を指定したときに、Sequential Halving の配分の基準にするシミュレーション回数。 |
| `int GumbelSampledActions { get; set; }` | Gumbel-Top-k で最初に選ぶ候補の数 m。 |
| `int InitialNodeCapacity { get; set; }` | 最初に確保するノード数（足りなければ自動で拡張する）。 |
| `float LcbMinVisitFraction { get; set; }` | LCB の対象にする手の最小訪問割合（最多訪問の手に対する比）。 |
| `float LcbZ { get; set; }` | LCB の z 値（Q − z·√(分散 / N)）。 |
| `int MaxDepth { get; set; }` | 1 回のシミュレーションで木を下りる最大深さ。超えたら評価器で評価する。 |
| `int MaxEdges { get; set; }` | ツリー並列探索で確保する辺（合法手）の数の上限。0 以下なら `SearchConfig.MaxNodes` × 16。 1 局面の合法手が多いゲーム（五目並べは約 220）では「ノード数 × 平均合法手数」を目安に大きくする。尽きたら葉で評価だけ行う。 |
| `int MaxNodes { get; set; }` | ツリー並列探索で確保するノード数の上限（固定長プール）。尽きたら葉で評価だけ行う。 |
| `float MistakeRate { get; set; }` | 意図的なミスの確率（難易度調整）。この確率で、最善手以外の訪問済みの手を訪問回数に比例して選ぶ。 |
| `bool NormalizeValues { get; set; }` | 価値を探索中に観測した最小値・最大値で [0, 1] に正規化する（MuZero）。報酬のスケールが [-1, 1] でないゲーム向け。 |
| `float PlausibleVisitFraction { get; set; }` | `SearchConfig.TargetWinRate` で選んでよい手の、訪問回数の下限（最多訪問の手に対する割合）。 小さいほど目標に合わせやすいが、明らかな悪手が混じって手加減が見えやすくなる。 |
| `int PrincipalVariationLength { get; set; }` | 想定進行（最善応酬手順）の最大長。 |
| `bool ProgressiveWidening { get; set; }` | Progressive Widening：1 人だけが行動するノードで、事前確率の高い順に k = max(最小数, ⌈C · N^α⌉) 手だけを候補にする。 |
| `float RegretMatchingExploration { get; set; }` | Regret Matching の探索率 γ（σ' = (1 − γ)σ + γ / 手の数）。 |
| `bool ReuseTree { get; set; }` | 木の再利用：探索後に `AdvanceRoot` で実際の行動を伝えると、次の探索でその部分木を引き継ぐ。 |
| `float RootFpuReduction { get; set; }` | ルートでの FPU の減算係数。 |
| `int SampledActions { get; set; }` | 行動のサンプリング：ルールが `IActionSampler` を実装していれば、展開時に合法手を列挙する代わりに 最大この数の候補をサンプリングして枝にする（連続値の行動向け）。0 で無効（既定）。 `SearchConfig.ProgressiveWidening` と一緒に使うと、事前確率の高い候補から少しずつ読む。 |
| `bool SampleSimultaneousPolicy { get; set; }` | 同時手番のルートで、最終手を平均方策からサンプリングする（混合戦略をそのまま使う）。false なら平均方策で最も確率の高い手。 |
| `float SimultaneousExploration { get; set; }` | 同時手番ノードで、PUCT の代わりに一様ランダムに手を選ぶ確率（Decoupled 選択の探索を各プレイヤーで独立にする）。 `SearchConfig.SimultaneousSelection` が `SimultaneousSelection.DecoupledPuct` のときだけ使う。 |
| `SimultaneousSelection SimultaneousSelection { get; set; }` | 同時手番ノードでの選び方。既定は Regret Matching（平均方策が混合戦略の均衡に近づく）。 |
| `float SolverWinValue { get; set; }` | この値以上の報酬を「勝ち」とみなす（これ以上良い結果はないので、その手があれば親が確定する）。 |
| `bool StableLegalActions { get; set; }` | 合法手が局面ごとに変わらない（決定化で合法手が変化しない）ことを宣言する。true なら選択時の合法手生成を省略して速くなる。 |
| `bool StopWhenProven { get; set; }` | ルートの結果が証明されたら予算が残っていても探索を止める。 |
| `float? TargetWinRate { get; set; }` | 接戦を狙う最終手の選び方（難易度調整、Minibal・OSAS 型）。null なら使わない（最善手）。 値は自分の目標の推定勝率（0〜1）：最善手の推定勝率がこれを上回るとき、十分に読んだ手（`SearchConfig.PlausibleVisitFraction`）の中から 推定勝率が目標にいちばん近い手を選ぶ。最善手が目標を下回るときは最善手を選ぶ（わざと負けにはいかない）。 同時手番の局面では、混合戦略の重みで「十分に考えた手」を決める。勝ちが証明された局面では使わない。 |
| `int TreeReuseNodeLimit { get; set; }` | 木の再利用でノード数がこれを超えたら、再利用せずに木を作り直す（メモリの上限）。 |
| `bool UseChanceNodes { get; set; }` | 明示チャンスノード：ルールが `IChanceOutcomes` を実装していれば、乱数結果ごとに枝を分ける。 既定は false（Open-Loop：乱数は毎回振り直す）。 |
| `bool UseGraph { get; set; }` | Monte-Carlo Graph Search：ルールが `IStateHasher` を実装していれば、合流した局面を 1 つのノードで共有する。 決定的な完全情報ゲーム向け。手の価値は子ノードの平均価値（全経路の読みの合計）を使う。 |
| `bool UseGumbel { get; set; }` | ルートで Gumbel AlphaZero の選択（Gumbel-Top-k ＋ Sequential Halving）を使う。視点プレイヤーだけがルートで行動する場合に有効。 少ない探索回数でも方策改善が保証され、`ActionStats.ImprovedPolicy` を学習の教師にできる。 |
| `bool UseSolver { get; set; }` | MCTS-Solver：終局や `ISolverHints` で確定した勝敗を木の上へ証明として伝播する。 決定的な完全情報ゲーム（乱数・隠し情報なし）でだけ有効にすること。 |
| `int VirtualLoss { get; set; }` | ツリー並列探索の仮想損失（選択中の手を、この回数だけ負けたものとして一時的に数える）。 |
| `float WideningConstant { get; set; }` | Progressive Widening の C。 |
| `float WideningExponent { get; set; }` | Progressive Widening の α。 |
| `int WideningMinActions { get; set; }` | Progressive Widening で常に候補にする最小の手数。 |
| `SearchConfig Clone()` |  |

<a id="searchresult-taction"></a>
## class SearchResult<TAction>

探索結果。最善手だけでなく、説明に必要な統計（各手の訪問回数・価値・事前確率、 相手の予測方策、想定進行）を保持する。説明層はこれを読むだけで理由を組み立てられる。

| メンバー | 説明 |
| --- | --- |
| `IReadOnlyList<ActionStats<TAction>> Actions { get; }` | 視点プレイヤーの各合法手の統計（訪問回数の多い順）。 |
| `TAction BestAction { get; }` | 選ばれた手。視点プレイヤーがルートで手番でないときは既定値。 |
| `double ElapsedMilliseconds { get; }` | 探索にかかった時間（ミリ秒）。 |
| `bool HasAction { get; }` | 視点プレイヤーがルートで行動するか。 |
| `bool IsProven { get; }` | ルート局面の結果が MCTS-Solver で証明されたか。 |
| `int NodeCount { get; }` | 作られたノード数。 |
| `int Player { get; }` | 探索したプレイヤー（視点）。 |
| `IReadOnlyList<PvStep<TAction>> PrincipalVariation { get; }` | 想定進行（最善応酬手順）。 |
| `float[] ProvenValues { get; }` | 証明済みのときの各席の報酬（未証明なら null）。 |
| `int ReusedVisits { get; }` | 木の再利用で引き継いだ、探索開始時のルートの訪問回数。 |
| `IReadOnlyList<PlayerPolicy<TAction>> RootPolicies { get; }` | ルートで行動する全プレイヤーの方策（視点プレイヤーを含む）。 |
| `float[] RootValues { get; }` | ルート局面の各席の推定価値 [-1, 1]。 |
| `float RootWinRate { get; }` | 視点プレイヤーから見たルートの推定勝率 [0, 1]。 |
| `int Simulations { get; }` | 実行したシミュレーション回数。 |
| `bool UsedGumbel { get; }` | Gumbel のルート選択を使ったか。 |
| `float[] ImprovedPolicy()` | 視点プレイヤーの改善方策（`SearchResult.Actions` と同じ順）。 |

<a id="searchsession-taction"></a>
## abstract class SearchSession<TAction>

フレーム分割探索（WebGL・低スペック端末向け）。`BeginSearch` で始め、毎フレーム `SearchSession.Run` で少しずつ進め、 `SearchSession.IsComplete` になったら `SearchSession.GetResult` で結果を得る。時間予算は Run を実行していた時間だけを数える。 同じ探索器で新しい探索を始めると、古いセッションは無効になる。

| メンバー | 説明 |
| --- | --- |
| `double ElapsedMilliseconds { get; }` | Run の中で使った時間の合計（ミリ秒）。 |
| `bool IsComplete { get; }` | 予算を使い切った（またはルートの結果が証明された）か。 |
| `int Simulations { get; }` | ここまでに実行したシミュレーション回数。 |
| `SearchResult<TAction> GetResult()` | 現時点の探索結果を組み立てる。完了前に呼んでもよい（途中経過）。 |
| `int Run(int maxSimulations)` | 最大 maxSimulations 回（予算が尽きればそこまで）シミュレーションする。実行した回数を返す。 |

<a id="simultaneousselection"></a>
## enum SimultaneousSelection

同時手番ノードでの手の選び方。

| 値 | 説明 |
| --- | --- |
| `DecoupledPuct` | 各プレイヤーが独立に PUCT で選ぶ（M1 の方式）。 |
| `RegretMatching` | Regret Matching（SM-MCTS、Lanctot ほか 2013 / Lisý ほか 2013）。各プレイヤーが後悔に比例した混合戦略から選び、 平均方策が均衡に近づく。 |

<a id="treeparallelmcts-tstate-taction-trules-teval"></a>
## class TreeParallelMcts<TState, TAction, TRules, TEval>

ツリー並列 MCTS：1 つの木を複数スレッドで同時に探索する（Leela Chess Zero / WU-UCT 方式）。 訪問数と価値は `System.Threading.Interlocked` で更新する（ロックなし）。仮想損失：選択中の辺を「負けた訪問」として一時的に数え、スレッドが同じ枝に集中しないようにする。展開は CAS（CompareExchange）で 1 スレッドだけが行う。展開中のノードに来た他のスレッドはその局面を評価して戻る。ノードと辺は固定長のプール（`SearchConfig.MaxNodes`・`SearchConfig.MaxEdges`）。尽きたら葉で評価だけ行う （`TreeParallelMcts.PoolExhausted` で分かる）。対象：各局面で 1 人だけが行動するゲーム（ターン制。Open-Loop の乱数と Determinization は可）。 同時手番のゲームや、Gumbel・Solver・グラフ探索などの機能が必要なら `RootParallelMcts` を使う。 効かない設定は `TreeParallelMcts.IgnoredSettings` で分かる。 スレッドの実行順に依存するため、結果はシードを固定しても完全には再現しない。

| メンバー | 説明 |
| --- | --- |
| `TreeParallelMcts(TRules rules, TEval[] evaluators, SearchConfig config = null)` |  |
| `SearchConfig Config { get; }` |  |
| `IReadOnlyList<string> IgnoredSettings { get; }` | 設定のうち、ツリー並列では効かないもの（構築時の設定で判定）。空でなければ、単一スレッドの `Mcts` や `RootParallelMcts` とは結果の性質が変わる。設定を共有するときの確認用。 |
| `bool PoolExhausted { get; }` | 直前の探索でノードか辺のプールが尽きたか（尽きた後の葉は展開されず評価だけになる）。 |
| `int ThreadCount { get; }` | 探索スレッド数。 |
| `SearchResult<TAction> Search(TState root, int player, ulong seed)` | player の視点で root から探索する。root は変更しない（各スレッドが Determinize で複製する）。 |

<a id="turnbasedrules-tstate-taction"></a>
## abstract class TurnBasedRules<TState, TAction>

ターン制ゲーム向けの基底クラス。1 局面で 1 人だけが行動するゲームは、これを継承すると 実装するメソッドが減る。完全情報なら `TurnBasedRules.Determinize` は既定（Clone）のままでよい。

| メンバー | 説明 |
| --- | --- |
| `int PlayerCount { get; }` |  |
| `TState Clone(TState state)` |  |
| `TState Determinize(TState state, int observer, IRng rng)` |  |
| `void GetActivePlayers(TState state, ActionBuffer<int> result)` |  |
| `void GetLegalActions(TState state, int player, ActionBuffer<TAction> result)` |  |
| `void GetReturns(TState state, Span<float> result)` |  |
| `bool IsTerminal(TState state)` |  |
| `void Step(TState state, ReadOnlySpan<TAction> jointAction, IRng rng)` |  |

<a id="uniformevaluator-tstate-taction"></a>
## class UniformEvaluator<TState, TAction>

事前確率は一様、価値は `IGameRules.GetReturns` をそのまま使う最小の評価器。

| メンバー | 説明 |
| --- | --- |
| `UniformEvaluator(IGameRules<TState, TAction> rules)` |  |
| `void Evaluate(TState state, EvaluationContext<TAction> context, IRng rng)` |  |

<a id="usagestatistics"></a>
## class UsageStatistics

統計による信念モデルの部品。グループ（例：キャラクターの種類）ごとに、項目（例：技）が使われた回数を数え、 「まだ見えていない項目」を使用率に比例してサンプリングする。 記録（`UsageStatistics.Record`）は探索の外で行い、探索中は読み取りだけにする（スレッドセーフ）。

| メンバー | 説明 |
| --- | --- |
| `UsageStatistics(int groupCount, int itemCount, float prior = 1f)` |  |
| `int GroupCount { get; }` |  |
| `int ItemCount { get; }` |  |
| `void Record(int group, int item, float weight = 1f)` | group で item が使われた（持っていた）ことを weight 回分記録する。 |
| `int SampleDistinct(int group, ReadOnlySpan<int> candidates, ReadOnlySpan<int> known, Span<int> destination, Span<float> scratch, IRng rng)` | candidates の中から、known に含まれない項目を destination.Length 個、重複なしで重みに比例してサンプリングする。 割り当ては発生しない（scratch は candidates.Length 以上の長さの作業領域）。 |
| `float Weight(int group, int item)` | group における item の重み（記録回数 + 平滑化）。 |

<a id="validationissue"></a>
## class ValidationIssue

検査で見つかった問題。

| メンバー | 説明 |
| --- | --- |
| `ValidationIssue(string check, string message, int game, int step, ulong seed)` |  |
| `string Check { get; }` | 検査項目の名前。 |
| `int Game { get; }` | 何局目か。 |
| `string Message { get; }` |  |
| `ulong Seed { get; }` | その局を再現するシード。 |
| `int Step { get; }` | 何手目か。 |

<a id="validationreport"></a>
## class ValidationReport

検査結果。

| メンバー | 説明 |
| --- | --- |
| `ValidationReport()` |  |
| `int GamesPlayed { get; }` |  |
| `IReadOnlyList<ValidationIssue> Issues { get; }` |  |
| `bool Passed { get; }` |  |
| `int StepsPlayed { get; }` |  |
| `void ThrowIfFailed()` | 問題があれば、すべての問題を含む例外を投げる。 |

<a id="validatoroptions"></a>
## class ValidatorOptions

`RulesValidator` の設定。

| メンバー | 説明 |
| --- | --- |
| `ValidatorOptions()` |  |
| `int MaxIssuesPerCheck { get; set; }` | 同じ種類の問題をいくつまで記録するか。 |
| `int MaxSteps { get; set; }` | 1 局の上限手数。超えたら無限ループとして報告する。 |
| `int RandomGames { get; set; }` | ランダム対局の数。 |
| `ulong Seed { get; set; }` | 再現用のシード。g 局目は Seed + g で始まる。 |

<a id="xoshiro256"></a>
## class Xoshiro256

xoshiro256** による高速で高品質な乱数。状態は 4 個の ulong だけで、割り当ては発生しない。

| メンバー | 説明 |
| --- | --- |
| `Xoshiro256(ulong seed)` |  |
| `Xoshiro256 Fork()` | この乱数から独立した系列の新しい乱数を作る（スレッドごとの乱数に使う）。 |
| `double NextDouble()` |  |
| `float NextFloat()` |  |
| `int NextInt(int maxExclusive)` |  |
| `ulong NextULong()` |  |
| `void Reseed(ulong seed)` | シードを設定し直す。同じシードからは同じ系列が得られる。 |

