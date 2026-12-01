# GameMind.Explainability

[← index](README.md)

<a id="actioninsight-taction"></a>
## struct ActionInsight<TAction>

ある手の探索統計を、説明に使いやすい形にしたもの。

| メンバー | 説明 |
| --- | --- |
| `ActionInsight(TAction action, int visits, float visitShare, float winRate, float prior, int priorRank, float improvedPolicy, ProofStatus proof, float winRateGap)` |  |
| `TAction Action { get; }` | 行動。 |
| `float ImprovedPolicy { get; }` | 探索による改善方策の確率（Gumbel・Regret Matching の平均方策・訪問分布）。 |
| `float Prior { get; }` | 事前確率（評価器の直感）。 |
| `int PriorRank { get; }` | 事前確率の順位（1 が最大）。 |
| `ProofStatus Proof { get; }` | MCTS-Solver による証明済みの結果。 |
| `int Visits { get; }` | 探索された回数。 |
| `float VisitShare { get; }` | 全訪問に占める割合 [0, 1]。 |
| `bool WasSearched { get; }` | 探索されたか（未訪問の手の勝率は推定値ではない）。 |
| `float WinRate { get; }` | この手を選んだときの推定勝率 [0, 1]（未訪問なら 0.5）。 |
| `float WinRateGap { get; }` | 選ばれた手との推定勝率の差（選ばれた手 − この手、[−1, 1]）。選ばれた手自身は 0。 |

<a id="actionnamer"></a>
## static class ActionNamer

`IActionNamer` の作成補助。

| メンバー | 説明 |
| --- | --- |
| `static IActionNamer<TAction> Default<TAction>()` | ToString をそのまま使う。 |
| `static IActionNamer<TAction> From<TAction>(Func<TAction, int, string> name)` | 関数から作る。 |

<a id="assessment"></a>
## enum Assessment

形勢の大まかな区分（視点プレイヤーから見た推定勝率による）。

| 値 | 説明 |
| --- | --- |
| `Losing` | 負けがほぼ確実（推定勝率が `ExplainerOptions.LosingBelow` 以下）。 |
| `Disadvantage` | 不利。 |
| `Even` | 互角。 |
| `Advantage` | 有利。 |
| `Winning` | 勝ちがほぼ確実（推定勝率が `ExplainerOptions.WinningAbove` 以上）。 |

<a id="attentionrollout"></a>
## static class AttentionRollout

階層 2：Attention Rollout（Abnar & Zuidema 2020）。Transformer の各層の注意をヘッドで統合し、残差接続を 単位行列として混ぜて（Â = w·I + (1−w)·A、行を正規化）層の順に掛け合わせ、CLS トークンから各入力トークンへの情報の流れを見積もる。 推論モードで順伝播するだけで、ネットは変更しない。

| メンバー | 説明 |
| --- | --- |
| `static AttentionRolloutResult Compute(Network network, ReadOnlySpan<float> input, int tokenCount = -1, float residualWeight = 0.5f, HeadFusion fusion = Mean)` | 局面 1 件の符号化 input（[MaxTokens, TokenDim]）について計算する。 |

<a id="attentionrolloutresult"></a>
## class AttentionRolloutResult

Attention Rollout の結果。

| メンバー | 説明 |
| --- | --- |
| `float ClsSelf { get; }` | CLS トークンが自分自身に残した注意（TokenImportance と合わせて合計 1）。 |
| `float[][] Layers { get; }` | 層ごとの注意（ヘッドを統合し、残差を加えて行を正規化したもの）。 |
| `float[] Rollout { get; }` | 全トークン（先頭が CLS）間のロールアウト行列 [L, L]（L = 有効トークン数 + 1）。 |
| `float[] TokenImportance { get; }` | 入力トークンごとの重要度（CLS トークンから各トークンへのロールアウトした注意。CLS 自身の分を除く）。 |
| `int[] Ranking()` | 重要度の高い順のトークン番号。 |

<a id="attributionresult"></a>
## class AttributionResult

特徴の帰属（IG・Shapley）の結果。

