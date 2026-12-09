using System;
using System.Collections.Generic;

namespace GameMind
{
    /// <summary>ルートでのある行動の統計。</summary>
    public readonly struct ActionStats<TAction>
    {
        public ActionStats(TAction action, int visits, float meanValue, float prior)
            : this(action, visits, meanValue, prior, 0f, ProofStatus.Unknown)
        {
        }

        public ActionStats(TAction action, int visits, float meanValue, float prior, float improvedPolicy, ProofStatus proof)
            : this(action, visits, meanValue, prior, improvedPolicy, proof, float.NaN)
        {
        }

        /// <summary>標準誤差つきで作る（valueStdError は平均価値の標準誤差、求められなければ NaN）。</summary>
        public ActionStats(TAction action, int visits, float meanValue, float prior, float improvedPolicy, ProofStatus proof, float valueStdError)
        {
            Action = action;
            Visits = visits;
            MeanValue = meanValue;
            Prior = prior;
            ImprovedPolicy = improvedPolicy;
            Proof = proof;
            ValueStdError = valueStdError;
            Outcomes = null;
        }

        private ActionStats(ActionStats<TAction> s, IReadOnlyList<ChanceOutcomeStats> outcomes)
        {
            Action = s.Action;
            Visits = s.Visits;
            MeanValue = s.MeanValue;
            Prior = s.Prior;
            ImprovedPolicy = s.ImprovedPolicy;
            Proof = s.Proof;
            ValueStdError = s.ValueStdError;
            Outcomes = outcomes;
        }

        /// <summary>結果別の統計を付けた複製を返す。</summary>
        public ActionStats<TAction> WithOutcomes(IReadOnlyList<ChanceOutcomeStats> outcomes) => new ActionStats<TAction>(this, outcomes);

        public TAction Action { get; }

        /// <summary>この手が探索された回数。</summary>
        public int Visits { get; }

        /// <summary>この手を選んだプレイヤーから見た平均価値 [-1, 1]。未訪問なら 0。</summary>
        public float MeanValue { get; }

        /// <summary>評価器が与えた事前確率（正規化済み）。</summary>
        public float Prior { get; }

        /// <summary>
        /// 探索による改善方策（合計 1）。Gumbel 有効時は softmax(logits + σ(completed Q))、
        /// 同時手番の Regret Matching では平均方策、それ以外は訪問回数の分布。学習の方策教師に使う。
        /// </summary>
        public float ImprovedPolicy { get; }

        /// <summary>MCTS-Solver による、この手を選んだプレイヤーから見た証明済みの結果。</summary>
        public ProofStatus Proof { get; }

        /// <summary>価値を勝率 [0, 1] に換算した値。</summary>
        public float WinRate => (MeanValue + 1f) * 0.5f;

        /// <summary>
        /// <see cref="MeanValue"/> の標準誤差（シミュレーションごとの価値の標本標準偏差 ÷ √訪問回数）。
        /// 訪問が 2 回未満か、探索が求めていなければ NaN。MCTS のシミュレーションは独立ではない（方策が途中で変わる）ので目安の値。
        /// </summary>
        public float ValueStdError { get; }

        /// <summary>
        /// この手の直後の乱数の結果（グループ）ごとの確率と価値（確率の高い順）。明示チャンスノード（<see cref="SearchConfig.UseChanceNodes"/>）を使い、
        /// ルールが <see cref="IChanceOutcomes{TState,TAction}"/> を実装したときだけ、ルートの視点プレイヤーの手に付く。結果が 1 通りなら null。
        /// </summary>
        public IReadOnlyList<ChanceOutcomeStats> Outcomes { get; }

        /// <summary><see cref="WinRate"/> の標準誤差（<see cref="ValueStdError"/> の半分。求められなければ NaN）。</summary>
        public float WinRateStdError => ValueStdError * 0.5f;

        /// <summary>value の和・2 乗の和・回数から標準誤差を求める（2 回未満なら NaN）。</summary>
        public static float StdError(double sum, double sumSquares, int visits)
        {
            if (visits < 2) return float.NaN;
            double mean = sum / visits;
            double variance = Math.Max(0.0, sumSquares / visits - mean * mean) * visits / (visits - 1);
            return (float)Math.Sqrt(variance / visits);
        }

        public override string ToString() => $"{Action}: visits={Visits}, value={MeanValue:F3}, prior={Prior:F3}, policy={ImprovedPolicy:F3}" + (Proof != ProofStatus.Unknown ? $", {Proof}" : "");
    }

