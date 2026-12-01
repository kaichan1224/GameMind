using System;
using System.Collections.Generic;

namespace GameMind.Neural
{
    /// <summary>最適化の基底クラス。<see cref="Step"/> でパラメータを更新し、<see cref="ZeroGrad"/> で勾配を消す。</summary>
    public abstract class Optimizer
    {
        protected Optimizer(IReadOnlyList<Parameter> parameters)
        {
            Parameters = parameters ?? throw new ArgumentNullException(nameof(parameters));
            foreach (var p in parameters) p.Value.EnsureGrad();
        }

        /// <summary>更新するパラメータ。</summary>
        public IReadOnlyList<Parameter> Parameters { get; }

        /// <summary>学習率（スケジュールで毎ステップ書き換えてよい）。</summary>
        public float LearningRate { get; set; } = 1e-3f;

        /// <summary>分離型の重み減衰の係数（Weight の種類のパラメータだけにかける）。</summary>
        public float WeightDecay { get; set; } = 0.01f;

        /// <summary>これまでのステップ数。</summary>
        public int StepCount { get; protected set; }

        /// <summary>累積した勾配でパラメータを 1 回更新する。</summary>
        public abstract void Step();

        /// <summary>全パラメータの勾配を 0 にする。</summary>
        public void ZeroGrad()
        {
            var ps = Parameters;
            for (int i = 0; i < ps.Count; i++) ps[i].Value.ZeroGrad();
        }
    }

    /// <summary>
    /// AdamW（Loshchilov &amp; Hutter 2019）。重み減衰は勾配と分離して lr × wd × w を引く。
    /// バイアス・正規化・埋め込みには重み減衰をかけない（<see cref="Parameter.UsesWeightDecay"/>）。
    /// </summary>
    public sealed class AdamW : Optimizer
    {
        private readonly float[][] m, v;

        public AdamW(IReadOnlyList<Parameter> parameters, float learningRate = 1e-3f, float weightDecay = 0.01f, float beta1 = 0.9f, float beta2 = 0.999f, float epsilon = 1e-8f)
            : base(parameters)
        {
            LearningRate = learningRate;
            WeightDecay = weightDecay;
            Beta1 = beta1;
            Beta2 = beta2;
            Epsilon = epsilon;
            m = new float[parameters.Count][];
            v = new float[parameters.Count][];
            for (int i = 0; i < parameters.Count; i++)
            {
                m[i] = new float[parameters[i].Length];
                v[i] = new float[parameters[i].Length];
            }
        }

        public float Beta1 { get; set; }
        public float Beta2 { get; set; }
        public float Epsilon { get; set; }

        public override void Step()
        {
            StepCount++;
            float bc1 = 1f - MathF.Pow(Beta1, StepCount);
            float bc2 = 1f - MathF.Pow(Beta2, StepCount);
            for (int i = 0; i < Parameters.Count; i++) Update(i, Parameters[i], bc1, bc2);
        }

        internal void Update(int i, Parameter p, float bc1, float bc2)
        {
            float[] w = p.Value.Data, g = p.Value.Grad, mi = m[i], vi = v[i];
            float lr = LearningRate, b1 = Beta1, b2 = Beta2, eps = Epsilon;
            float decay = p.UsesWeightDecay ? 1f - lr * WeightDecay : 1f;
            float stepSize = lr / bc1;
            float invBc2 = 1f / bc2;
            for (int j = 0; j < p.Length; j++)
            {
                float gj = g[j];
                float mj = mi[j] = b1 * mi[j] + (1f - b1) * gj;
                float vj = vi[j] = b2 * vi[j] + (1f - b2) * gj * gj;
                w[j] = w[j] * decay - stepSize * mj / (MathF.Sqrt(vj * invBc2) + eps);
            }
        }
    }

    /// <summary>
    /// Muon（実験的、Jordan ほか 2024）：行列パラメータの運動量を Newton-Schulz 反復で直交化して更新する。
    /// 対象は胴体の重み行列だけで、入力の埋め込み・出力ヘッド（<see cref="Parameter.IsBoundary"/>）・バイアス・正規化・埋め込みは内部の AdamW で更新する。
    /// 更新量は RMS が AdamW と同程度になるよう 0.2 × √max(rows, cols) 倍する（Moonlight の調整）ので、学習率は AdamW と同じ目安でよい。
    /// </summary>
    public sealed class Muon : Optimizer
    {
        private readonly AdamW adam;
        private readonly bool[] useMuon;
        private readonly float[][] momentum;
        private float[] x, a, b, t;