| メンバー | 説明 |
| --- | --- |
| `float[] Attributions { get; }` | 特徴（またはグループ）ごとの寄与。 |
| `float BaselineOutput { get; }` | 基準点での出力 f(x′)。 |
| `float CompletenessError { get; }` | 完全性（効率性）の誤差 \|Σ寄与 − (f(x) − f(x′))\|。IG では積分の離散化誤差、Shapley では丸め誤差だけになる。 |
| `float Delta { get; }` | 出力差 f(x) − f(x′)。 |
| `string[] Names { get; }` | グループの名前（null 可）。 |
| `float Output { get; }` | 入力での出力 f(x)。 |
| `float RelativeCompletenessError { get; }` | 完全性の相対誤差（出力差の絶対値で割る。出力差が非常に小さいときは絶対誤差）。 |
| `float[] StandardErrors { get; }` | サンプリング近似の標準誤差（厳密計算・IG では null）。 |
| `float Sum { get; }` | 寄与の合計。 |
| `AttributionResult GroupBy(FeatureGroups groups)` | 特徴ごとの寄与をグループごとに合計した結果を返す（出力と完全性はそのまま）。 |
| `string NameOf(int i)` | 番号 i の名前（なければ番号）。 |
| `int[] TopIndices(int count)` | 寄与の絶対値が大きい順に、上位 count 個の番号を返す。 |

<a id="baselines"></a>
## static class Baselines

基準点（ベースライン）の作成補助。

| メンバー | 説明 |
| --- | --- |
| `static float[] Constant(int size, float value)` | すべて value の基準点。 |
| `static float[] Mean(IReadOnlyList<float[]> samples)` | 参照用の入力（典型的な局面の符号化）の平均。 |
| `static float[] OneHotCategory(FeatureGroups groups, int offset)` | one-hot 符号化の基準点：各グループの offset 番目のカテゴリ（例：「空きマス」）を 1、それ以外を 0 にする。 「何もない盤面」を基準にするときに使う。 |
| `static float[] OneHotUniform(FeatureGroups groups)` | one-hot 符号化の基準点：各グループ（例：1 マスの「空・黒・白」）の要素を 1/グループの大きさ にする（どのカテゴリにも偏らない点）。 グループに入っていない特徴はない前提（`FeatureGroups` は全特徴を覆う）。 |
| `static float[] Zero(int size)` | すべて 0 の基準点。 |

<a id="counterfactual"></a>
## static class Counterfactual

反実仮想の作成補助。

| メンバー | 説明 |
| --- | --- |
| `static CounterfactualResult<TAction> Run<TState, TAction>(IGameRules<TState, TAction> rules, IEvaluator<TState, TAction> evaluator, SearchConfig config, TState state, int player, Action<TState> edit, ulong seed = 0, string label = null)` | 専用のエージェントで、元の局面と edit で書き換えた局面を探索して比べる。 |
| `static CounterfactualResult<TAction> Run<TState, TAction>(MctsAgent<TState, TAction> agent, IGameRules<TState, TAction> rules, TState state, int player, Action<TState> edit, ulong seed = 0, string label = null)` | ゲームで使っているエージェント agent で探索して比べる。agent が木を再利用する設定（`SearchConfig.ReuseTree`）だと、 説明のための探索が AI の状態を変えてしまうので例外にする（その場合は評価器と設定を渡す版を使う）。 |

<a id="counterfactual-tstate-taction"></a>
## class Counterfactual<TState, TAction>

階層 3：反実仮想。局面を書き換えて実際に探索し直し、最善手と価値の変化を比べる。 「その要素が違ったら判断は変わるか」を確かめる、最もコストが高く最も信頼できる説明。 元の局面は変更しない（書き換えはルールの `IGameRules.Clone` で作った複製に行う）。 元の探索と仮定の探索は同じシードで行うので、差は書き換えだけから生じる。 探索には専用のエージェント（木の再利用なし）を使うので、ゲームで使っている AI の状態は変わらない。

