using System;
using System.Collections.Generic;

namespace GameMind.Optimization
{
    /// <summary>
    /// ランダムサーチ：毎回 <see cref="OptimizerSettings.Population"/> 個を空間から選ぶ。2 回目からは今の最良も比べ直す。
    /// ほかのアルゴリズムの比較の基準。
    /// </summary>
    public sealed class RandomSearch<T> : IOptimizer<T>
    {
        private readonly ISearchSpace<T> space;
        private readonly int population;
        private IRng rng;
        private T incumbent;
        private bool hasIncumbent;

        /// <param name="space">空間。</param>
        /// <param name="settings">設定（<see cref="OptimizerSettings.Population"/>）。</param>
        public RandomSearch(ISearchSpace<T> space, OptimizerSettings settings)
        {
            this.space = space ?? throw new ArgumentNullException(nameof(space));
            population = Math.Max(1, (settings ?? new OptimizerSettings()).Population);
        }

        /// <inheritdoc />
        public string Name => "random";

        /// <inheritdoc />
        public double Step => 1.0;

        /// <inheritdoc />
        public void Start(T initial, IRng rng)
        {
            this.rng = rng ?? throw new ArgumentNullException(nameof(rng));
            incumbent = initial;
            hasIncumbent = false;
        }

        /// <inheritdoc />
        public void Ask(List<T> batch)
        {
            int n = population;
            if (hasIncumbent)
            {
                batch.Add(incumbent);
                n--;
            }
            for (int i = 0; i < Math.Max(1, n); i++) batch.Add(space.Sample(rng));
        }

        /// <inheritdoc />
        public void Tell(IReadOnlyList<T> batch, IReadOnlyList<double> losses)
        {
            incumbent = batch[OptimizerMath.ArgMin(losses)];
            hasIncumbent = true;
        }
    }

    /// <summary>
    /// 焼きなまし法：今の候補とその近傍を同じ種で比べ、近傍の最良が良ければ移り、悪くても確率 exp(−差 / 温度) で移る。
    /// 温度は毎回 <see cref="OptimizerSettings.Cooling"/> 倍に下げる。近傍の数は Population − 1。
    /// </summary>
    public sealed class SimulatedAnnealing<T> : IOptimizer<T>
    {
        private readonly ISearchSpace<T> space;
        private readonly OptimizerSettings settings;
        private readonly int neighbors;
        private IRng rng;
        private T current;
        private double temperature;
        private double strength;

        /// <param name="space">空間。</param>
        /// <param name="settings">設定（Population・Strength・StrengthDecay・Temperature・Cooling）。</param>
        public SimulatedAnnealing(ISearchSpace<T> space, OptimizerSettings settings)
        {
            this.space = space ?? throw new ArgumentNullException(nameof(space));
            this.settings = (settings ?? new OptimizerSettings()).Clone();
            neighbors = Math.Max(1, this.settings.Population - 1);
        }

        /// <inheritdoc />
        public string Name => "sa";

        /// <summary>今の温度（決まる前は NaN）。</summary>
        public double Step => temperature;

        /// <inheritdoc />
        public void Start(T initial, IRng rng)
        {
            this.rng = rng ?? throw new ArgumentNullException(nameof(rng));
            current = initial;
            temperature = settings.Temperature > 0 ? settings.Temperature : double.NaN;
            strength = Math.Max(1e-3, settings.Strength);
        }

        /// <inheritdoc />
        public void Ask(List<T> batch)
        {
            batch.Add(current);
            for (int i = 0; i < neighbors; i++) batch.Add(space.Neighbor(current, strength, rng));
        }

        /// <inheritdoc />
        public void Tell(IReadOnlyList<T> batch, IReadOnlyList<double> losses)
        {
            double cur = losses[0];
            int bestNeighbor = 1;
            for (int i = 2; i < batch.Count; i++)
                if (losses[i] < losses[bestNeighbor]) bestNeighbor = i;
            double delta = losses[bestNeighbor] - cur;
            if (double.IsNaN(temperature))
            {
                // 最初の回：近傍の損失の差の平均の大きさ d から温度を決める。平均的な悪化 d を受け入れる確率は exp(−1/0.3) ≈ 4%、
                // その 1/3 の悪化なら約 33%（評価のぶれによる見かけの悪化は受け入れ、はっきり悪い手は避ける）
                double sum = 0;
                for (int i = 1; i < batch.Count; i++) sum += Math.Abs(losses[i] - cur);
                temperature = Math.Max(1e-9, 0.3 * sum / Math.Max(1, batch.Count - 1));
            }
            if (delta <= 0 || rng.NextDouble() < Math.Exp(-delta / temperature)) current = batch[bestNeighbor];
            temperature *= Math.Max(0.0, Math.Min(1.0, settings.Cooling));
            strength = Math.Max(0.02, strength * settings.StrengthDecay);
        }
    }

