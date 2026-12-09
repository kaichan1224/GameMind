using System.Collections.Generic;

namespace GameMind.Explainability
{
    /// <summary>形勢の大まかな区分（視点プレイヤーから見た推定勝率による）。</summary>
    public enum Assessment
    {
        /// <summary>負けがほぼ確実（推定勝率が <see cref="ExplainerOptions.LosingBelow"/> 以下）。</summary>
        Losing,

        /// <summary>不利。</summary>
        Disadvantage,

        /// <summary>互角。</summary>
        Even,

        /// <summary>有利。</summary>
        Advantage,

        /// <summary>勝ちがほぼ確実（推定勝率が <see cref="ExplainerOptions.WinningAbove"/> 以上）。</summary>
        Winning,
    }

    /// <summary>直感（事前確率）と読み（探索）の乖離の種類。</summary>
    public enum IntuitionGapKind
    {
        /// <summary>直感では有望だが、読むと勝率が下がる手（一見よさそうな手）。</summary>
        Overrated,

        /// <summary>直感では目立たないが、読むと有望な手（読んで見つけた手）。</summary>
        Underrated,
    }

    /// <summary>ある手の探索統計を、説明に使いやすい形にしたもの。</summary>
    public readonly struct ActionInsight<TAction>
    {
        public ActionInsight(TAction action, int visits, float visitShare, float winRate, float prior, int priorRank,
            float improvedPolicy, ProofStatus proof, float winRateGap)
            : this(action, visits, visitShare, winRate, prior, priorRank, improvedPolicy, proof, winRateGap, float.NaN)
        {
        }

        /// <summary>標準誤差つきで作る（winRateStdError は推定勝率の標準誤差、求められなければ NaN）。</summary>
        public ActionInsight(TAction action, int visits, float visitShare, float winRate, float prior, int priorRank,
            float improvedPolicy, ProofStatus proof, float winRateGap, float winRateStdError)
        {
            Action = action;
            Visits = visits;
            VisitShare = visitShare;
            WinRate = winRate;
            Prior = prior;
            PriorRank = priorRank;
            ImprovedPolicy = improvedPolicy;
            Proof = proof;
            WinRateGap = winRateGap;
            WinRateStdError = winRateStdError;
            Outcomes = null;
            OutcomeSpread = float.NaN;
        }

        private ActionInsight(ActionInsight<TAction> a, IReadOnlyList<ChanceOutcomeStats> outcomes, float minProbability)
            : this(a.Action, a.Visits, a.VisitShare, a.WinRate, a.Prior, a.PriorRank, a.ImprovedPolicy, a.Proof, a.WinRateGap, a.WinRateStdError)
        {
            Outcomes = outcomes;
            float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
            int used = 0;
            if (outcomes != null)
            {
                for (int i = 0; i < outcomes.Count; i++)
                {
                    var o = outcomes[i];
                    if (o.Visits <= 0 || o.Probability < minProbability) continue;
                    used++;
                    if (o.WinRate < lo) lo = o.WinRate;
                    if (o.WinRate > hi) hi = o.WinRate;
                }
            }
            OutcomeSpread = used >= 2 ? hi - lo : float.NaN;
        }

        /// <summary>
        /// 乱数の結果別の統計を付けた複製を返す。<see cref="OutcomeSpread"/> は確率が minProbability 以上の結果だけで求める。
        /// </summary>
        public ActionInsight<TAction> WithOutcomes(IReadOnlyList<ChanceOutcomeStats> outcomes, float minProbability = 0.05f) =>
            new ActionInsight<TAction>(this, outcomes, minProbability);

        /// <summary>行動。</summary>
        public TAction Action { get; }

        /// <summary>探索された回数。</summary>
        public int Visits { get; }

        /// <summary>全訪問に占める割合 [0, 1]。</summary>
        public float VisitShare { get; }

        /// <summary>この手を選んだときの推定勝率 [0, 1]（未訪問なら 0.5）。</summary>
        public float WinRate { get; }

        /// <summary>事前確率（評価器の直感）。</summary>
        public float Prior { get; }

        /// <summary>事前確率の順位（1 が最大）。</summary>
        public int PriorRank { get; }

        /// <summary>探索による改善方策の確率（Gumbel・Regret Matching の平均方策・訪問分布）。</summary>
        public float ImprovedPolicy { get; }

        /// <summary>MCTS-Solver による証明済みの結果。</summary>
        public ProofStatus Proof { get; }

        /// <summary>選ばれた手との推定勝率の差（選ばれた手 − この手、[−1, 1]）。選ばれた手自身は 0。</summary>
        public float WinRateGap { get; }

        /// <summary>推定勝率の標準誤差（訪問が 2 回未満・探索が求めていなければ NaN）。目安の値。</summary>
        public float WinRateStdError { get; }

        /// <summary>この手の直後の乱数の結果別の統計（確率の高い順。乱数がなければ null）。</summary>
        public IReadOnlyList<ChanceOutcomeStats> Outcomes { get; }

        /// <summary>結果による推定勝率の幅（最大 − 最小。結果が 2 つ未満なら NaN）。大きいほど「運に賭けた手」。</summary>
        public float OutcomeSpread { get; }

        /// <summary>探索されたか（未訪問の手の勝率は推定値ではない）。</summary>
        public bool WasSearched => Visits > 0;

        public override string ToString() => $"{Action}: visits={Visits} ({VisitShare:P0}), win={WinRate:P1}, prior={Prior:P1} (#{PriorRank}), gap={WinRateGap * 100f:F1}pt" + (Proof != ProofStatus.Unknown ? ", " + Proof : "");
    }

