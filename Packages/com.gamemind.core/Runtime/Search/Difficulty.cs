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

        /// <summary>初心者向け：ほとんど読まず、よく間違える。</summary>
        public static Difficulty Beginner => new Difficulty { Simulations = 16, Temperature = 1.0f, PolicyNoise = 0.5f, MistakeRate = 0.3f };

        /// <summary>易しい。</summary>
        public static Difficulty Easy => new Difficulty { Simulations = 64, Temperature = 0.5f, PolicyNoise = 0.25f, MistakeRate = 0.15f };

        /// <summary>普通。</summary>
        public static Difficulty Normal => new Difficulty { Simulations = 256, Temperature = 0.2f, PolicyNoise = 0.1f, MistakeRate = 0.05f };

        /// <summary>難しい。</summary>
        public static Difficulty Hard => new Difficulty { Simulations = 800, Temperature = 0f, PolicyNoise = 0f, MistakeRate = 0f };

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
        }

        /// <summary>難易度を反映した新しい設定を作る。</summary>
        public SearchConfig CreateConfig(SearchConfig template = null)
        {
            var c = template?.Clone() ?? new SearchConfig();
            ApplyTo(c);
            return c;
        }
    }
}