    /// <summary>
    /// 局所ビームサーチ：上位 <see cref="OptimizerSettings.BeamWidth"/> 個の候補を残し、それぞれから
    /// <see cref="OptimizerSettings.Expansions"/> 個の近傍を作って、残した候補と一緒に同じ種で比べ、また上位を残す。
    /// 最初の回は出発点とその近傍から始める。近傍の幅は毎回 <see cref="OptimizerSettings.StrengthDecay"/> 倍に狭める。
    /// </summary>
    public sealed class LocalBeamSearch<T> : IOptimizer<T>
    {
        private readonly ISearchSpace<T> space;
        private readonly OptimizerSettings settings;
        private readonly int width;
        private readonly int expansions;
        private readonly List<T> beam = new List<T>();
        private readonly HashSet<string> keys = new HashSet<string>();
        private IRng rng;
        private double strength;

        /// <param name="space">空間。</param>
        /// <param name="settings">設定（BeamWidth・Expansions・Population・Strength・StrengthDecay）。</param>
        public LocalBeamSearch(ISearchSpace<T> space, OptimizerSettings settings)
        {
            this.space = space ?? throw new ArgumentNullException(nameof(space));
            this.settings = (settings ?? new OptimizerSettings()).Clone();
            int pop = Math.Max(2, this.settings.Population);
            width = this.settings.BeamWidth > 0 ? this.settings.BeamWidth : Math.Max(2, pop / 3);
            expansions = this.settings.Expansions > 0 ? this.settings.Expansions : Math.Max(1, pop / width - 1);
        }

        /// <inheritdoc />
        public string Name => "beam";

        /// <summary>今の近傍の幅。</summary>
        public double Step => strength;

        /// <summary>残す候補の数。</summary>
        public int Width => width;

        /// <summary>候補 1 つから作る近傍の数。</summary>
        public int Expansions => expansions;

        /// <inheritdoc />
        public void Start(T initial, IRng rng)
        {
            this.rng = rng ?? throw new ArgumentNullException(nameof(rng));
            beam.Clear();
            beam.Add(initial);
            strength = Math.Max(1e-3, settings.Strength);
        }

        /// <inheritdoc />
        public void Ask(List<T> batch)
        {
            keys.Clear();
            foreach (var b in beam)
                if (keys.Add(space.Key(b))) batch.Add(b);
            // 最初の回（残した候補が 1 つ）は、残す数ぶんの近傍が出るよう広げる
            int per = beam.Count == 1 ? Math.Max(expansions, width * (expansions + 1) - 1) : expansions;
            foreach (var b in beam)
            {
                for (int e = 0; e < per; e++)
                {
                    T n = default;
                    bool fresh = false;
                    for (int attempt = 0; attempt < 4 && !fresh; attempt++)
                    {
                        n = space.Neighbor(b, strength, rng);
                        fresh = keys.Add(space.Key(n));
                    }
                    if (fresh) batch.Add(n);
                }
            }
        }

        /// <inheritdoc />
        public void Tell(IReadOnlyList<T> batch, IReadOnlyList<double> losses)
        {
            var order = OptimizerMath.Order(losses);
            beam.Clear();
            keys.Clear();
            for (int i = 0; i < order.Length && beam.Count < width; i++)
            {
                var c = batch[order[i]];
                if (keys.Add(space.Key(c))) beam.Add(c);
            }
            strength = Math.Max(0.02, strength * settings.StrengthDecay);
        }
    }

    /// <summary>
    /// 遺伝的アルゴリズム：集団 <see cref="OptimizerSettings.Population"/> 個を毎回評価し、上位 <see cref="OptimizerSettings.Elites"/> 個をそのまま残し、
    /// 残りをトーナメント選択した親の交叉（確率 <see cref="OptimizerSettings.CrossoverRate"/>）と突然変異で作る。
    /// 残した上位も次の回の種で評価し直す（ぶれで偶然良く見えた個体が居座らない）。
    /// </summary>
    public sealed class GeneticAlgorithm<T> : IOptimizer<T>
    {
        private readonly ISearchSpace<T> space;
        private readonly OptimizerSettings settings;
        private readonly int population;
        private List<T> current = new List<T>();
        private IRng rng;