    /// <summary>直感と読みの乖離の 1 件。</summary>
    public readonly struct IntuitionGap<TAction>
    {
        public IntuitionGap(IntuitionGapKind kind, ActionInsight<TAction> insight)
        {
            Kind = kind;
            Insight = insight;
        }

        /// <summary>乖離の種類。</summary>
        public IntuitionGapKind Kind { get; }

        /// <summary>対象の手の統計。</summary>
        public ActionInsight<TAction> Insight { get; }

        public override string ToString() => Kind + " " + Insight;
    }

    /// <summary>相手の予測方策の 1 手。</summary>
    public readonly struct PredictedAction<TAction>
    {
        public PredictedAction(TAction action, float probability)
        {
            Action = action;
            Probability = probability;
        }

        /// <summary>行動。</summary>
        public TAction Action { get; }

        /// <summary>選ばれると予測した確率。</summary>
        public float Probability { get; }

        public override string ToString() => $"{Action}: {Probability:P0}";
    }

    /// <summary>あるプレイヤー（同時手番の相手）の予測方策。確率の高い順。</summary>
    public sealed class OpponentPrediction<TAction>
    {
        public OpponentPrediction(int player, IReadOnlyList<PredictedAction<TAction>> actions)
        {
            Player = player;
            Actions = actions;
        }

        /// <summary>席番号。</summary>
        public int Player { get; }

        /// <summary>予測した行動（確率の高い順。<see cref="ExplainerOptions.MinPredictionProbability"/> 未満は除く）。</summary>
        public IReadOnlyList<PredictedAction<TAction>> Actions { get; }
    }

    /// <summary>
    /// 探索結果の説明（階層 1）。<see cref="SearchExplainer"/> が <see cref="SearchResult{TAction}"/> を読むだけで作る構造化データ。
    /// ゲームの UI は数値をそのまま表示してもよいし、<see cref="IExplanationFormatter{TAction}"/> で文章にしてもよい。
    /// </summary>
    public sealed class Explanation<TAction>
    {
        internal Explanation() { }

        /// <summary>視点プレイヤー（探索したプレイヤー）。</summary>
        public int Player { get; internal set; }

        /// <summary>視点プレイヤーがルートで行動するか（false なら手の説明はなく、形勢と相手の読みだけ）。</summary>
        public bool HasAction { get; internal set; }