| メンバー | 説明 |
| --- | --- |
| `Counterfactual(IGameRules<TState, TAction> rules, IEvaluator<TState, TAction> evaluator, SearchConfig config = null)` | 専用の `MctsAgent` で探索する。config は複製され、木の再利用は無効にされる。 |
| `Counterfactual(IGameRules<TState, TAction> rules, Func<TState, int, ulong, SearchResult<TAction>> search)` | 任意の探索関数（局面, 視点プレイヤー, シード → 結果）で探索する。関数は局面を変更してはいけない。 |
| `float MinDecisiveAdvantage { get; set; }` | 「判断を変えた要素」とみなす、書き換え後の局面での「新しい最善手 − 元の最善手」の推定勝率差の下限（既定 0.01 = 1pt）。 ほぼ互角の 2 手が入れ替わっただけの仮定を決め手として挙げないため。最善手が変わったかどうか（`CounterfactualResult.BestActionChanged`）には影響しない。 比べられない（元の最善手が書き換え後に合法でない・未訪問）ときは、変わっていれば決め手とみなす。 |
| `CounterfactualResult<TAction> Compare(SearchResult<TAction> original, TState state, int player, Action<TState> edit, ulong seed = 0, string label = null)` | 探索済みの元の結果 original と、edit で書き換えた局面の探索を比べる（original は同じ seed で探索したもの）。 |
| `CounterfactualResult<TAction> Run(TState state, int player, Action<TState> edit, ulong seed = 0, string label = null)` | 元の局面と、edit で書き換えた局面を探索して比べる。 |
| `CounterfactualReport<TAction> RunMany(TState state, int player, IReadOnlyList<Hypothesis<TState>> hypotheses, ulong seed = 0)` | 複数の仮定を試し、判断を変えた仮定を報告する。元の局面の探索は 1 回だけ行う。 |
| `SearchResult<TAction> Search(TState state, int player, ulong seed = 0)` | 局面をそのまま探索する（元の探索）。 |

<a id="counterfactualreport-taction"></a>
## class CounterfactualReport<TAction>

複数の仮定をまとめて試した結果。

| メンバー | 説明 |
| --- | --- |
| `IReadOnlyList<CounterfactualResult<TAction>> Decisive { get; }` | 判断（最善手）を変えた仮定。推定勝率の変化が大きい順。ほぼ互角の手の入れ替わり （`Counterfactual.MinDecisiveAdvantage` 未満）は除く。 |
| `CounterfactualResult<TAction> MostInfluential { get; }` | 最も影響の大きい仮定：判断を変えたものがあればその先頭、なければ推定勝率の変化の絶対値が最大のもの（仮定がなければ null）。 |
| `SearchResult<TAction> Original { get; }` | 元の局面の探索結果。 |
| `int Player { get; }` | 視点プレイヤー。 |
| `IReadOnlyList<CounterfactualResult<TAction>> Results { get; }` | 仮定ごとの結果（渡した順）。 |

<a id="counterfactualresult-taction"></a>
## class CounterfactualResult<TAction>

1 つの仮定について、元の探索と書き換え後の探索を比べた結果。

| メンバー | 説明 |
| --- | --- |
| `bool BestActionChanged { get; }` | 最善手（または行動するかどうか）が変わったか。 |
| `string Label { get; }` | 仮定の名前（なければ空文字列）。 |
| `SearchResult<TAction> Modified { get; }` | 書き換えた局面の探索結果。 |
| `float ModifiedAdvantageOverOriginalAction { get; }` | 書き換え後の最善手の推定勝率と、元の最善手の推定勝率の差（書き換え後の局面で。比べられなければ NaN）。 |
| `TAction ModifiedBestAction { get; }` | 書き換え後の最善手。 |
| `float ModifiedWinRate { get; }` | 書き換え後の局面の推定勝率。 |
| `SearchResult<TAction> Original { get; }` | 元の局面の探索結果。 |
| `float OriginalActionModifiedWinRate { get; }` | 元の最善手の、書き換え後の局面での推定勝率（合法でないか未訪問なら NaN）。 |
| `TAction OriginalBestAction { get; }` | 元の最善手。 |
| `float OriginalWinRate { get; }` | 元の局面の推定勝率。 |
| `float WinRateChange { get; }` | 推定勝率の変化（書き換え後 − 元）。 |

<a id="englishexplanationformatter-taction"></a>
## class EnglishExplanationFormatter<TAction>

英語の文章化。例："Chose Fire Bolt. Its estimated win rate is 18 pt higher than the runner-up, Heal."

