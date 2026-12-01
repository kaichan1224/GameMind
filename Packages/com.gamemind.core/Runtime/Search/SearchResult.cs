using System.Collections.Generic;

namespace GameMind
{
    /// <summary>ルートでのある行動の統計。</summary>
    public readonly struct ActionStats<TAction>
    {
        public ActionStats(TAction action, int visits, float meanValue, float prior)
        {
            Action = action;
            Visits = visits;
            MeanValue = meanValue;
            Prior = prior;
        }

        public TAction Action { get; }

        /// <summary>この手が探索された回数。</summary>
        public int Visits { get; }

        /// <summary>この手を選んだプレイヤーから見た平均価値 [-1, 1]。未訪問なら 0。</summary>
        public float MeanValue { get; }

        /// <summary>評価器が与えた事前確率（正規化済み）。</summary>
        public float Prior { get; }

        /// <summary>価値を勝率 [0, 1] に換算した値。</summary>
        public float WinRate => (MeanValue + 1f) * 0.5f;

        public override string ToString() => $"{Action}: visits={Visits}, value={MeanValue:F3}, prior={Prior:F3}";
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

        /// <summary>視点プレイヤーから見たルートの推定勝率 [0, 1]。</summary>
        public float RootWinRate => RootValues == null ? 0.5f : (RootValues[Player] + 1f) * 0.5f;
    }
}