        /// <summary>選ばれた手。</summary>
        public TAction BestAction { get; internal set; }

        /// <summary>選ばれた手の統計。</summary>
        public ActionInsight<TAction> Best { get; internal set; }

        /// <summary>次点の手があるか（探索された別の手があるか）。</summary>
        public bool HasRunnerUp { get; internal set; }

        /// <summary>次点の手（選ばれた手以外で訪問回数が最も多い、探索された手）。</summary>
        public ActionInsight<TAction> RunnerUp { get; internal set; }

        /// <summary>
        /// 次点との勝率差の誤差幅（<see cref="ExplainerOptions.ConfidenceZ"/> × 2 手の標準誤差の合成。求められなければ NaN）。
        /// </summary>
        public float RunnerUpGapMargin { get; internal set; }

        /// <summary>
        /// 次点との勝率差が誤差幅の内側にあるか（「どちらがよいかは探索の誤差の範囲」）。
        /// 証明済みの手や、誤差幅が求められないときは false。
        /// </summary>
        public bool RunnerUpWithinNoise { get; internal set; }

        /// <summary>選ばれた手が運に大きく左右されるか（<see cref="ActionInsight{TAction}.OutcomeSpread"/> が <see cref="ExplainerOptions.RiskySpread"/> 以上）。</summary>
        public bool BestIsRisky { get; internal set; }

        /// <summary>選んだ手の読みが浅く（訪問回数が <see cref="ExplainerOptions.ShallowVisits"/> 未満）、勝率は参考値か。</summary>
        public bool IsShallow { get; internal set; }

        /// <summary>選ばれた手以外の主な候補（訪問回数の多い順、最大 <see cref="ExplainerOptions.MaxAlternatives"/> 件）。</summary>
        public IReadOnlyList<ActionInsight<TAction>> Alternatives { get; internal set; }

        /// <summary>全合法手の統計（探索結果と同じ順）。</summary>
        public IReadOnlyList<ActionInsight<TAction>> AllActions { get; internal set; }

        /// <summary>ルート局面の推定勝率 [0, 1]（視点プレイヤーから見た値）。</summary>
        public float WinRate { get; internal set; }

        /// <summary>形勢の区分。証明済みならその結果に合わせる。</summary>
        public Assessment Assessment { get; internal set; }

        /// <summary>直感（事前確率）と読み（探索）の乖離。</summary>
        public IReadOnlyList<IntuitionGap<TAction>> IntuitionGaps { get; internal set; }

        /// <summary>事前確率が一様でなく、直感と読みの比較に意味があるか。</summary>
        public bool PriorsInformative { get; internal set; }

        /// <summary>同時手番の相手の予測方策（ルートで行動する他のプレイヤーごと）。</summary>
        public IReadOnlyList<OpponentPrediction<TAction>> OpponentPredictions { get; internal set; }

        /// <summary>想定進行（最大 <see cref="ExplainerOptions.MaxPrincipalVariation"/> 手）。</summary>
        public IReadOnlyList<PvStep<TAction>> PrincipalVariation { get; internal set; }

        /// <summary>ルート局面の結果が証明されたか。</summary>
        public bool IsProven { get; internal set; }

        /// <summary>証明済みの結果（視点プレイヤーから見た値。未証明なら Unknown）。</summary>
        public ProofStatus ProvenOutcome { get; internal set; }

        /// <summary>Gumbel のルート選択を使ったか（改善方策が softmax(logits + σ(Q)) になっている）。</summary>
        public bool UsedGumbel { get; internal set; }

        /// <summary>探索のシミュレーション回数。</summary>
        public int Simulations { get; internal set; }