| メンバー | 説明 |
| --- | --- |
| `EnglishExplanationFormatter(IActionNamer<TAction> actionNamer = null, IPlayerNamer playerNamer = null)` |  |
| `static string AssessmentName(Assessment a)` | 形勢の区分の英語。 |
| `string Format(Explanation<TAction> e)` |  |
| `string Format(CounterfactualResult<TAction> r)` |  |

<a id="explaineroptions"></a>
## class ExplainerOptions

`SearchExplainer` の閾値。

| メンバー | 説明 |
| --- | --- |
| `ExplainerOptions()` |  |
| `float AdvantageAbove { get; set; }` | 推定勝率がこれ以上なら有利。 |
| `float DisadvantageBelow { get; set; }` | 推定勝率がこれ以下なら不利。 |
| `float LosingBelow { get; set; }` | 推定勝率がこれ以下なら敗勢。 |
| `int MaxAlternatives { get; set; }` | 候補の最大件数。 |
| `int MaxPredictions { get; set; }` | 相手の予測として挙げる最大件数。 |
| `int MaxPrincipalVariation { get; set; }` | 想定進行の最大手数。 |
| `float MinPredictionProbability { get; set; }` | 相手の予測として挙げる最小の確率。 |
| `int OverratedMaxPriorRank { get; set; }` | 「一見有望な手」とみなす事前確率の順位の上限（この順位以内）。 |
| `float OverratedMinGap { get; set; }` | 「一見有望な手」とみなす、選ばれた手との勝率差の下限。 |
| `float UnderratedMinRatio { get; set; }` | 「読んで見つけた手」とみなす、改善方策 ÷ 事前確率の下限。 |
| `float UniformPriorTolerance { get; set; }` | 事前確率が一様とみなす幅（最大 − 最小がこれ未満なら直感の比較をしない）。 |
| `float WinningAbove { get; set; }` | 推定勝率がこれ以上なら勝勢。 |
| `static ExplainerOptions Default` | 既定の設定（変更しないこと。変えるときは新しく作る）。 |

<a id="explanation-taction"></a>
## class Explanation<TAction>

探索結果の説明（階層 1）。`SearchExplainer` が `SearchResult` を読むだけで作る構造化データ。 ゲームの UI は数値をそのまま表示してもよいし、`IExplanationFormatter` で文章にしてもよい。

| メンバー | 説明 |
| --- | --- |
| `IReadOnlyList<ActionInsight<TAction>> AllActions { get; }` | 全合法手の統計（探索結果と同じ順）。 |
| `IReadOnlyList<ActionInsight<TAction>> Alternatives { get; }` | 選ばれた手以外の主な候補（訪問回数の多い順、最大 `ExplainerOptions.MaxAlternatives` 件）。 |
| `Assessment Assessment { get; }` | 形勢の区分。証明済みならその結果に合わせる。 |
| `ActionInsight<TAction> Best { get; }` | 選ばれた手の統計。 |
| `TAction BestAction { get; }` | 選ばれた手。 |
| `bool HasAction { get; }` | 視点プレイヤーがルートで行動するか（false なら手の説明はなく、形勢と相手の読みだけ）。 |
| `bool HasRunnerUp { get; }` | 次点の手があるか（探索された別の手があるか）。 |
| `IReadOnlyList<IntuitionGap<TAction>> IntuitionGaps { get; }` | 直感（事前確率）と読み（探索）の乖離。 |
| `bool IsProven { get; }` | ルート局面の結果が証明されたか。 |
| `IReadOnlyList<OpponentPrediction<TAction>> OpponentPredictions { get; }` | 同時手番の相手の予測方策（ルートで行動する他のプレイヤーごと）。 |
| `int Player { get; }` | 視点プレイヤー（探索したプレイヤー）。 |
| `IReadOnlyList<PvStep<TAction>> PrincipalVariation { get; }` | 想定進行（最大 `ExplainerOptions.MaxPrincipalVariation` 手）。 |
| `bool PriorsInformative { get; }` | 事前確率が一様でなく、直感と読みの比較に意味があるか。 |
| `ProofStatus ProvenOutcome { get; }` | 証明済みの結果（視点プレイヤーから見た値。未証明なら Unknown）。 |
| `ActionInsight<TAction> RunnerUp { get; }` | 次点の手（選ばれた手以外で訪問回数が最も多い、探索された手）。 |
| `int Simulations { get; }` | 探索のシミュレーション回数。 |
| `bool UsedGumbel { get; }` | Gumbel のルート選択を使ったか（改善方策が softmax(logits + σ(Q)) になっている）。 |
| `float WinRate { get; }` | ルート局面の推定勝率 [0, 1]（視点プレイヤーから見た値）。 |

