using System;
using System.Collections.Generic;

namespace GameMind.Explainability
{
    /// <summary>積分の離散化の方法。</summary>
    public enum IntegrationRule
    {
        /// <summary>中点則（区間の中点で勾配を取る。端点を評価しない）。</summary>
        Midpoint,

        /// <summary>台形則（両端を含む steps + 1 点）。</summary>
        Trapezoid,

        /// <summary>Gauss–Legendre 求積（滑らかな関数では少ない点数で高精度。steps は 1〜16）。</summary>
        GaussLegendre,
    }

    /// <summary>
    /// 階層 2：Integrated Gradients（Sundararajan ほか 2017）。基準点 x′ から入力 x までの直線上で勾配を積分し、
    /// 寄与 φ_i = (x_i − x′_i) ∫₀¹ ∂f/∂x_i(x′ + α(x − x′)) dα を求める。
    /// 完全性 Σφ_i = f(x) − f(x′) が数学的に成り立ち、離散化の誤差を <see cref="AttributionResult.CompletenessError"/> で返す。
    /// 関数を評価するだけで、ネットの重みは変更しない。
    /// </summary>
    public static class IntegratedGradients
    {
        /// <summary>帰属を計算する。</summary>
        /// <param name="function">対象の関数（ネットなら <see cref="NetworkFunction"/>）。</param>
        /// <param name="input">入力 x。</param>
        /// <param name="baseline">基準点 x′（null なら 0。one-hot なら <see cref="Baselines.OneHotUniform"/> など）。</param>
        /// <param name="steps">積分の分割数（Gauss–Legendre では点数）。</param>
        /// <param name="rule">離散化の方法。</param>
        public static AttributionResult Attribute(IDifferentiableFunction function, ReadOnlySpan<float> input, ReadOnlySpan<float> baseline = default,
            int steps = 64, IntegrationRule rule = IntegrationRule.Midpoint)
        {
            if (function == null) throw new ArgumentNullException(nameof(function));
            int n = function.InputSize;
            if (input.Length != n) throw new ArgumentException("input length " + input.Length + " != function input size " + n, nameof(input));
            if (baseline.Length != 0 && baseline.Length != n) throw new ArgumentException("baseline length " + baseline.Length + " != " + n, nameof(baseline));
            if (steps < 1) throw new ArgumentOutOfRangeException(nameof(steps));

            var x0 = new float[n];
            if (baseline.Length != 0) baseline.CopyTo(x0);
            var x = input.ToArray();
            var point = new float[n];
            var grad = new float[n];
            var integral = new double[n];

            GetNodes(rule, steps, out var alphas, out var weights);
            for (int s = 0; s < alphas.Length; s++)
            {
                float a = (float)alphas[s];
                for (int i = 0; i < n; i++) point[i] = x0[i] + a * (x[i] - x0[i]);
                Array.Clear(grad, 0, n);
                function.EvaluateWithGradient(point, grad);
                double w = weights[s];
                for (int i = 0; i < n; i++) integral[i] += w * grad[i];
            }

            var attributions = new float[n];
            for (int i = 0; i < n; i++) attributions[i] = (float)((x[i] - (double)x0[i]) * integral[i]);
            float output = function.Evaluate(x);
            float baseOutput = function.Evaluate(x0);
            return new AttributionResult(attributions, output, baseOutput, null, null);
        }