        public override string ToString()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("player ").Append(Player).Append(", win ").Append(WinRate.ToString("P1")).Append(" (").Append(Assessment).Append(')');
            if (HasAction) sb.Append(", best ").Append(Best);
            if (HasRunnerUp) sb.Append(", runner-up ").Append(RunnerUp);
            if (IsProven) sb.Append(", proven ").Append(ProvenOutcome);
            return sb.ToString();
        }
    }

    /// <summary><see cref="SearchExplainer"/> の閾値。</summary>
    public sealed class ExplainerOptions
    {
        /// <summary>既定の設定（変更しないこと。変えるときは新しく作る）。</summary>
        public static readonly ExplainerOptions Default = new ExplainerOptions();

        /// <summary>候補の最大件数。</summary>
        public int MaxAlternatives { get; set; } = 3;

        /// <summary>想定進行の最大手数。</summary>
        public int MaxPrincipalVariation { get; set; } = 6;

        /// <summary>相手の予測として挙げる最小の確率。</summary>
        public float MinPredictionProbability { get; set; } = 0.05f;

        /// <summary>相手の予測として挙げる最大件数。</summary>
        public int MaxPredictions { get; set; } = 3;

        /// <summary>推定勝率がこれ以上なら勝勢。</summary>
        public float WinningAbove { get; set; } = 0.85f;

        /// <summary>推定勝率がこれ以上なら有利。</summary>
        public float AdvantageAbove { get; set; } = 0.6f;

        /// <summary>推定勝率がこれ以下なら不利。</summary>
        public float DisadvantageBelow { get; set; } = 0.4f;

        /// <summary>推定勝率がこれ以下なら敗勢。</summary>
        public float LosingBelow { get; set; } = 0.15f;

        /// <summary>「一見有望な手」とみなす事前確率の順位の上限（この順位以内）。</summary>
        public int OverratedMaxPriorRank { get; set; } = 2;

        /// <summary>「一見有望な手」とみなす、選ばれた手との勝率差の下限。</summary>
        public float OverratedMinGap { get; set; } = 0.05f;

        /// <summary>「読んで見つけた手」とみなす、改善方策 ÷ 事前確率の下限。</summary>
        public float UnderratedMinRatio { get; set; } = 2f;

        /// <summary>
        /// 「読んで見つけた手」とみなす、選ばれた手の事前確率 ÷ 事前確率の首位の上限。
        /// 首位とほぼ同じ確率の手（直感でも有力だった手）を「目立たない手」と呼ばないため。
        /// </summary>
        public float UnderratedMaxPriorShare { get; set; } = 0.5f;

        /// <summary>事前確率が一様とみなす幅（最大 − 最小がこれ未満なら直感の比較をしない）。</summary>
        public float UniformPriorTolerance { get; set; } = 1e-3f;

        /// <summary>
        /// 次点との差を「誤差の範囲」とみなす幅の係数（標準誤差の何倍か。既定 1.96 ≒ 95%）。0 以下なら判定しない。
        /// </summary>
        public float ConfidenceZ { get; set; } = 1.96f;

        /// <summary>誤差幅が求められないとき「ほぼ同じ」とみなす勝率差（既定 0.005 = 0.5pt。文章化の NegligibleGap と同じ）。</summary>
        public float NegligibleGap { get; set; } = 0.005f;

        /// <summary>対比の説明で「ほとんど読まれていない」とみなす訪問回数の下限（既定 10）。</summary>
        public int FoilMinVisits { get; set; } = 10;

        /// <summary>対比の説明で「ほとんど読まれていない」とみなす訪問の割合の下限（既定 0.02）。</summary>
        public float FoilMinVisitShare { get; set; } = 0.02f;

        /// <summary>「運に大きく左右される手」とみなす、乱数の結果による推定勝率の幅の下限（既定 0.2 = 20pt）。</summary>
        public float RiskySpread { get; set; } = 0.2f;

        /// <summary>結果による勝率の幅に含める結果の確率の下限（既定 0.05。めったに起きない結果で幅を広げないため）。</summary>
        public float RiskMinProbability { get; set; } = 0.05f;

        /// <summary>選んだ手の訪問回数がこれ未満なら「読みが浅いので参考値」と添える（既定 20。0 なら添えない）。証明済みの局面では添えない。</summary>
        public int ShallowVisits { get; set; } = 20;
    }
}