<a id="explanationformatterbase-taction"></a>
## abstract class ExplanationFormatterBase<TAction>

文章化の共通部分：行動名・プレイヤー名の差し込みと、数値の丸め。 勝率は整数の百分率（「68%」）、勝率の差はポイント（「18pt」）で書き、0.5pt 未満の差は「ほぼ互角」として扱う。

| メンバー | 説明 |
| --- | --- |
| `IActionNamer<TAction> ActionNamer { get; }` | 行動の表示名。 |
| `bool IncludeImprovedPolicy { get; set; }` | 改善方策（Gumbel）の値を文章に含めるか。 |
| `bool IncludePrincipalVariation { get; set; }` | 想定進行を文章に含めるか。 |
| `float NegligibleGap { get; set; }` | この差（勝率の差の絶対値）未満は「ほぼ互角」とみなす。 |
| `IPlayerNamer PlayerNamer { get; }` | プレイヤーの表示名（null 可）。 |
| `string Format(Explanation<TAction> explanation)` |  |
| `string Format(CounterfactualResult<TAction> result)` |  |
| `string Format(CounterfactualReport<TAction> report)` |  |
| `static string Percent(float fraction)` | 勝率などの割合を整数の百分率に（「68」）。 |
| `static string Points(float difference)` | 勝率の差をポイントに（整数。1 未満なら小数 1 桁、「18」「0.7」）。 |

<a id="featuregroups"></a>
## class FeatureGroups

特徴のグループ化（例：盤面の 1 マス = チャンネル数個の特徴、ユニット 1 体 = トークン 1 個）。 Shapley 値はグループを 1 人のプレイヤーとして扱い、IG の帰属はグループごとに合計できる。

| メンバー | 説明 |
| --- | --- |
| `FeatureGroups(int[] groupOf, string[] names = null)` |  |
| `int Count { get; }` | グループの数。 |
| `int FeatureCount { get; }` | 特徴の数。 |
| `int[] GroupOf { get; }` | 特徴ごとのグループ番号。 |
| `int[][] Members { get; }` | グループごとの特徴の番号。 |
| `string[] Names { get; }` | グループの名前（null 可）。 |
| `static FeatureGroups Cells(int height, int width, int channels, string[] names = null)` | 空間入力 [H, W, C]（NHWC）のマス 1 つ（C 個のチャンネル）ずつを 1 グループにする。 |
| `static FeatureGroups Contiguous(int[] sizes, string[] names = null)` | 連続した大きさ sizes[k] の区間を 1 グループずつにする。 |
| `static FeatureGroups Individual(int featureCount, string[] names = null)` | 特徴 1 つずつを 1 グループにする。 |
| `static FeatureGroups Tokens(int tokens, int tokenDim, string[] names = null)` | トークン入力 [tokens, tokenDim] のトークン 1 個ずつを 1 グループにする。 |

<a id="headfusion"></a>
## enum HeadFusion

注意ヘッドの統合の方法。

| 値 | 説明 |
| --- | --- |
| `Mean` | ヘッドの平均（Abnar & Zuidema 2020 の既定）。 |
| `Max` | ヘッドの最大。 |

<a id="hypothesis-tstate"></a>
## class Hypothesis<TState>

反実仮想の 1 つの仮定：名前と、局面の書き換え。

| メンバー | 説明 |
| --- | --- |
| `Hypothesis(string label, Action<TState> edit)` |  |
| `Action<TState> Edit { get; }` | 局面の書き換え。 |
| `string Label { get; }` | 仮定の名前。 |

<a id="iactionnamer-taction"></a>
## interface IActionNamer<TAction>