        public Muon(IReadOnlyList<Parameter> parameters, float learningRate = 1e-3f, float weightDecay = 0.01f, float momentumCoefficient = 0.95f, int newtonSchulzSteps = 5)
            : base(parameters)
        {
            LearningRate = learningRate;
            WeightDecay = weightDecay;
            Momentum = momentumCoefficient;
            NewtonSchulzSteps = newtonSchulzSteps;
            adam = new AdamW(parameters, learningRate, weightDecay);
            useMuon = new bool[parameters.Count];
            momentum = new float[parameters.Count][];
            int maxSize = 0, maxSq = 0;
            for (int i = 0; i < parameters.Count; i++)
            {
                var p = parameters[i];
                if (p.Kind == ParameterKind.Weight && !p.IsBoundary && p.Rows > 1 && p.Cols > 1)
                {
                    useMuon[i] = true;
                    momentum[i] = new float[p.Length];
                    maxSize = Math.Max(maxSize, p.Length);
                    int s = Math.Min(p.Rows, p.Cols);
                    maxSq = Math.Max(maxSq, s * s);
                }
            }
            x = new float[Math.Max(1, maxSize)];
            t = new float[Math.Max(1, maxSize)];
            a = new float[Math.Max(1, maxSq)];
            b = new float[Math.Max(1, maxSq)];
        }

        /// <summary>運動量の係数（Nesterov）。</summary>
        public float Momentum { get; set; }

        /// <summary>Newton-Schulz の反復回数。</summary>
        public int NewtonSchulzSteps { get; set; }

        /// <summary>Muon で更新するパラメータか。</summary>
        public bool IsMuonParameter(int index) => useMuon[index];

        public override void Step()
        {
            StepCount++;
            adam.LearningRate = LearningRate;
            adam.WeightDecay = WeightDecay;
            float bc1 = 1f - MathF.Pow(adam.Beta1, StepCount);
            float bc2 = 1f - MathF.Pow(adam.Beta2, StepCount);
            for (int i = 0; i < Parameters.Count; i++)
            {
                var p = Parameters[i];
                if (!useMuon[i])
                {
                    adam.Update(i, p, bc1, bc2);
                    continue;
                }
                float[] g = p.Value.Grad, buf = momentum[i], w = p.Value.Data;
                int len = p.Length;
                float mu = Momentum;
                for (int j = 0; j < len; j++)
                {
                    buf[j] = mu * buf[j] + g[j];
                    x[j] = g[j] + mu * buf[j]; // Nesterov
                }
                Orthogonalize(x, p.Rows, p.Cols);
                float scale = 0.2f * MathF.Sqrt(Math.Max(p.Rows, p.Cols)) * LearningRate;
                float decay = 1f - LearningRate * WeightDecay;
                for (int j = 0; j < len; j++) w[j] = w[j] * decay - scale * x[j];
            }
        }

        /// <summary>
        /// x[rows, cols] を Newton-Schulz の 5 次反復（係数 3.4445, −4.7750, 2.0315）でおおよそ直交化する（その場で書き換える）。
        /// 行が列より多ければ転置して小さい側の Gram 行列で計算する。
        /// </summary>
        private void Orthogonalize(float[] g, int rows, int cols)
        {
            const float ca = 3.4445f, cb = -4.7750f, cc = 2.0315f;
            int len = rows * cols;
            double norm = 0;
            for (int j = 0; j < len; j++) norm += (double)g[j] * g[j];
            float inv = 1f / ((float)Math.Sqrt(norm) + 1e-7f);
            bool transposed = rows > cols;
            int r = transposed ? cols : rows, c = transposed ? rows : cols;
            float[] cur = t;
            if (transposed) Gemm.Transpose(g, 0, rows, cols, cur, 0);
            else Array.Copy(g, cur, len);
            for (int j = 0; j < len; j++) cur[j] *= inv;
            for (int step = 0; step < NewtonSchulzSteps; step++)
            {
                // A = X Xᵀ [r, r]
                Gemm.MatMulTransB(cur, 0, cur, 0, a, 0, r, c, r, false);
                // B = cb·A + cc·A·A
                Gemm.MatMul(a, 0, a, 0, b, 0, r, r, r, false);
                for (int j = 0; j < r * r; j++) b[j] = cb * a[j] + cc * b[j];
                // X = ca·X + B·X
                Gemm.MatMul(b, 0, cur, 0, g, 0, r, r, c, false);
                for (int j = 0; j < len; j++) cur[j] = ca * cur[j] + g[j];
            }
            if (transposed) Gemm.Transpose(cur, 0, r, c, g, 0);
            else Array.Copy(cur, g, len);
        }
    }

