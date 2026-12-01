using System;

namespace GameMind.Neural
{
    public sealed partial class Tape
    {
        /// <summary>
        /// ソフト教師のソフトマックス交差エントロピー（バッチ平均）。logits と target は [N, A]。
        /// mask（[N, A]、1 = 合法、0 = 非合法）を渡すと、非合法の位置はソフトマックスから除き、その位置の教師も無視する。
        /// 方策ヘッド（合法手マスク付き）、WDL の価値ヘッド、カテゴリの補助ヘッドに使う。戻り値は要素数 1 のテンソル。
        /// </summary>
        public Tensor SoftmaxCrossEntropy(Tensor logits, Tensor target, Tensor mask = null)
        {
            CheckSameLength(logits, target, "SoftmaxCrossEntropy");
            if (mask != null) CheckSameLength(logits, mask, "SoftmaxCrossEntropy(mask)");
            int a = logits.Cols, n = logits.Rows;
            var probs = New(n, a);
            var loss = New(1);
            float[] z = logits.Data, t = target.Data, p = probs.Data;
            float[] m = mask?.Data;
            double total = 0;
            for (int i = 0; i < n; i++)
            {
                int o = i * a;
                float max = float.NegativeInfinity;
                for (int j = 0; j < a; j++)
                {
                    if (m != null && m[o + j] == 0f) continue;
                    if (z[o + j] > max) max = z[o + j];
                }
                if (float.IsNegativeInfinity(max))
                {
                    for (int j = 0; j < a; j++) p[o + j] = 0f;
                    continue;
                }
                float sum = 0f;
                for (int j = 0; j < a; j++)
                {
                    if (m != null && m[o + j] == 0f)
                    {
                        p[o + j] = 0f;
                        continue;
                    }
                    float e = MathF.Exp(z[o + j] - max);
                    p[o + j] = e;
                    sum += e;
                }
                float logSum = MathF.Log(sum) + max;
                float inv = 1f / sum;
                for (int j = 0; j < a; j++)
                {
                    p[o + j] *= inv;
                    if (m != null && m[o + j] == 0f) continue;
                    if (t[o + j] != 0f) total -= t[o + j] * (z[o + j] - logSum);
                }
            }
            loss.Data[0] = (float)(total / n);
            Record(OpKind.SoftmaxCrossEntropy, loss, logits, target, mask, s0: probs);
            return loss;
        }

        private void SoftmaxCrossEntropyBackward(ref OpRecord r)
        {
            Tensor logits = r.A, target = r.B, mask = r.C;
            if (!HasGrad(logits)) return;
            int a = logits.Cols, n = logits.Rows;
            float g = r.Out.Grad[0] / n;
            float[] t = target.Data, p = r.S0.Data, dz = logits.Grad;
            float[] m = mask?.Data;
            for (int i = 0; i < n; i++)
            {
                int o = i * a;
                float ts = 0f;
                for (int j = 0; j < a; j++)
                {
                    if (m != null && m[o + j] == 0f) continue;
                    ts += t[o + j];
                }
                for (int j = 0; j < a; j++)
                {
                    if (m != null && m[o + j] == 0f) continue;
                    dz[o + j] += g * (p[o + j] * ts - t[o + j]);
                }
            }
        }

        /// <summary>平均二乗誤差（全要素の平均）。席相対の価値ヘッドや回帰の補助ヘッドに使う。</summary>
        public Tensor MeanSquaredError(Tensor prediction, Tensor target)
        {
            CheckSameLength(prediction, target, "MeanSquaredError");
            var loss = New(1);
            double s = 0;
            for (int i = 0; i < prediction.Length; i++)
            {
                float d = prediction.Data[i] - target.Data[i];
                s += d * d;
            }
            loss.Data[0] = (float)(s / prediction.Length);
            Record(OpKind.MeanSquaredError, loss, prediction, target);
            return loss;
        }

        private void MeanSquaredErrorBackward(ref OpRecord r)
        {
            Tensor pred = r.A, target = r.B;
            float g = 2f * r.Out.Grad[0] / pred.Length;
            if (HasGrad(pred)) for (int i = 0; i < pred.Length; i++) pred.Grad[i] += g * (pred.Data[i] - target.Data[i]);
            if (HasGrad(target)) for (int i = 0; i < pred.Length; i++) target.Grad[i] -= g * (pred.Data[i] - target.Data[i]);
        }

        /// <summary>シグモイドの 2 値交差エントロピー（ロジットを受け取る、全要素の平均）。複数ラベルの補助ヘッドに使う。</summary>
        public Tensor BinaryCrossEntropy(Tensor logits, Tensor target)
        {
            CheckSameLength(logits, target, "BinaryCrossEntropy");
            var loss = New(1);
            double s = 0;
            for (int i = 0; i < logits.Length; i++)
            {
                float z = logits.Data[i], t = target.Data[i];
                s += Math.Max(z, 0f) - z * t + MathF.Log(1f + MathF.Exp(-Math.Abs(z)));
            }
            loss.Data[0] = (float)(s / logits.Length);
            Record(OpKind.BinaryCrossEntropy, loss, logits, target);
            return loss;
        }

        private void BinaryCrossEntropyBackward(ref OpRecord r)
        {
            Tensor logits = r.A, target = r.B;
            if (!HasGrad(logits)) return;
            float g = r.Out.Grad[0] / logits.Length;
            for (int i = 0; i < logits.Length; i++)
            {
                float s = 1f / (1f + MathF.Exp(-logits.Data[i]));
                logits.Grad[i] += g * (s - target.Data[i]);
            }
        }
    }
}
