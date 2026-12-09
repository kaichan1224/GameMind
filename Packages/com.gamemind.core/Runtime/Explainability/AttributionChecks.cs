using System;
using System.Collections.Generic;
using GameMind.Neural;

namespace GameMind.Explainability
{
    /// <summary>モデルのランダム化の 1 段：ここまでの層をランダムにしたときの寄与と、元の寄与の順位相関。</summary>
    public readonly struct RandomizationStep
    {
        public RandomizationStep(string layer, float correlation)
        {
            Layer = layer;
            Correlation = correlation;
        }

        /// <summary>この段で新たにランダムにした層（パラメータ名の最後の「.」より前）。</summary>
        public string Layer { get; }

        /// <summary>元の寄与との順位相関（Spearman。絶対値の順位で比べる）。</summary>
        public float Correlation { get; }

        public override string ToString() => $"{Layer}: {Correlation:F3}";
    }

    /// <summary><see cref="AttributionChecks.ModelRandomization"/> の結果。</summary>
    public sealed class ModelRandomizationResult
    {
        internal ModelRandomizationResult(IReadOnlyList<RandomizationStep> steps, float threshold)
        {
            Steps = steps;
            Threshold = threshold;
        }

        /// <summary>出力側の層から順にランダムにしていった各段の結果。</summary>
        public IReadOnlyList<RandomizationStep> Steps { get; }

        /// <summary>すべての層をランダムにしたときの順位相関。</summary>
        public float FinalCorrelation => Steps.Count > 0 ? Steps[Steps.Count - 1].Correlation : float.NaN;

        /// <summary>合格とみなす順位相関の上限。</summary>
        public float Threshold { get; }

        /// <summary>
        /// 合格か：すべての層をランダムにすると寄与が十分に変わる（順位相関が <see cref="Threshold"/> 未満）。
        /// 不合格なら、その寄与はモデルが学んだ中身ではなく入力の形を映している疑いがある（Adebayo et al. 2018）。
        /// </summary>
        public bool Passed => !float.IsNaN(FinalCorrelation) && FinalCorrelation < Threshold;

        public override string ToString() => (Passed ? "passed" : "FAILED") + $" (final rank correlation {FinalCorrelation:F3}, threshold {Threshold:F2})";
    }

    /// <summary><see cref="AttributionChecks.Deletion"/> の結果。</summary>
    public sealed class DeletionResult
    {
        internal DeletionResult() { }

        /// <summary>寄与の大きい順に k 個を基準点に置き換えたときの出力（k = 0 … 特徴数）。</summary>
        public float[] Curve { get; internal set; }

        /// <summary>ランダムな順に置き換えたときの出力の平均（同じ長さ）。</summary>
        public float[] RandomCurve { get; internal set; }

        /// <summary>曲線の下の面積（出力の変化を元の出力 − 基準点の出力で割り、0〜1 の横軸で平均したもの）。</summary>
        public float Area { get; internal set; }

        /// <summary>ランダムな順の曲線の面積。</summary>
        public float RandomArea { get; internal set; }

        /// <summary>
        /// 寄与の大きい順に消すと、ランダムな順より早く出力が下がるか（<see cref="Area"/> &lt; <see cref="RandomArea"/>）。
        /// 寄与が出力を実際に説明しているなら真になる。
        /// </summary>
        public bool BeatsRandom => Area < RandomArea;

        public override string ToString() => $"area {Area:F3} vs random {RandomArea:F3}" + (BeatsRandom ? "" : " (not better than random)");
    }

    /// <summary>
    /// 寄与（特徴の重要度）の健全性チェック。完全性（IG）や効率性（Shapley）を満たしても、寄与がモデルの中身を反映しているとは限らないので、
    /// 次を確かめる：
    /// <list type="bullet">
    /// <item><see cref="ModelRandomization"/>：モデルの重みを出力側から順にランダムにすると寄与が変わるか（変わらなければ危ない）。</item>
    /// <item><see cref="Deletion"/>：寄与の大きい順に特徴を消すと、ランダムな順より早く出力が下がるか。</item>
    /// <item><see cref="BaselineAgreement"/>：基準点を変えても寄与の順位が保たれるか（結論が基準点しだいでないか）。</item>
    /// <item><see cref="RankCorrelation"/>：2 つの説明（例：Attention Rollout と IG）の順位がどれだけ一致するか。</item>
    /// </list>
    /// どれも説明の確認用で、探索やゲームの進行の中では呼ばない（割り当てがある）。
    /// </summary>
    public static class AttributionChecks
    {
        /// <summary>
        /// 2 つの寄与の順位相関（Spearman、同順位は平均順位）。absolute が true なら絶対値の大きさの順位で比べる（符号の違いは問わない）。
        /// 長さが違えば例外、2 未満なら NaN。
        /// </summary>
        public static float RankCorrelation(IReadOnlyList<float> a, IReadOnlyList<float> b, bool absolute = true)
        {
            if (a == null) throw new ArgumentNullException(nameof(a));
            if (b == null) throw new ArgumentNullException(nameof(b));
            if (a.Count != b.Count) throw new ArgumentException("lengths differ.", nameof(b));
            int n = a.Count;
            if (n < 2) return float.NaN;
            var ra = Ranks(a, absolute);
            var rb = Ranks(b, absolute);
            double ma = 0, mb = 0;
            for (int i = 0; i < n; i++)
            {
                ma += ra[i];
                mb += rb[i];
            }
            ma /= n;
            mb /= n;
            double cov = 0, va = 0, vb = 0;
            for (int i = 0; i < n; i++)
            {
                double da = ra[i] - ma, db = rb[i] - mb;
                cov += da * db;
                va += da * da;
                vb += db * db;
            }
            if (va <= 0 || vb <= 0) return float.NaN;
            return (float)(cov / Math.Sqrt(va * vb));
        }

