using System;
using GameMind.Neural;
using Xunit;

namespace GameMind.Tests.Neural
{
    /// <summary>解析的な勾配（テープの逆伝播）と中心差分の数値勾配を照合する。</summary>
    internal static class GradCheck
    {
        public static Tensor Random(IRng rng, float scale, params int[] dims)
        {
            Tensor t;
            switch (dims.Length)
            {
                case 1: t = new Tensor(dims[0], true); break;
                case 2: t = new Tensor(dims[0], dims[1], true); break;
                case 3: t = new Tensor(dims[0], dims[1], dims[2], true); break;
                default: t = new Tensor(dims[0], dims[1], dims[2], dims[3], true); break;
            }
            for (int i = 0; i < t.Length; i++) t.Data[i] = (float)rng.NextGaussian() * scale;
            return t;
        }

        public static Tensor Constant(IRng rng, float scale, params int[] dims)
        {
            var r = Random(rng, scale, dims);
            var t = dims.Length == 1 ? new Tensor(dims[0]) : dims.Length == 2 ? new Tensor(dims[0], dims[1]) : dims.Length == 3 ? new Tensor(dims[0], dims[1], dims[2]) : new Tensor(dims[0], dims[1], dims[2], dims[3]);
            Array.Copy(r.Data, t.Data, t.Length);
            return t;
        }

        /// <summary>
        /// f が作る出力 y について、L = Σ y·r（r は固定の乱数）の勾配を wrt の各テンソルで確かめる。
        /// 各テンソルから最大 maxPerTensor 個の要素を選んで数値微分する。
        /// </summary>
        public static void Check(Func<Tape, Tensor> f, Tensor[] wrt, float eps = 3e-3f, float rtol = 3e-2f, float atol = 2e-3f, int maxPerTensor = 24, ulong seed = 99)
        {
            // 解析的な勾配
            foreach (var t in wrt) { t.EnsureGrad(); t.ZeroGrad(); }
            var tape = new Tape(recording: true);
            var y = f(tape);
            var rng = new Xoshiro256(seed);
            var proj = new float[y.Length];
            for (int i = 0; i < proj.Length; i++) proj[i] = (float)rng.NextGaussian();
            tape.BackwardFrom(y, proj);

            var infer = new Tape(recording: false);
            double Loss()
            {
                infer.Reset();
                var o = f(infer);
                double s = 0;
                for (int i = 0; i < o.Length; i++) s += (double)o.Data[i] * proj[i];
                return s;
            }

            for (int ti = 0; ti < wrt.Length; ti++)
            {
                var t = wrt[ti];
                var analytic = (float[])t.Grad.Clone();
                int count = Math.Min(maxPerTensor, t.Length);
                for (int c = 0; c < count; c++)
                {
                    int idx = t.Length <= maxPerTensor ? c : rng.NextInt(t.Length);
                    float orig = t.Data[idx];
                    t.Data[idx] = orig + eps;
                    double lp = Loss();
                    t.Data[idx] = orig - eps;
                    double lm = Loss();
                    t.Data[idx] = orig;
                    double numeric = (lp - lm) / (2 * eps);
                    double a = analytic[idx];
                    double err = Math.Abs(a - numeric);
                    double tol = atol + rtol * Math.Max(Math.Abs(a), Math.Abs(numeric));
                    Assert.True(err <= tol, $"tensor #{ti} {t.ShapeString()} index {idx}: analytic {a:G6} numeric {numeric:G6} (err {err:G3} > tol {tol:G3})");
                }
            }
        }
    }
}
