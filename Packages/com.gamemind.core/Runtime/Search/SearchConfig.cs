using System;

namespace GameMind
{
    /// <summary>
    /// 探索に使える予算。シミュレーション回数と時間の両方を指定した場合は、先に尽きた方で止まる。
    /// </summary>
    public readonly struct SearchBudget
    {
        public SearchBudget(int maxSimulations, double maxMilliseconds)
        {
            if (maxSimulations <= 0 && maxMilliseconds <= 0)
                throw new ArgumentException("Either maxSimulations or maxMilliseconds must be positive.");
            MaxSimulations = maxSimulations;
            MaxMilliseconds = maxMilliseconds;
        }

        /// <summary>シミュレーション回数の上限（0 以下なら無制限）。</summary>
        public int MaxSimulations { get; }

        /// <summary>経過時間の上限（ミリ秒、0 以下なら無制限）。</summary>
        public double MaxMilliseconds { get; }

        public static SearchBudget Simulations(int count) => new SearchBudget(count, 0);

        public static SearchBudget Milliseconds(double ms) => new SearchBudget(0, ms);

        public static SearchBudget Both(int count, double ms) => new SearchBudget(count, ms);

        public override string ToString() =>
            MaxMilliseconds > 0 && MaxSimulations > 0 ? $"{MaxSimulations} sims / {MaxMilliseconds} ms"
            : MaxSimulations > 0 ? $"{MaxSimulations} sims" : $"{MaxMilliseconds} ms";
    }

    /// <summary>
    /// MCTS の設定。既定値は AlphaZero / KataGo / Leela Chess Zero の公開設定を参考にした、
    /// 価値が [-1, 1] のゲーム向けの値。
    /// </summary>
    public sealed class SearchConfig
    {
        /// <summary>探索予算。</summary>
        public SearchBudget Budget { get; set; } = SearchBudget.Simulations(800);

        /// <summary>PUCT の探索係数 c の基本値。</summary>
        public float CPuct { get; set; } = 1.25f;

        /// <summary>
        /// 訪問数に応じて c を増やす係数（KataGo）。c = CPuct + CPuctFactor * log((N + CPuctBase + 1) / CPuctBase)。0 で無効。
        /// </summary>
        public float CPuctFactor { get; set; } = 0.0f;

        /// <summary><see cref="CPuctFactor"/> の基準訪問数。</summary>
        public float CPuctBase { get; set; } = 19652f;

        /// <summary>
        /// First Play Urgency（Leela Chess Zero）：未訪問の手の価値を「親の価値 − 係数 × √(訪問済みの手の事前確率の和)」とする。
        /// </summary>
        public float FpuReduction { get; set; } = 0.25f;

        /// <summary>ルートでの FPU の減算係数。</summary>
        public float RootFpuReduction { get; set; } = 0.25f;

        /// <summary>
        /// 価値を探索中に観測した最小値・最大値で [0, 1] に正規化する（MuZero）。報酬のスケールが [-1, 1] でないゲーム向け。
        /// </summary>
        public bool NormalizeValues { get; set; }

        /// <summary>ルートに Dirichlet ノイズを混ぜる割合（学習時は 0.25 程度、対戦時は 0）。</summary>
        public float DirichletFraction { get; set; }

        /// <summary>
        /// Dirichlet ノイズの総量。alpha = DirichletTotalAlpha / 合法手数（KataGo 方式で、行動数が違っても多様性を一定に保つ）。
        /// </summary>
        public float DirichletTotalAlpha { get; set; } = 10.83f;

        /// <summary>
        /// 同時手番ノードで、PUCT の代わりに一様ランダムに手を選ぶ確率（Decoupled 選択の探索を各プレイヤーで独立にする）。
        /// </summary>
        public float SimultaneousExploration { get; set; } = 0.1f;

        /// <summary>1 回のシミュレーションで木を下りる最大深さ。超えたら評価器で評価する。</summary>
        public int MaxDepth { get; set; } = 512;

        /// <summary>
        /// 最終手の選び方の温度。0 なら最多訪問の手（同数なら価値の高い手）。正の値なら訪問回数^(1/T) に比例して確率的に選ぶ。
        /// </summary>
        public float FinalTemperature { get; set; }

        /// <summary>最初に確保するノード数（足りなければ自動で拡張する）。</summary>
        public int InitialNodeCapacity { get; set; } = 4096;

        /// <summary>想定進行（最善応酬手順）の最大長。</summary>
        public int PrincipalVariationLength { get; set; } = 16;

        public SearchConfig Clone() => (SearchConfig)MemberwiseClone();
    }
}
