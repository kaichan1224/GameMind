using System;

namespace GameMind.Explainability
{
    /// <summary>
    /// 階層 2：Shapley 値。任意の関数 f について、各特徴（またはグループ）を「基準点の値から入力の値に変える」プレイヤーとみなし、
    /// 全ての加わる順序での限界貢献の平均を寄与とする。効率性 Σφ = f(x) − f(x′) が成り立つ（厳密計算でも順列サンプリングでも）。
    /// ネットでなくても（ヒューリスティック評価関数でも）使える。関数を評価するだけで何も変更しない。
    /// </summary>
    public static class ShapleyValues
    {
        /// <summary>厳密計算で扱えるプレイヤー（グループ）数の上限（2^n 回の評価が必要）。</summary>
        public const int MaxExactPlayers = 24;

        /// <summary>
        /// 厳密計算。全 2^G 個の部分集合で f を評価し、φ_i = Σ_S |S|!(G−|S|−1)!/G! · (v(S∪{i}) − v(S)) を求める。
        /// </summary>
        /// <param name="function">対象の関数。</param>
        /// <param name="input">入力 x。</param>
        /// <param name="baseline">基準点 x′（null なら 0）。</param>
        /// <param name="groups">特徴のグループ（null なら特徴 1 つずつ）。</param>
        public static AttributionResult Exact(IScalarFunction function, ReadOnlySpan<float> input, ReadOnlySpan<float> baseline = default, FeatureGroups groups = null)
        {
            Prepare(function, input, baseline, ref groups, out var x, out var x0);
            int g = groups.Count;
            if (g > MaxExactPlayers) throw new ArgumentException("exact Shapley supports at most " + MaxExactPlayers + " groups; use Sample", nameof(groups));
            int masks = 1 << g;
            var v = new double[masks];
            var point = new float[x.Length];
            for (int mask = 0; mask < masks; mask++)
            {
                Array.Copy(x0, point, x.Length);
                for (int k = 0; k < g; k++)
                {
                    if ((mask & (1 << k)) == 0) continue;
                    var m = groups.Members[k];
                    for (int j = 0; j < m.Length; j++) point[m[j]] = x[m[j]];
                }
                v[mask] = function.Evaluate(point);
            }

            // 部分集合の大きさ s ごとの重み s!(g−s−1)!/g!
            var weight = new double[g];
            // = 1 / (g · C(g−1, s))。二項係数を漸化式で求める（階乗を経由しないので丸め誤差が小さい）
            double binom = 1.0;
            for (int s = 0; s < g; s++)
            {
                weight[s] = 1.0 / (g * binom);
                binom = binom * (g - 1 - s) / (s + 1);
            }

            var phi = new double[g];
            for (int mask = 0; mask < masks; mask++)
            {
                int size = PopCount(mask);
                for (int k = 0; k < g; k++)
                {
                    int bit = 1 << k;
                    if ((mask & bit) != 0) continue;
                    phi[k] += weight[size] * (v[mask | bit] - v[mask]);
                }
            }
            var a = new float[g];
            for (int k = 0; k < g; k++) a[k] = (float)phi[k];
            return new AttributionResult(a, (float)v[masks - 1], (float)v[0], groups.Names, null);
        }