行動の表示名をゲーム側から差し込む口（例：スロット番号 → 「炎魔法」、マス → 「H8」）。

| メンバー | 説明 |
| --- | --- |
| `string Name(TAction action, int player)` | player が選ぶ行動 action の表示名。 |

<a id="idifferentiablefunction"></a>
## interface IDifferentiableFunction

勾配も返せるスカラー関数。Integrated Gradients に使う。

| メンバー | 説明 |
| --- | --- |
| `float EvaluateWithGradient(ReadOnlySpan<float> input, Span<float> gradient)` | f(input) を返し、∂f/∂input を gradient（長さ `IScalarFunction.InputSize`）に書き込む。 |

<a id="iexplanationformatter-taction"></a>
## interface IExplanationFormatter<TAction>

説明（構造化データ）を文章にする。言語や文体ごとに実装を差し替える。

| メンバー | 説明 |
| --- | --- |
| `string Format(Explanation<TAction> explanation)` | 探索の説明（階層 1）を文章にする。 |
| `string Format(CounterfactualResult<TAction> result)` | 反実仮想の 1 件を文章にする。 |
| `string Format(CounterfactualReport<TAction> report)` | 複数の仮定をまとめた反実仮想を文章にする。 |

<a id="integratedgradients"></a>
## static class IntegratedGradients

階層 2：Integrated Gradients（Sundararajan ほか 2017）。基準点 x′ から入力 x までの直線上で勾配を積分し、 寄与 φ_i = (x_i − x′_i) ∫₀¹ ∂f/∂x_i(x′ + α(x − x′)) dα を求める。 完全性 Σφ_i = f(x) − f(x′) が数学的に成り立ち、離散化の誤差を `AttributionResult.CompletenessError` で返す。 関数を評価するだけで、ネットの重みは変更しない。

| メンバー | 説明 |
| --- | --- |
| `static AttributionResult Attribute(IDifferentiableFunction function, ReadOnlySpan<float> input, ReadOnlySpan<float> baseline = null, int steps = 64, IntegrationRule rule = Midpoint)` | 帰属を計算する。 |
| `static AttributionResult AttributeAdaptive(IDifferentiableFunction function, ReadOnlySpan<float> input, ReadOnlySpan<float> baseline = null, float relativeTolerance = 0.001f, int maxEvaluations = 4096, int pointsPerSegment = 4)` | 適応的な積分で帰属を計算する（推奨）。区間 [a, b] ごとに Gauss–Legendre で勾配を積分し、 その区間の完全性 Σ(x_i − x′_i)∫_a^b ∂f/∂x_i = f(b) − f(a) の誤差を測る。誤差の合計が目標を超える間、 誤差が最大の区間を 2 分割する（大域的な適応求積。評価回数の上限に達したら打ち切る）。 LayerNorm を含むネットで基準点が 0 付近（分散がほぼ 0）のときのように、経路の一部で出力が急に変わる場合でも 完全性誤差を目標内に収められる（固定の分割では収束しないことがある）。 |
| `static AttributionResult AttributeAveraged(IDifferentiableFunction function, ReadOnlySpan<float> input, float[][] baselines, int steps = 64, IntegrationRule rule = Midpoint)` | 複数の基準点で計算して平均する（Expected Gradients 風）。完全性は「f(x) − 基準点での出力の平均」に対して成り立つ。 |

<a id="integrationrule"></a>
## enum IntegrationRule

積分の離散化の方法。

| 値 | 説明 |
| --- | --- |
| `Midpoint` | 中点則（区間の中点で勾配を取る。端点を評価しない）。 |
| `Trapezoid` | 台形則（両端を含む steps + 1 点）。 |
| `GaussLegendre` | Gauss–Legendre 求積（滑らかな関数では少ない点数で高精度。steps は 1〜16）。 |

<a id="intuitiongap-taction"></a>
## struct IntuitionGap<TAction>

直感と読みの乖離の 1 件。

| メンバー | 説明 |
| --- | --- |
| `IntuitionGap(IntuitionGapKind kind, ActionInsight<TAction> insight)` |  |
| `ActionInsight<TAction> Insight { get; }` | 対象の手の統計。 |
| `IntuitionGapKind Kind { get; }` | 乖離の種類。 |