        private static double[] Ranks(IReadOnlyList<float> v, bool absolute)
        {
            int n = v.Count;
            var key = new float[n];
            var idx = new int[n];
            for (int i = 0; i < n; i++)
            {
                key[i] = absolute ? Math.Abs(v[i]) : v[i];
                idx[i] = i;
            }
            Array.Sort(key, idx);
            var r = new double[n];
            int s = 0;
            while (s < n)
            {
                int e = s;
                while (e + 1 < n && key[e + 1] == key[s]) e++;
                double avg = (s + e) * 0.5;
                for (int k = s; k <= e; k++) r[idx[k]] = avg;
                s = e + 1;
            }
            return r;
        }

        /// <summary>
        /// モデルのランダム化テスト（cascading randomization）。network の複製の重みを、出力側の層から 1 層ずつ正規乱数（元の値と同じ標準偏差）に置き換え、
        /// そのたびに attribute で寄与を求めて、元の寄与との順位相関を記録する。元の network は変更しない。
        /// </summary>
        /// <param name="network">学習済みのネット。</param>
        /// <param name="attribute">ネット → 寄与（例：n => IntegratedGradients.Attribute(NetworkFunction.Value(n), x).Attributions）。</param>
        /// <param name="rng">乱数。</param>
        /// <param name="threshold">合格とみなす最終の順位相関の上限（既定 0.5）。</param>
        public static ModelRandomizationResult ModelRandomization(Network network, Func<Network, float[]> attribute, IRng rng, float threshold = 0.5f)
        {
            if (network == null) throw new ArgumentNullException(nameof(network));
            if (attribute == null) throw new ArgumentNullException(nameof(attribute));
            if (rng == null) throw new ArgumentNullException(nameof(rng));
            var original = attribute(network);
            var copy = network.Clone();
            var ps = copy.Parameters;
            var steps = new List<RandomizationStep>();
            int i = ps.Count - 1;
            while (i >= 0)
            {
                string layer = LayerOf(ps[i].Name);
                while (i >= 0 && LayerOf(ps[i].Name) == layer)
                {
                    Randomize(ps[i], rng);
                    i--;
                }
                steps.Add(new RandomizationStep(layer, RankCorrelation(original, attribute(copy))));
            }
            return new ModelRandomizationResult(steps, threshold);
        }

        private static string LayerOf(string name)
        {
            int dot = name.LastIndexOf('.');
            return dot > 0 ? name.Substring(0, dot) : name;
        }

        private static void Randomize(Parameter p, IRng rng)
        {
            var d = p.Value.Data;
            int n = p.Value.Length;
            double mean = 0, sq = 0;
            for (int k = 0; k < n; k++)
            {
                mean += d[k];
                sq += (double)d[k] * d[k];
            }
            mean /= n;
            double std = Math.Sqrt(Math.Max(0, sq / n - mean * mean));
            if (std < 1e-6) std = Math.Max(Math.Abs(mean), 0.1);
            for (int k = 0; k < n; k++) d[k] = (float)(rng.NextGaussian() * std);
        }

