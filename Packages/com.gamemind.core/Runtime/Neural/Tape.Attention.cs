using System;

namespace GameMind.Neural
{
    public sealed partial class Tape
    {
        private float[] attnScratch;

        /// <summary>
        /// マルチヘッドのスケール付き内積注意。q・k・v は [N, T, D]（D = heads × headDim、射影済み）。
        /// validLengths[n] はサンプル n の有効なトークン数で、それ以降のキーはマスクされる（null なら全トークン有効）。
        /// 出力は [N, T, D]（ヘッドを連結したもの。出力射影は呼び出し側で行う）。
        /// </summary>
        public Tensor Attention(Tensor q, Tensor k, Tensor v, int heads, int[] validLengths)
        {
            if (q.Rank != 3) throw new ArgumentException("Attention: q must be [N, T, D], got " + q.ShapeString());
            CheckSameLength(q, k, "Attention");
            CheckSameLength(q, v, "Attention");
            int n = q.Dim(0), t = q.Dim(1), d = q.Dim(2);
            if (heads < 1 || d % heads != 0) throw new ArgumentException("Attention: model dim " + d + " is not divisible by heads " + heads);
            int dh = d / heads;
            float scale = 1f / MathF.Sqrt(dh);
            var probs = New(n, heads, t, t);
            var o = New(n, t, d);
            float[] qd = q.Data, kd = k.Data, vd = v.Data, pd = probs.Data, od = o.Data;
            Array.Clear(od, 0, o.Length);
            for (int b = 0; b < n; b++)
            {
                int len = validLengths == null ? t : validLengths[b];
                if (len < 1 || len > t) throw new ArgumentOutOfRangeException(nameof(validLengths), "valid length " + len + " out of [1, " + t + "]");
                int baseT = b * t * d;
                for (int h = 0; h < heads; h++)
                {
                    int hOff = h * dh;
                    for (int i = 0; i < t; i++)
                    {
                        int pRow = ((b * heads + h) * t + i) * t;
                        int qi = baseT + i * d + hOff;
                        float max = float.NegativeInfinity;
                        for (int j = 0; j < len; j++)
                        {
                            int kj = baseT + j * d + hOff;
                            float s = 0f;
                            for (int e = 0; e < dh; e++) s += qd[qi + e] * kd[kj + e];
                            s *= scale;
                            pd[pRow + j] = s;
                            if (s > max) max = s;
                        }
                        float sum = 0f;
                        for (int j = 0; j < len; j++)
                        {
                            float ex = MathF.Exp(pd[pRow + j] - max);
                            pd[pRow + j] = ex;
                            sum += ex;
                        }
                        float inv = 1f / sum;
                        for (int j = 0; j < len; j++) pd[pRow + j] *= inv;
                        for (int j = len; j < t; j++) pd[pRow + j] = 0f;
                        int oi = baseT + i * d + hOff;
                        for (int j = 0; j < len; j++)
                        {
                            float p = pd[pRow + j];
                            int vj = baseT + j * d + hOff;
                            for (int e = 0; e < dh; e++) od[oi + e] += p * vd[vj + e];
                        }
                    }
                }
            }
            Record(OpKind.Attention, o, q, k, v, s0: probs, i0: heads, ints: validLengths);
            return o;
        }

        private void AttentionBackward(ref OpRecord r)
        {
            Tensor q = r.A, k = r.B, v = r.C, o = r.Out, probs = r.S0;
            int heads = r.I0;
            int[] validLengths = r.Ints;
            int n = q.Dim(0), t = q.Dim(1), d = q.Dim(2), dh = d / heads;
            float scale = 1f / MathF.Sqrt(dh);
            float[] qd = q.Data, kd = k.Data, vd = v.Data, pd = probs.Data, dO = o.Grad;
            bool gq = HasGrad(q), gk = HasGrad(k), gv = HasGrad(v);
            if (attnScratch == null || attnScratch.Length < t) attnScratch = new float[Math.Max(t, 16)];
            float[] dp = attnScratch;
            for (int b = 0; b < n; b++)
            {
                int len = validLengths == null ? t : validLengths[b];
                int baseT = b * t * d;
                for (int h = 0; h < heads; h++)
                {
                    int hOff = h * dh;
                    for (int i = 0; i < t; i++)
                    {
                        int pRow = ((b * heads + h) * t + i) * t;
                        int oi = baseT + i * d + hOff;
                        float dot = 0f;
                        for (int j = 0; j < len; j++)
                        {
                            int vj = baseT + j * d + hOff;
                            float s = 0f;
                            for (int e = 0; e < dh; e++) s += dO[oi + e] * vd[vj + e];
                            dp[j] = s;
                            dot += s * pd[pRow + j];
                            if (gv)
                            {
                                float p = pd[pRow + j];
                                for (int e = 0; e < dh; e++) v.Grad[vj + e] += p * dO[oi + e];
                            }
                        }
                        for (int j = 0; j < len; j++)
                        {
                            float ds = pd[pRow + j] * (dp[j] - dot) * scale;
                            if (ds == 0f) continue;
                            int kj = baseT + j * d + hOff;
                            if (gq) for (int e = 0; e < dh; e++) q.Grad[oi + e] += ds * kd[kj + e];
                            if (gk) for (int e = 0; e < dh; e++) k.Grad[kj + e] += ds * qd[oi + e];
                        }
                    }
                }
            }
        }

        // ================= トークン操作 =================