<a id="intuitiongapkind"></a>
## enum IntuitionGapKind

直感（事前確率）と読み（探索）の乖離の種類。

| 値 | 説明 |
| --- | --- |
| `Overrated` | 直感では有望だが、読むと勝率が下がる手（一見よさそうな手）。 |
| `Underrated` | 直感では目立たないが、読むと有望な手（読んで見つけた手）。 |

<a id="iplayernamer"></a>
## interface IPlayerNamer

プレイヤー（席）の表示名をゲーム側から差し込む口。

| メンバー | 説明 |
| --- | --- |
| `string Name(int player)` | 席 player の表示名。 |

<a id="iscalarfunction"></a>
## interface IScalarFunction

説明の対象になるスカラー関数 f(x)（ネットの価値、ロジット、任意の評価関数など）。Shapley 値はこれだけで計算できる。

| メンバー | 説明 |
| --- | --- |
| `int InputSize { get; }` | 入力の要素数。 |
| `float Evaluate(ReadOnlySpan<float> input)` | f(input) を返す。input を変更してはいけない。 |

<a id="japaneseexplanationformatter-taction"></a>
## class JapaneseExplanationFormatter<TAction>

日本語の文章化。例：「炎魔法を選びました。次点の回復より勝率が 18pt 高い見込みです。形勢は有利で、推定勝率は 68% です。」

| メンバー | 説明 |
| --- | --- |
| `JapaneseExplanationFormatter(IActionNamer<TAction> actionNamer = null, IPlayerNamer playerNamer = null)` |  |
| `static string AssessmentName(Assessment a)` | 形勢の区分の日本語。 |
| `string Format(Explanation<TAction> e)` |  |
| `string Format(CounterfactualResult<TAction> r)` |  |

<a id="networkfunction"></a>
## class NetworkFunction

ネットワークの 1 つの出力を、入力（符号化した局面 1 件）のスカラー関数として扱う。IG・Shapley の対象にする。 値だけの評価は推論モードのテープで行い、ネットを読むだけ。勾配はネットの内部の複製（重みを毎回写す）で逆伝播するので、 元のネットの重みも勾配バッファも変わらない（学習中のネットに対して説明を求めても学習に影響しない）。 このクラスはスレッドセーフではない。

| メンバー | 説明 |
| --- | --- |
| `int AuxHead { get; }` | 補助ヘッドの番号（`NetworkTargetKind.Aux` のとき）。 |
| `int Index { get; }` | 対象の番号（席・行動・補助出力）。 |
| `int InputSize { get; }` | 入力の要素数（`Network.InputSize`）。 |
| `NetworkTargetKind Kind { get; }` | 対象の種類。 |
| `static NetworkFunction Aux(Network network, int head, int index, int tokenCount = -1)` | 補助ヘッド head の index 番目の出力（Categorical・Binary はロジット、Regression は値）。 |
| `float Evaluate(ReadOnlySpan<float> input)` |  |
| `float EvaluateWithGradient(ReadOnlySpan<float> input, Span<float> gradient)` |  |
| `static NetworkFunction PolicyLogit(Network network, int actionIndex, int tokenCount = -1)` | 方策ロジット（行動空間の番号 actionIndex）。 |
| `static NetworkFunction Value(Network network, int seatOffset = 0, int tokenCount = -1)` | 価値（視点プレイヤーから見た値。WDL なら W − L、席相対なら seatOffset 番目＝視点から数えた席）。 |

<a id="networktargetkind"></a>
## enum NetworkTargetKind

ネットのどの出力を説明するか。

| 値 | 説明 |
| --- | --- |
| `Value` | 価値：WDL なら W − L（勝ち確率 − 負け確率）、席相対なら指定した席の値。 |
| `PolicyLogit` | 方策ロジットの 1 つ（行動空間の番号）。 |
| `Aux` | 補助ヘッドの出力の 1 つ。 |

<a id="opponentprediction-taction"></a>
## class OpponentPrediction<TAction>

あるプレイヤー（同時手番の相手）の予測方策。確率の高い順。

