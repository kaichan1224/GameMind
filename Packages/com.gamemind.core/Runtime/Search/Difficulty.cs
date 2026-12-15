using System;

namespace GameMind
{
    /// <summary>
    /// 難易度：シミュレーション数・最終手の温度・方策ノイズ・意図的なミス率を 1 つにまとめた設定（FR-12）。
    /// <see cref="ApplyTo"/> で <see cref="SearchConfig"/> に反映する。強さはまず探索回数で、
    /// 「人間らしい揺らぎ」は温度とノイズで、「たまのうっかり」はミス率で調整する。
    /// </summary>
    public sealed class Difficulty
    {
        /// <summary>1 手あたりのシミュレーション回数。</summary>
        public int Simulations { get; set; } = 800;

        /// <summary>最終手の温度（0 なら常に最善手、1 なら訪問回数に比例）。</summary>
        public float Temperature { get; set; }

        /// <summary>ルートの事前確率に混ぜる Dirichlet ノイズの割合（読み筋のばらつき）。</summary>
        public float PolicyNoise { get; set; }

        /// <summary>最善手以外を選ぶ意図的なミスの確率。</summary>
        public float MistakeRate { get; set; }

        /// <summary>
        /// 接戦を狙う目標の推定勝率（null なら狙わない）。勝ちすぎそうな局面では、十分に読んだ手の中から推定勝率が目標に近い手を選ぶ
        /// （<see cref="SearchConfig.TargetWinRate"/>）。意図的なミスと違い、悪手を選ばずに手を緩めるので手加減が見えにくい。
        /// </summary>
        public float? TargetWinRate { get; set; }

        /// <summary>初心者向け：ほとんど読まず、よく間違える。</summary>
        public static Difficulty Beginner => new Difficulty { Simulations = 16, Temperature = 1.0f, PolicyNoise = 0.5f, MistakeRate = 0.3f };

        /// <summary>易しい。</summary>
        public static Difficulty Easy => new Difficulty { Simulations = 64, Temperature = 0.5f, PolicyNoise = 0.25f, MistakeRate = 0.15f };

        /// <summary>普通。</summary>
        public static Difficulty Normal => new Difficulty { Simulations = 256, Temperature = 0.2f, PolicyNoise = 0.1f, MistakeRate = 0.05f };

        /// <summary>難しい。</summary>
        public static Difficulty Hard => new Difficulty { Simulations = 800, Temperature = 0f, PolicyNoise = 0f, MistakeRate = 0f };

        /// <summary>好敵手：よく読むが、勝ちすぎそうなら推定勝率 60% 前後の手を選び、終盤まで勝負を残す。</summary>
        public static Difficulty Rival => new Difficulty { Simulations = 400, Temperature = 0f, PolicyNoise = 0f, MistakeRate = 0f, TargetWinRate = 0.6f };

        /// <summary>最強（読みの量だけ増やす）。</summary>
        public static Difficulty Expert => new Difficulty { Simulations = 3200, Temperature = 0f, PolicyNoise = 0f, MistakeRate = 0f };

        /// <summary>config に難易度を反映する（予算・温度・ノイズ・ミス率を上書きする）。</summary>
        public void ApplyTo(SearchConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            config.Budget = SearchBudget.Simulations(Math.Max(1, Simulations));
            config.FinalTemperature = Math.Max(0f, Temperature);
            config.DirichletFraction = Math.Max(0f, Math.Min(1f, PolicyNoise));
            config.MistakeRate = Math.Max(0f, Math.Min(1f, MistakeRate));
            config.TargetWinRate = TargetWinRate.HasValue ? Math.Max(0f, Math.Min(1f, TargetWinRate.Value)) : (float?)null;
        }

        /// <summary>難易度を反映した新しい設定を作る。</summary>
        public SearchConfig CreateConfig(SearchConfig template = null)
        {
            var c = template?.Clone() ?? new SearchConfig();
            ApplyTo(c);
            return c;
        }
    }

    /// <summary>
    /// 勝敗に合わせて難易度を動かす（動的難易度調整）。プレイヤーの得点（勝ち 1・引き分け 0.5・負け 0）を <see cref="Record"/> で渡すと、
    /// プレイヤーの得点が <see cref="DesiredPlayerScore"/> に近づくように強さの水準 <see cref="Level"/>（0〜1）を上下させる。
    /// <para>水準が低いうちは「接戦を狙う」（<see cref="Difficulty.TargetWinRate"/>）で手を緩め、上がるほど読みを増やして目標を外す。
    /// 時刻や乱数を使わないので、同じ記録からは同じ難易度になる。</para>
    /// </summary>
    public sealed class AdaptiveDifficulty
    {
        /// <param name="desiredPlayerScore">プレイヤーに取ってほしい得点（既定 0.5 = 五分）。</param>
        /// <param name="initialLevel">最初の水準（0〜1）。</param>
        /// <param name="learningRate">1 局あたりの水準の動きやすさ。</param>
        public AdaptiveDifficulty(float desiredPlayerScore = 0.5f, float initialLevel = 0.5f, float learningRate = 0.15f)
        {
            DesiredPlayerScore = Math.Max(0.05f, Math.Min(0.95f, desiredPlayerScore));
            Level = Math.Max(0f, Math.Min(1f, initialLevel));
            LearningRate = Math.Max(0.001f, learningRate);
            RecentPlayerScore = DesiredPlayerScore;
        }

        /// <summary>プレイヤーに取ってほしい得点。</summary>
        public float DesiredPlayerScore { get; }

        /// <summary>強さの水準（0 = いちばん易しい、1 = いちばん強い）。</summary>
        public float Level { get; private set; }

        /// <summary>1 局あたりの水準の動きやすさ。</summary>
        public float LearningRate { get; }

        /// <summary>記録した対局数。</summary>
        public int GamesRecorded { get; private set; }

        /// <summary>最近のプレイヤーの得点（指数移動平均）。</summary>
        public float RecentPlayerScore { get; private set; }

        /// <summary>易しい側のシミュレーション回数。</summary>
        public int MinSimulations { get; set; } = 16;

        /// <summary>強い側のシミュレーション回数。</summary>
        public int MaxSimulations { get; set; } = 1600;

        /// <summary>1 局の結果（プレイヤーの得点 0〜1）を記録し、水準を動かす。</summary>
        public void Record(float playerScore)
        {
            if (float.IsNaN(playerScore)) throw new ArgumentException("score must be a number", nameof(playerScore));
            playerScore = Math.Max(0f, Math.Min(1f, playerScore));
            Level = Math.Max(0f, Math.Min(1f, Level + LearningRate * (playerScore - DesiredPlayerScore)));
            RecentPlayerScore += 0.2f * (playerScore - RecentPlayerScore);
            GamesRecorded++;
        }

        /// <summary>今の水準の難易度。</summary>
        public Difficulty Current()
        {
            float l = Level;
            double sims = MinSimulations * Math.Pow((double)Math.Max(MinSimulations, MaxSimulations) / Math.Max(1, MinSimulations), l);
            return new Difficulty
            {
                Simulations = Math.Max(1, (int)Math.Round(sims)),
                Temperature = 0.6f * (1f - l),
                PolicyNoise = 0.2f * (1f - l),
                MistakeRate = 0.2f * Math.Max(0f, 0.5f - l),
                // 水準 0.9 未満は接戦を狙う。目標は水準とともに 0.5 → 0.75 に上がる
                TargetWinRate = l < 0.9f ? 0.5f + 0.25f * l / 0.9f : (float?)null,
            };
        }
    }
}