        /// <summary>
        /// トークン列 x[N, T, D] に位置埋め込みを足す。先頭 start 個（CLS など）には足さない。
        /// その後の gridH × gridW 個には rowEmbedding[gridH, D] と colEmbedding[gridW, D] の和（2 次元位置）を、
        /// 残りには sequenceEmbedding[S, D] の行（系列位置）を足す。不要な埋め込みは null でよい。
        /// </summary>
        public Tensor AddPositional(Tensor x, Tensor sequenceEmbedding, Tensor rowEmbedding, Tensor colEmbedding, int start, int gridH, int gridW)
        {
            if (x.Rank != 3) throw new ArgumentException("AddPositional: x must be [N, T, D], got " + x.ShapeString());
            int n = x.Dim(0), t = x.Dim(1), d = x.Dim(2);
            int grid = gridH * gridW;
            if (grid > 0 && (rowEmbedding == null || colEmbedding == null || rowEmbedding.Length != gridH * d || colEmbedding.Length != gridW * d))
                throw new ArgumentException("AddPositional: grid embeddings must be [" + gridH + ", " + d + "] and [" + gridW + ", " + d + "]");
            int seqRows = sequenceEmbedding == null ? 0 : sequenceEmbedding.Length / d;
            var y = NewLike(x);
            Array.Copy(x.Data, y.Data, x.Length);
            for (int b = 0; b < n; b++)
            {
                for (int i = start; i < t; i++)
                {
                    int p = i - start;
                    int o = (b * t + i) * d;
                    if (p < grid)
                    {
                        AddInto(y.Data, o, rowEmbedding.Data, (p / gridW) * d, d);
                        AddInto(y.Data, o, colEmbedding.Data, (p % gridW) * d, d);
                    }
                    else if (p - grid < seqRows)
                    {
                        AddInto(y.Data, o, sequenceEmbedding.Data, (p - grid) * d, d);
                    }
                }
            }
            Record(OpKind.AddPositional, y, x, sequenceEmbedding, rowEmbedding, colEmbedding, i0: start, i1: gridH, i2: gridW);
            return y;
        }

        private void AddPositionalBackward(ref OpRecord r)
        {
            Tensor x = r.A, seq = r.B, row = r.C, col = r.D, y = r.Out;
            int start = r.I0, gridH = r.I1, gridW = r.I2, grid = gridH * gridW;
            int n = x.Dim(0), t = x.Dim(1), d = x.Dim(2);
            int seqRows = seq == null ? 0 : seq.Length / d;
            if (HasGrad(x)) AddInto(x.Grad, 0, y.Grad, 0, x.Length);
            for (int b = 0; b < n; b++)
            {
                for (int i = start; i < t; i++)
                {
                    int p = i - start;
                    int o = (b * t + i) * d;
                    if (p < grid)
                    {
                        if (HasGrad(row)) AddInto(row.Grad, (p / gridW) * d, y.Grad, o, d);
                        if (HasGrad(col)) AddInto(col.Grad, (p % gridW) * d, y.Grad, o, d);
                    }
                    else if (p - grid < seqRows && HasGrad(seq))
                    {
                        AddInto(seq.Grad, (p - grid) * d, y.Grad, o, d);
                    }
                }
            }
        }

        /// <summary>x[N, T, D] の先頭にトークン token[D]（CLS など）を付けて [N, T+1, D] にする。</summary>
        public Tensor PrependToken(Tensor x, Tensor token)
        {
            if (x.Rank != 3) throw new ArgumentException("PrependToken: x must be [N, T, D], got " + x.ShapeString());
            int n = x.Dim(0), t = x.Dim(1), d = x.Dim(2);
            if (token.Length != d) throw new ArgumentException("PrependToken: token length must be " + d);
            var y = New(n, t + 1, d);
            for (int b = 0; b < n; b++)
            {
                Array.Copy(token.Data, 0, y.Data, b * (t + 1) * d, d);
                Array.Copy(x.Data, b * t * d, y.Data, (b * (t + 1) + 1) * d, t * d);
            }
            Record(OpKind.PrependToken, y, x, token);
            return y;
        }

        private void PrependTokenBackward(ref OpRecord r)
        {
            Tensor x = r.A, token = r.B, y = r.Out;
            int n = x.Dim(0), t = x.Dim(1), d = x.Dim(2);
            for (int b = 0; b < n; b++)
            {
                if (HasGrad(token)) AddInto(token.Grad, 0, y.Grad, b * (t + 1) * d, d);
                if (HasGrad(x)) AddInto(x.Grad, b * t * d, y.Grad, (b * (t + 1) + 1) * d, t * d);
            }
        }

        /// <summary>x[N, T, D] から index 番目のトークンを取り出して [N, D] にする（CLS の読み出し）。</summary>
        public Tensor SelectToken(Tensor x, int index)
        {
            if (x.Rank != 3) throw new ArgumentException("SelectToken: x must be [N, T, D], got " + x.ShapeString());
            int n = x.Dim(0), t = x.Dim(1), d = x.Dim(2);
            if ((uint)index >= (uint)t) throw new ArgumentOutOfRangeException(nameof(index));
            var y = New(n, d);
            for (int b = 0; b < n; b++) Array.Copy(x.Data, (b * t + index) * d, y.Data, b * d, d);
            Record(OpKind.SelectToken, y, x, i0: index);
            return y;
        }

        private void SelectTokenBackward(ref OpRecord r)
        {
            Tensor x = r.A, y = r.Out;
            if (!HasGrad(x)) return;
            int n = x.Dim(0), t = x.Dim(1), d = x.Dim(2);
            for (int b = 0; b < n; b++) AddInto(x.Grad, (b * t + r.I0) * d, y.Grad, b * d, d);
        }
    }
}