| メンバー | 説明 |
| --- | --- |
| `OpponentPrediction(int player, IReadOnlyList<PredictedAction<TAction>> actions)` |  |
| `IReadOnlyList<PredictedAction<TAction>> Actions { get; }` | 予測した行動（確率の高い順。`ExplainerOptions.MinPredictionProbability` 未満は除く）。 |
| `int Player { get; }` | 席番号。 |

<a id="playernamer"></a>
## static class PlayerNamer

`IPlayerNamer` の作成補助。

| メンバー | 説明 |
| --- | --- |
| `static IPlayerNamer From(string[] names)` | 名前の配列から作る（範囲外は番号）。 |

<a id="predictedaction-taction"></a>
## struct PredictedAction<TAction>

相手の予測方策の 1 手。

| メンバー | 説明 |
| --- | --- |
| `PredictedAction(TAction action, float probability)` |  |
| `TAction Action { get; }` | 行動。 |
| `float Probability { get; }` | 選ばれると予測した確率。 |

<a id="scalarfunction"></a>
## static class ScalarFunction

関数から `IScalarFunction` を作る補助。

| メンバー | 説明 |
| --- | --- |
| `static IScalarFunction From(int inputSize, Func<float[], float> f)` | 配列を受け取る関数から作る（関数は渡された配列を変更してはいけない）。 |
| `static IDifferentiableFunction From(int inputSize, Func<float[], float> f, Func<float[], float[], float> gradient)` | 値と勾配の関数から作る。gradient は (入力, 勾配の書き込み先) → 値。 |

<a id="searchexplainer"></a>
## static class SearchExplainer

階層 1：探索の説明。`SearchResult` を読むだけで「なぜこの手か」を構造化データ（`Explanation`）にする。 形勢、次点との対比、直感と読みの乖離、相手の読み、想定進行、証明済みの勝敗、改善方策を含む。 探索をやり直さず、探索結果も変更しない（すべての評価器で使える）。

| メンバー | 説明 |
| --- | --- |
| `static Assessment AssessmentOf(float winRate, ExplainerOptions options = null)` | 推定勝率から形勢の区分を決める。 |
| `static Explanation<TAction> Explain<TAction>(SearchResult<TAction> result, ExplainerOptions options = null)` | 探索結果から説明を作る。 |
| `static float[] PredictedDistribution<TAction>(PlayerPolicy<TAction> policy)` | 相手の予測方策：改善方策（同時手番の Regret Matching では平均方策）があればそれを、なければ訪問分布を使う。 |
| `static float WinRateOf<TAction>(ActionStats<TAction> s)` | ある手の推定勝率。証明済みならその値（勝ち 1、負け 0、引き分け 0.5）、未訪問なら 0.5。 |

<a id="shapleyvalues"></a>
## static class ShapleyValues

階層 2：Shapley 値。任意の関数 f について、各特徴（またはグループ）を「基準点の値から入力の値に変える」プレイヤーとみなし、 全ての加わる順序での限界貢献の平均を寄与とする。効率性 Σφ = f(x) − f(x′) が成り立つ（厳密計算でも順列サンプリングでも）。 ネットでなくても（ヒューリスティック評価関数でも）使える。関数を評価するだけで何も変更しない。

| メンバー | 説明 |
| --- | --- |
| `static AttributionResult Exact(IScalarFunction function, ReadOnlySpan<float> input, ReadOnlySpan<float> baseline = null, FeatureGroups groups = null)` | 厳密計算。全 2^G 個の部分集合で f を評価し、φ_i = Σ_S \|S\|!(G−\|S\|−1)!/G! · (v(S∪{i}) − v(S)) を求める。 |
| `static AttributionResult Sample(IScalarFunction function, ReadOnlySpan<float> input, ReadOnlySpan<float> baseline, FeatureGroups groups, int permutations, IRng rng, bool antithetic = true)` | 順列サンプリングによる近似。ランダムな順序でグループを基準点から入力へ変えていき、限界貢献を平均する。 各順列で貢献の合計が f(x) − f(x′) になるので、近似でも効率性は（丸め誤差を除いて）厳密に成り立つ。 |
| `const int MaxExactPlayers` | 厳密計算で扱えるプレイヤー（グループ）数の上限（2^n 回の評価が必要）。 |