        /// <param name="space">空間。</param>
        /// <param name="settings">設定（Population・Elites・CrossoverRate・TournamentSize・Strength）。</param>
        public GeneticAlgorithm(ISearchSpace<T> space, OptimizerSettings settings)
        {
            this.space = space ?? throw new ArgumentNullException(nameof(space));
            this.settings = (settings ?? new OptimizerSettings()).Clone();
            population = Math.Max(2, this.settings.Population);
        }

        /// <inheritdoc />
        public string Name => "ga";

        /// <inheritdoc />
        public double Step => settings.Strength;

        /// <inheritdoc />
        public void Start(T initial, IRng rng)
        {
            this.rng = rng ?? throw new ArgumentNullException(nameof(rng));
            current = new List<T> { initial };
            // 最初の集団：出発点、その近傍（半分）、空間からの無作為（残り）
            int near = (population - 1) / 2;
            for (int i = 0; i < near; i++) current.Add(space.Neighbor(initial, Math.Max(1e-3, settings.Strength), rng));
            while (current.Count < population) current.Add(space.Sample(rng));
        }

        /// <inheritdoc />
        public void Ask(List<T> batch) => batch.AddRange(current);

        /// <inheritdoc />
        public void Tell(IReadOnlyList<T> batch, IReadOnlyList<double> losses)
        {
            var order = OptimizerMath.Order(losses);
            var next = new List<T>(population);
            var keys = new HashSet<string>();
            int elites = Math.Max(0, Math.Min(settings.Elites, population - 1));
            for (int i = 0; i < order.Length && next.Count < elites; i++)
            {
                var c = batch[order[i]];
                if (keys.Add(space.Key(c))) next.Add(c);
            }
            int guard = 0;
            while (next.Count < population)
            {
                var a = batch[Tournament(losses)];
                T child;
                if (rng.NextDouble() < settings.CrossoverRate)
                {
                    var b = batch[Tournament(losses)];
                    child = space.Crossover(a, b, rng);
                    if (rng.NextDouble() < 0.5) child = space.Neighbor(child, Math.Max(1e-3, settings.Strength), rng);
                }
                else child = space.Neighbor(a, Math.Max(1e-3, settings.Strength), rng);
                // 同じ個体が増えすぎないように（候補が少ない空間では諦めて入れる）
                if (keys.Add(space.Key(child)) || ++guard > population * 4) next.Add(child);
            }
            current = next;
        }

        private int Tournament(IReadOnlyList<double> losses)
        {
            int best = rng.NextInt(losses.Count);
            for (int i = 1; i < Math.Max(1, settings.TournamentSize); i++)
            {
                int c = rng.NextInt(losses.Count);
                if (losses[c] < losses[best]) best = c;
            }
            return best;
        }
    }

    /// <summary>
    /// 進化戦略（重み付き組み換えの (μ/μ_w, λ)-ES と累積ステップ幅調整 CSA）。数値の組の空間で、正規化した値（0〜1）の上で動く。
    /// 各回 λ = <see cref="OptimizerSettings.Population"/> 個を平均の周りに作り、上位 μ = λ/2 個の重み付き平均に平均を動かし、
    /// 探索の幅 σ（最初は <see cref="OptimizerSettings.Strength"/>、0.005〜0.5）を進み具合で調整する。
    /// </summary>
    public sealed class EvolutionStrategy : IOptimizer<double[]>
    {
        private readonly VectorSpace space;
        private readonly int lambda;
        private readonly int mu;
        private readonly double[] weights;
        private readonly double muEff, cs, ds, chiN;
        private readonly double initialSigma;
        private double[] mean;
        private double[] ps;
        private double sigma;
        private double[][] z;
        private double[][] u;
        private IRng rng;