    /// <summary>ある手の直後の乱数の結果（グループ）1 つの統計。</summary>
    public readonly struct ChanceOutcomeStats
    {
        public ChanceOutcomeStats(int outcome, float probability, int visits, float meanValue)
        {
            Outcome = outcome;
            Probability = probability;
            Visits = visits;
            MeanValue = meanValue;
        }

        /// <summary>結果の識別子（<see cref="IPlayerChanceOutcomes"/> があればプレイヤー自身の結果のグループ）。</summary>
        public int Outcome { get; }

        /// <summary>この結果が起こる確率（同時手番なら相手の手の訪問の割合で重みづけ）。</summary>
        public float Probability { get; }

        /// <summary>この結果のあとを探索した回数。</summary>
        public int Visits { get; }

        /// <summary>この結果のあとの、手を選んだプレイヤーから見た平均価値 [-1, 1]（未訪問なら NaN）。</summary>
        public float MeanValue { get; }

        /// <summary>この結果のあとの推定勝率 [0, 1]（未訪問なら NaN）。</summary>
        public float WinRate => (MeanValue + 1f) * 0.5f;

        public override string ToString() => $"{Outcome}: p={Probability:F3}, visits={Visits}, win={WinRate:P1}";
    }

    /// <summary>MCTS-Solver による証明の状態（その手を選んだプレイヤーから見た結果）。</summary>
    public enum ProofStatus
    {
        /// <summary>未証明。</summary>
        Unknown,

        /// <summary>勝ちが確定。</summary>
        Win,

        /// <summary>勝ちでも負けでもない値で確定（引き分けなど）。</summary>
        Draw,

        /// <summary>負けが確定。</summary>
        Loss,
    }

    /// <summary>あるプレイヤーのルートでの方策（同時手番では相手の予測方策にもなる）。</summary>
    public sealed class PlayerPolicy<TAction>
    {
        public PlayerPolicy(int player, IReadOnlyList<ActionStats<TAction>> actions)
        {
            Player = player;
            Actions = actions;
        }

        public int Player { get; }

        public IReadOnlyList<ActionStats<TAction>> Actions { get; }

        /// <summary>訪問回数の分布（合計 1）。</summary>
        public float[] VisitDistribution()
        {
            var d = new float[Actions.Count];
            int total = 0;
            for (int i = 0; i < Actions.Count; i++) total += Actions[i].Visits;
            for (int i = 0; i < d.Length; i++) d[i] = total > 0 ? (float)Actions[i].Visits / total : 1f / d.Length;
            return d;
        }
    }

    /// <summary>想定進行の 1 手。</summary>
    public readonly struct PvStep<TAction>
    {
        public PvStep(int player, TAction action, int visits)
        {
            Player = player;
            Action = action;
            Visits = visits;
        }

        public int Player { get; }

        public TAction Action { get; }

        public int Visits { get; }

        public override string ToString() => $"P{Player}:{Action}";
    }

    /// <summary>
    /// 探索結果。最善手だけでなく、説明に必要な統計（各手の訪問回数・価値・事前確率、
    /// 相手の予測方策、想定進行）を保持する。説明層はこれを読むだけで理由を組み立てられる。
    /// </summary>
    public sealed class SearchResult<TAction>
    {
        internal SearchResult() { }

        /// <summary>探索したプレイヤー（視点）。</summary>
        public int Player { get; internal set; }

        /// <summary>選ばれた手。視点プレイヤーがルートで手番でないときは既定値。</summary>
        public TAction BestAction { get; internal set; }

        /// <summary>視点プレイヤーがルートで行動するか。</summary>
        public bool HasAction { get; internal set; }

        /// <summary>視点プレイヤーの各合法手の統計（訪問回数の多い順）。</summary>
        public IReadOnlyList<ActionStats<TAction>> Actions { get; internal set; }

        /// <summary>ルートで行動する全プレイヤーの方策（視点プレイヤーを含む）。</summary>
        public IReadOnlyList<PlayerPolicy<TAction>> RootPolicies { get; internal set; }

        /// <summary>ルート局面の各席の推定価値 [-1, 1]。</summary>
        public float[] RootValues { get; internal set; }

        /// <summary>想定進行（最善応酬手順）。</summary>
        public IReadOnlyList<PvStep<TAction>> PrincipalVariation { get; internal set; }

        /// <summary>実行したシミュレーション回数。</summary>
        public int Simulations { get; internal set; }

        /// <summary>探索にかかった時間（ミリ秒）。</summary>
        public double ElapsedMilliseconds { get; internal set; }

        /// <summary>作られたノード数。</summary>
        public int NodeCount { get; internal set; }

        /// <summary>ルート局面の結果が MCTS-Solver で証明されたか。</summary>
        public bool IsProven { get; internal set; }

        /// <summary>証明済みのときの各席の報酬（未証明なら null）。</summary>
        public float[] ProvenValues { get; internal set; }

        /// <summary>Gumbel のルート選択を使ったか。</summary>
        public bool UsedGumbel { get; internal set; }

        /// <summary>木の再利用で引き継いだ、探索開始時のルートの訪問回数。</summary>
        public int ReusedVisits { get; internal set; }

        /// <summary>視点プレイヤーの改善方策（<see cref="Actions"/> と同じ順）。</summary>
        public float[] ImprovedPolicy()
        {
            var d = new float[Actions.Count];
            for (int i = 0; i < d.Length; i++) d[i] = Actions[i].ImprovedPolicy;
            return d;
        }

        /// <summary>視点プレイヤーから見たルートの推定勝率 [0, 1]。</summary>
        public float RootWinRate => RootValues == null ? 0.5f : (RootValues[Player] + 1f) * 0.5f;
    }
}