    /// <summary>勾配のノルムに関する処理。</summary>
    public static class GradientClipping
    {
        /// <summary>全パラメータの勾配の L2 ノルムを返す。</summary>
        public static float GlobalNorm(IReadOnlyList<Parameter> parameters)
        {
            double s = 0;
            for (int i = 0; i < parameters.Count; i++)
            {
                var p = parameters[i];
                var g = p.Value.Grad;
                if (g == null) continue;
                for (int j = 0; j < p.Length; j++) s += (double)g[j] * g[j];
            }
            return (float)Math.Sqrt(s);
        }

        /// <summary>全体の L2 ノルムが maxNorm を超えていたら、全勾配を同じ比率で縮める。クリップ前のノルムを返す。</summary>
        public static float ClipByGlobalNorm(IReadOnlyList<Parameter> parameters, float maxNorm)
        {
            float norm = GlobalNorm(parameters);
            if (norm > maxNorm && norm > 0f)
            {
                float k = maxNorm / norm;
                for (int i = 0; i < parameters.Count; i++)
                {
                    var p = parameters[i];
                    var g = p.Value.Grad;
                    if (g == null) continue;
                    for (int j = 0; j < p.Length; j++) g[j] *= k;
                }
            }
            return norm;
        }
    }

    /// <summary>学習率のスケジュール。</summary>
    public static class LearningRateSchedule
    {
        /// <summary>
        /// 線形ウォームアップ ＋ コサイン減衰。step &lt; warmup では 0 から peak まで線形に上げ、その後 total までに min へコサインで下げる。
        /// </summary>
        public static float WarmupCosine(int step, int warmupSteps, int totalSteps, float peak, float min = 0f)
        {
            if (step < warmupSteps) return peak * (step + 1) / warmupSteps;
            if (step >= totalSteps) return min;
            double progress = (double)(step - warmupSteps) / Math.Max(1, totalSteps - warmupSteps);
            return (float)(min + 0.5 * (peak - min) * (1 + Math.Cos(Math.PI * progress)));
        }
    }

    /// <summary>
    /// パラメータの指数移動平均（EMA 重み）。学習中のネットとは別に平均した重みを持ち、推論・自己対戦に使う。
    /// </summary>
    public sealed class ExponentialMovingAverage
    {
        private readonly IReadOnlyList<Parameter> parameters;
        private readonly float[][] shadow;

        /// <param name="parameters">追従するパラメータ。</param>
        /// <param name="decay">減衰率（0.999 など）。</param>
        public ExponentialMovingAverage(IReadOnlyList<Parameter> parameters, float decay = 0.999f)
        {
            this.parameters = parameters ?? throw new ArgumentNullException(nameof(parameters));
            Decay = decay;
            shadow = new float[parameters.Count][];
            for (int i = 0; i < parameters.Count; i++) shadow[i] = (float[])parameters[i].Value.Data.Clone();
        }

        /// <summary>減衰率。</summary>
        public float Decay { get; set; }

        /// <summary>更新回数。</summary>
        public int UpdateCount { get; private set; }

        /// <summary>
        /// 現在のパラメータで平均を更新する。初期は (1 + n) / (10 + n) で減衰率を抑え、早く追いつかせる。
        /// </summary>
        public void Update()
        {
            UpdateCount++;
            float d = Math.Min(Decay, (1f + UpdateCount) / (10f + UpdateCount));
            for (int i = 0; i < parameters.Count; i++)
            {
                float[] s = shadow[i], w = parameters[i].Value.Data;
                for (int j = 0; j < parameters[i].Length; j++) s[j] = d * s[j] + (1f - d) * w[j];
            }
        }

        /// <summary>平均した重みを target（同じ並びのパラメータを持つネット）に書く。</summary>
        public void CopyTo(Network target)
        {
            var dst = target.Parameters;
            if (dst.Count != shadow.Length) throw new ArgumentException("parameter count mismatch");
            for (int i = 0; i < dst.Count; i++)
            {
                if (dst[i].Length != parameters[i].Length) throw new ArgumentException("parameter mismatch: " + dst[i].Name);
                Array.Copy(shadow[i], dst[i].Value.Data, dst[i].Length);
            }
        }

        /// <summary>i 番目のパラメータの平均値。</summary>
        public ReadOnlySpan<float> Averaged(int index) => new ReadOnlySpan<float>(shadow[index], 0, parameters[index].Length);
    }
}