        /// <param name="space">数値の組の空間。</param>
        /// <param name="settings">設定（Population = λ、Strength = 最初の σ）。</param>
        public EvolutionStrategy(VectorSpace space, OptimizerSettings settings)
        {
            this.space = space ?? throw new ArgumentNullException(nameof(space));
            settings = settings ?? new OptimizerSettings();
            int d = space.Count;
            lambda = Math.Max(2, settings.Population);
            mu = Math.Max(1, lambda / 2);
            weights = new double[mu];
            double wsum = 0;
            for (int i = 0; i < mu; i++)
            {
                weights[i] = Math.Log(mu + 0.5) - Math.Log(i + 1);
                wsum += weights[i];
            }
            double w2 = 0;
            for (int i = 0; i < mu; i++)
            {
                weights[i] /= wsum;
                w2 += weights[i] * weights[i];
            }
            muEff = 1.0 / w2;
            cs = (muEff + 2) / (d + muEff + 5);
            ds = 1 + 2 * Math.Max(0, Math.Sqrt((muEff - 1) / (d + 1)) - 1) + cs;
            chiN = Math.Sqrt(d) * (1 - 1.0 / (4 * d) + 1.0 / (21.0 * d * d));
            initialSigma = Math.Max(1e-4, settings.Strength);
        }

        /// <inheritdoc />
        public string Name => "es";

        /// <summary>今の探索の幅 σ（正規化した値の標準偏差）。</summary>
        public double Step => sigma;

        /// <inheritdoc />
        public void Start(double[] initial, IRng rng)
        {
            this.rng = rng ?? throw new ArgumentNullException(nameof(rng));
            mean = space.Normalize(initial);
            ps = new double[space.Count];
            sigma = initialSigma;
            z = new double[lambda][];
            u = new double[lambda][];
        }

        /// <inheritdoc />
        public void Ask(List<double[]> batch)
        {
            int d = space.Count;
            for (int k = 0; k < lambda; k++)
            {
                z[k] = new double[d];
                u[k] = new double[d];
                for (int i = 0; i < d; i++)
                {
                    z[k][i] = rng.NextGaussian();
                    u[k][i] = SpaceUtil.Clamp01(mean[i] + sigma * z[k][i]);
                }
                batch.Add(space.Denormalize(u[k]));
            }
        }

        /// <inheritdoc />
        public void Tell(IReadOnlyList<double[]> batch, IReadOnlyList<double> losses)
        {
            if (batch.Count != lambda) throw new ArgumentException("expected the batch from the last Ask", nameof(batch));
            int d = space.Count;
            var order = new int[lambda];
            for (int k = 0; k < lambda; k++) order[k] = k;
            Array.Sort(order, (a, b) => losses[a].CompareTo(losses[b]));
            // 平均の更新（切り詰めた点を使う）と累積ステップ幅調整
            var zw = new double[d];
            var newMean = new double[d];
            for (int j = 0; j < mu; j++)
            {
                int k = order[j];
                for (int i = 0; i < d; i++)
                {
                    newMean[i] += weights[j] * u[k][i];
                    zw[i] += weights[j] * z[k][i];
                }
            }
            double norm = 0;
            for (int i = 0; i < d; i++)
            {
                ps[i] = (1 - cs) * ps[i] + Math.Sqrt(cs * (2 - cs) * muEff) * zw[i];
                norm += ps[i] * ps[i];
            }
            sigma *= Math.Exp(cs / ds * (Math.Sqrt(norm) / chiN - 1));
            sigma = Math.Max(0.005, Math.Min(0.5, sigma));
            mean = newMean;
        }
    }

    internal static class OptimizerMath
    {
        public static int ArgMin(IReadOnlyList<double> losses)
        {
            int best = 0;
            for (int i = 1; i < losses.Count; i++)
                if (losses[i] < losses[best]) best = i;
            return best;
        }

        /// <summary>損失の小さい順の番号（同じ損失は番号の小さい順、安定）。</summary>
        public static int[] Order(IReadOnlyList<double> losses)
        {
            var keys = new double[losses.Count];
            var order = new int[losses.Count];
            for (int i = 0; i < order.Length; i++)
            {
                keys[i] = losses[i];
                order[i] = i;
            }
            // 挿入ソート（候補は数十個まで）で安定にする
            for (int i = 1; i < order.Length; i++)
            {
                double k = keys[i];
                int o = order[i];
                int j = i - 1;
                while (j >= 0 && keys[j] > k)
                {
                    keys[j + 1] = keys[j];
                    order[j + 1] = order[j];
                    j--;
                }
                keys[j + 1] = k;
                order[j + 1] = o;
            }
            return order;
        }
    }
}