        /// <summary>
        /// 順列サンプリングによる近似。ランダムな順序でグループを基準点から入力へ変えていき、限界貢献を平均する。
        /// 各順列で貢献の合計が f(x) − f(x′) になるので、近似でも効率性は（丸め誤差を除いて）厳密に成り立つ。
        /// </summary>
        /// <param name="function">対象の関数。</param>
        /// <param name="input">入力 x。</param>
        /// <param name="baseline">基準点 x′（null なら 0）。</param>
        /// <param name="groups">特徴のグループ（null なら特徴 1 つずつ）。</param>
        /// <param name="permutations">順列の数（antithetic なら逆順も使うので評価する順列はこの 2 倍）。</param>
        /// <param name="rng">乱数（<see cref="IRng"/>。再現性のためシードを固定する）。</param>
        /// <param name="antithetic">各順列と逆順の組を使う（分散が下がる）。</param>
        public static AttributionResult Sample(IScalarFunction function, ReadOnlySpan<float> input, ReadOnlySpan<float> baseline, FeatureGroups groups,
            int permutations, IRng rng, bool antithetic = true)
        {
            if (rng == null) throw new ArgumentNullException(nameof(rng));
            if (permutations < 1) throw new ArgumentOutOfRangeException(nameof(permutations));
            Prepare(function, input, baseline, ref groups, out var x, out var x0);
            int g = groups.Count;
            var order = new int[g];
            var point = new float[x.Length];
            var sum = new double[g];
            var sumSq = new double[g];
            var contrib = new double[g];
            var pairContrib = new double[g];
            float fx = function.Evaluate(x);
            float fx0 = function.Evaluate(x0);
            int samples = 0;
            for (int p = 0; p < permutations; p++)
            {
                for (int i = 0; i < g; i++) order[i] = i;
                rng.Shuffle(new Span<int>(order));
                Walk(function, groups, x, x0, point, order, false, fx0, contrib);
                if (antithetic)
                {
                    Walk(function, groups, x, x0, point, order, true, fx0, pairContrib);
                    // 組の平均を 1 サンプルとして数える（標準誤差を正しく見積もるため）
                    for (int k = 0; k < g; k++) contrib[k] = 0.5 * (contrib[k] + pairContrib[k]);
                }
                for (int k = 0; k < g; k++)
                {
                    sum[k] += contrib[k];
                    sumSq[k] += contrib[k] * contrib[k];
                }
                samples++;
            }
            var a = new float[g];
            var se = new float[g];
            for (int k = 0; k < g; k++)
            {
                double mean = sum[k] / samples;
                a[k] = (float)mean;
                double var = samples > 1 ? Math.Max(0.0, (sumSq[k] - samples * mean * mean) / (samples - 1)) : 0.0;
                se[k] = (float)Math.Sqrt(var / samples);
            }
            return new AttributionResult(a, fx, fx0, groups.Names, se);
        }

        /// <summary>順序 order（reverse なら逆順）でグループを入力に変えていき、各グループの限界貢献を contrib に書く。</summary>
        private static void Walk(IScalarFunction function, FeatureGroups groups, float[] x, float[] x0, float[] point, int[] order, bool reverse,
            float fx0, double[] contrib)
        {
            Array.Copy(x0, point, x.Length);
            double prev = fx0;
            int g = order.Length;
            for (int t = 0; t < g; t++)
            {
                int k = reverse ? order[g - 1 - t] : order[t];
                var m = groups.Members[k];
                for (int j = 0; j < m.Length; j++) point[m[j]] = x[m[j]];
                double cur = function.Evaluate(point);
                contrib[k] = cur - prev;
                prev = cur;
            }
        }

        private static void Prepare(IScalarFunction function, ReadOnlySpan<float> input, ReadOnlySpan<float> baseline, ref FeatureGroups groups,
            out float[] x, out float[] x0)
        {
            if (function == null) throw new ArgumentNullException(nameof(function));
            int n = function.InputSize;
            if (input.Length != n) throw new ArgumentException("input length " + input.Length + " != function input size " + n, nameof(input));
            if (baseline.Length != 0 && baseline.Length != n) throw new ArgumentException("baseline length " + baseline.Length + " != " + n, nameof(baseline));
            groups = groups ?? FeatureGroups.Individual(n);
            if (groups.FeatureCount != n) throw new ArgumentException("group map size " + groups.FeatureCount + " != input size " + n, nameof(groups));
            x = input.ToArray();
            x0 = new float[n];
            if (baseline.Length != 0) baseline.CopyTo(x0);
        }

        private static int PopCount(int v)
        {
            int c = 0;
            while (v != 0)
            {
                v &= v - 1;
                c++;
            }
            return c;
        }
    }
}