        /// <summary>
        /// 適応的な積分で帰属を計算する（推奨）。区間 [a, b] ごとに Gauss–Legendre で勾配を積分し、
        /// その区間の完全性 Σ(x_i − x′_i)∫_a^b ∂f/∂x_i = f(b) − f(a) の誤差を測る。誤差の合計が目標を超える間、
        /// 誤差が最大の区間を 2 分割する（大域的な適応求積。評価回数の上限に達したら打ち切る）。
        /// LayerNorm を含むネットで基準点が 0 付近（分散がほぼ 0）のときのように、経路の一部で出力が急に変わる場合でも
        /// 完全性誤差を目標内に収められる（固定の分割では収束しないことがある）。
        /// </summary>
        /// <param name="function">対象の関数。</param>
        /// <param name="input">入力 x。</param>
        /// <param name="baseline">基準点 x′（null なら 0）。</param>
        /// <param name="relativeTolerance">完全性誤差の目標（出力差の絶対値に対する割合。最小 1e-6 の絶対誤差）。</param>
        /// <param name="maxEvaluations">勾配の評価回数の上限（超えたら打ち切り、そのときの誤差を返す）。</param>
        /// <param name="pointsPerSegment">区間ごとの Gauss–Legendre の点数。</param>
        public static AttributionResult AttributeAdaptive(IDifferentiableFunction function, ReadOnlySpan<float> input, ReadOnlySpan<float> baseline = default,
            float relativeTolerance = 1e-3f, int maxEvaluations = 4096, int pointsPerSegment = 4)
        {
            if (function == null) throw new ArgumentNullException(nameof(function));
            int n = function.InputSize;
            if (input.Length != n) throw new ArgumentException("input length " + input.Length + " != function input size " + n, nameof(input));
            if (baseline.Length != 0 && baseline.Length != n) throw new ArgumentException("baseline length " + baseline.Length + " != " + n, nameof(baseline));
            if (pointsPerSegment < 1 || pointsPerSegment > 16) throw new ArgumentOutOfRangeException(nameof(pointsPerSegment));

            var x0 = new float[n];
            if (baseline.Length != 0) baseline.CopyTo(x0);
            var x = input.ToArray();
            var dx = new double[n];
            for (int i = 0; i < n; i++) dx[i] = x[i] - (double)x0[i];
            var point = new float[n];
            var grad = new float[n];
            var integral = new double[n];
            GaussLegendre(pointsPerSegment, out var nodes, out var weights);

            float output = function.Evaluate(x);
            float baseOutput = function.Evaluate(x0);
            double tolerance = Math.Max(relativeTolerance * Math.Abs(output - (double)baseOutput), 1e-6);

            // 大域的な適応求積：区間ごとに誤差を持ち、誤差の合計が目標を超える間、誤差が最大の区間を 2 分割する。
            // 誤差は float の丸め（出力の大きさ × 約 1e-6）より小さくは測れないので、それ以下は 0 とみなす。
            var segA = new List<double>();
            var segB = new List<double>();
            var segFa = new List<double>();
            var segFb = new List<double>();
            var segErr = new List<double>();
            var segInt = new List<double[]>();
            int evaluations = 0;
            double noise = 1e-6 * Math.Max(Math.Abs(output), Math.Abs(baseOutput)) + 1e-9;
            AddSegment(0.0, 1.0, baseOutput, output);
            while (evaluations + 2 * nodes.Length + 1 <= maxEvaluations)
            {
                double total = 0.0, worst = -1.0;
                int worstIndex = -1;
                for (int k = 0; k < segErr.Count; k++)
                {
                    total += segErr[k];
                    if (segErr[k] > worst && segB[k] - segA[k] > 1e-9)
                    {
                        worst = segErr[k];
                        worstIndex = k;
                    }
                }
                if (total <= tolerance || worstIndex < 0 || worst <= 0.0) break;
                double a = segA[worstIndex], b = segB[worstIndex], fa = segFa[worstIndex], fb = segFb[worstIndex];
                double mid = 0.5 * (a + b);
                for (int i = 0; i < n; i++) point[i] = (float)(x0[i] + mid * dx[i]);
                double fm = function.Evaluate(point);
                RemoveSegment(worstIndex);
                AddSegment(a, mid, fa, fm);
                AddSegment(mid, b, fm, fb);
            }
            for (int k = 0; k < segInt.Count; k++)
            {
                var v = segInt[k];
                for (int i = 0; i < n; i++) integral[i] += v[i];
            }

            void AddSegment(double a, double b, double fa, double fb)
            {
                double width = b - a;
                var seg = new double[n];
                for (int s = 0; s < nodes.Length; s++)
                {
                    double alpha = a + width * nodes[s];
                    for (int i = 0; i < n; i++) point[i] = (float)(x0[i] + alpha * dx[i]);
                    Array.Clear(grad, 0, n);
                    function.EvaluateWithGradient(point, grad);
                    double w = weights[s] * width;
                    for (int i = 0; i < n; i++) seg[i] += w * grad[i];
                }
                evaluations += nodes.Length;
                double predicted = 0.0;
                for (int i = 0; i < n; i++) predicted += dx[i] * seg[i];
                double error = Math.Abs(predicted - (fb - fa));
                segA.Add(a);
                segB.Add(b);
                segFa.Add(fa);
                segFb.Add(fb);
                segErr.Add(error <= noise ? 0.0 : error);
                segInt.Add(seg);
            }

            void RemoveSegment(int k)
            {
                int last = segA.Count - 1;
                segA[k] = segA[last]; segB[k] = segB[last]; segFa[k] = segFa[last]; segFb[k] = segFb[last]; segErr[k] = segErr[last]; segInt[k] = segInt[last];
                segA.RemoveAt(last); segB.RemoveAt(last); segFa.RemoveAt(last); segFb.RemoveAt(last); segErr.RemoveAt(last); segInt.RemoveAt(last);
            }

            var attributions = new float[n];
            for (int i = 0; i < n; i++) attributions[i] = (float)(dx[i] * integral[i]);
            return new AttributionResult(attributions, output, baseOutput, null, null);
        }