        /// <summary>
        /// 削除テスト：寄与の大きい順（符号つき、正の寄与から）に特徴（またはグループ）を基準点の値に置き換えていき、出力の変化を曲線にする。
        /// 同じことをランダムな順で randomOrders 回行い、平均と比べる。寄与が出力を説明しているなら、寄与の順のほうが早く出力が下がる。
        /// </summary>
        /// <param name="function">説明した関数。</param>
        /// <param name="input">入力。</param>
        /// <param name="baseline">基準点（null なら 0）。</param>
        /// <param name="attribution">確かめる寄与（groups を渡すならグループ単位）。</param>
        /// <param name="groups">特徴のグループ（null なら特徴ごと）。</param>
        /// <param name="rng">ランダムな順のための乱数。</param>
        /// <param name="randomOrders">ランダムな順を試す回数。</param>
        public static DeletionResult Deletion(IScalarFunction function, ReadOnlySpan<float> input, ReadOnlySpan<float> baseline,
            IReadOnlyList<float> attribution, FeatureGroups groups, IRng rng, int randomOrders = 8)
        {
            if (function == null) throw new ArgumentNullException(nameof(function));
            if (attribution == null) throw new ArgumentNullException(nameof(attribution));
            if (rng == null) throw new ArgumentNullException(nameof(rng));
            int size = input.Length;
            groups = groups ?? FeatureGroups.Individual(size);
            if (groups.FeatureCount != size) throw new ArgumentException("groups do not match the input size.", nameof(groups));
            if (attribution.Count != groups.Count) throw new ArgumentException("one attribution per group is required.", nameof(attribution));
            var x = input.ToArray();
            var b = baseline.IsEmpty ? new float[size] : baseline.ToArray();
            if (b.Length != size) throw new ArgumentException("baseline size mismatch.", nameof(baseline));
            int g = groups.Count;

            var order = new int[g];
            var keys = new float[g];
            for (int i = 0; i < g; i++)
            {
                order[i] = i;
                keys[i] = -attribution[i];
            }
            Array.Sort(keys, order);
            float full = function.Evaluate(x);
            float empty = function.Evaluate(b);
            float scale = Math.Abs(full - empty) > 1e-6f ? full - empty : 1f;
            var curve = Curve(function, x, b, groups, order);
            var random = new float[g + 1];
            for (int r = 0; r < randomOrders; r++)
            {
                var perm = new int[g];
                for (int i = 0; i < g; i++) perm[i] = i;
                for (int i = g - 1; i > 0; i--)
                {
                    int j = rng.NextInt(i + 1);
                    int t = perm[i];
                    perm[i] = perm[j];
                    perm[j] = t;
                }
                var c = Curve(function, x, b, groups, perm);
                for (int k = 0; k <= g; k++) random[k] += c[k] / Math.Max(1, randomOrders);
            }
            return new DeletionResult
            {
                Curve = curve,
                RandomCurve = random,
                Area = Area(curve, empty, scale),
                RandomArea = Area(random, empty, scale),
            };
        }

        private static float[] Curve(IScalarFunction f, float[] x, float[] b, FeatureGroups groups, int[] order)
        {
            var cur = (float[])x.Clone();
            var c = new float[order.Length + 1];
            c[0] = f.Evaluate(cur);
            for (int k = 0; k < order.Length; k++)
            {
                foreach (int m in groups.Members[order[k]]) cur[m] = b[m];
                c[k + 1] = f.Evaluate(cur);
            }
            return c;
        }

        // 台形則で 0〜1 の横軸の面積（出力を (y − 基準点) ÷ (元 − 基準点) に正規化）
        private static float Area(float[] c, float empty, float scale)
        {
            int n = c.Length - 1;
            if (n <= 0) return 0f;
            double a = 0;
            for (int k = 0; k < n; k++) a += ((c[k] - empty) / scale + (c[k + 1] - empty) / scale) * 0.5;
            return (float)(a / n);
        }

        /// <summary>
        /// 基準点への依存：基準点ごとに attribute で寄与を求め、すべての組の順位相関の最小値を返す（1 に近いほど結論が基準点に依存しない）。
        /// </summary>
        /// <param name="attribute">基準点 → 寄与。</param>
        /// <param name="baselines">比べる基準点（2 つ以上）。</param>
        public static float BaselineAgreement(Func<float[], float[]> attribute, IReadOnlyList<float[]> baselines)
        {
            if (attribute == null) throw new ArgumentNullException(nameof(attribute));
            if (baselines == null || baselines.Count < 2) throw new ArgumentException("at least two baselines are required.", nameof(baselines));
            var results = new float[baselines.Count][];
            for (int i = 0; i < results.Length; i++) results[i] = attribute(baselines[i]);
            float min = 1f;
            for (int i = 0; i < results.Length; i++)
            {
                for (int j = i + 1; j < results.Length; j++)
                {
                    float c = RankCorrelation(results[i], results[j]);
                    if (!float.IsNaN(c) && c < min) min = c;
                }
            }
            return min;
        }

        /// <summary>
        /// Attention Rollout のトークンの重要度と、IG のトークンごとの寄与（入力の寄与をトークンでまとめたもの）の順位相関。
        /// Rollout は注意の流れの可視化で、出力への寄与ではない。相関が低いときは Rollout を寄与として見せないこと。
        /// </summary>
        public static float RolloutAgreement(AttentionRolloutResult rollout, AttributionResult tokenAttribution)
        {
            if (rollout == null) throw new ArgumentNullException(nameof(rollout));
            if (tokenAttribution == null) throw new ArgumentNullException(nameof(tokenAttribution));
            return RankCorrelation(rollout.TokenImportance, tokenAttribution.Attributions);
        }
    }
}