        /// <summary>
        /// 複数の基準点で計算して平均する（Expected Gradients 風）。完全性は「f(x) − 基準点での出力の平均」に対して成り立つ。
        /// </summary>
        public static AttributionResult AttributeAveraged(IDifferentiableFunction function, ReadOnlySpan<float> input, float[][] baselines,
            int steps = 64, IntegrationRule rule = IntegrationRule.Midpoint)
        {
            if (baselines == null || baselines.Length == 0) throw new ArgumentException("at least one baseline is required", nameof(baselines));
            int n = input.Length;
            var sum = new double[n];
            double baseOut = 0.0;
            float output = 0f;
            for (int b = 0; b < baselines.Length; b++)
            {
                var r = Attribute(function, input, baselines[b], steps, rule);
                for (int i = 0; i < n; i++) sum[i] += r.Attributions[i];
                baseOut += r.BaselineOutput;
                output = r.Output;
            }
            var a = new float[n];
            for (int i = 0; i < n; i++) a[i] = (float)(sum[i] / baselines.Length);
            return new AttributionResult(a, output, (float)(baseOut / baselines.Length), null, null);
        }

        /// <summary>積分点 α と重み（合計 1）。</summary>
        internal static void GetNodes(IntegrationRule rule, int steps, out double[] alphas, out double[] weights)
        {
            switch (rule)
            {
                case IntegrationRule.Trapezoid:
                    alphas = new double[steps + 1];
                    weights = new double[steps + 1];
                    for (int k = 0; k <= steps; k++)
                    {
                        alphas[k] = (double)k / steps;
                        weights[k] = (k == 0 || k == steps ? 0.5 : 1.0) / steps;
                    }
                    return;
                case IntegrationRule.GaussLegendre:
                    GaussLegendre(Math.Min(steps, 16), out alphas, out weights);
                    return;
                default:
                    alphas = new double[steps];
                    weights = new double[steps];
                    for (int k = 0; k < steps; k++)
                    {
                        alphas[k] = (k + 0.5) / steps;
                        weights[k] = 1.0 / steps;
                    }
                    return;
            }
        }

        /// <summary>[0, 1] 上の Gauss–Legendre の点と重み（Newton 法で Legendre 多項式の根を求める）。</summary>
        private static void GaussLegendre(int m, out double[] alphas, out double[] weights)
        {
            alphas = new double[m];
            weights = new double[m];
            for (int i = 0; i < m; i++)
            {
                double z = Math.Cos(Math.PI * (i + 0.75) / (m + 0.5));
                double dp = 0.0;
                for (int iter = 0; iter < 100; iter++)
                {
                    double p0 = 1.0, p1 = z;
                    for (int k = 2; k <= m; k++)
                    {
                        double p2 = ((2 * k - 1) * z * p1 - (k - 1) * p0) / k;
                        p0 = p1;
                        p1 = p2;
                    }
                    if (m == 1) { p1 = z; p0 = 1.0; }
                    dp = m * (z * p1 - p0) / (z * z - 1.0);
                    double dz = p1 / dp;
                    z -= dz;
                    if (Math.Abs(dz) < 1e-15) break;
                }
                // [-1, 1] → [0, 1]
                alphas[i] = 0.5 * (1.0 - z);
                weights[i] = 1.0 / ((1.0 - z * z) * dp * dp);
            }
        }
    }
}
