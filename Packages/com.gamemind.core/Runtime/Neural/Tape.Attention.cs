using System;
using System.Runtime.CompilerServices;

namespace GameMind.Neural
{
    public sealed partial class Tape
    {
        private float[] attnQ, attnK, attnV, attnO, attnT, attnD;

        private static float[] Ensure(ref float[] buffer, int size)
        {
            if (buffer == null || buffer.Length < size) buffer = new float[Math.Max(size, 64)];
            return buffer;
        }

        /// <summary>x[N, T, D] のサンプル b・ヘッド h の [T, dh] を dst に詰める。</summary>
        private static void GatherHead(float[] x, int b, int h, int t, int d, int dh, float[] dst)
        {
            int baseT = b * t * d + h * dh;
            for (int i = 0; i < t; i++) Array.Copy(x, baseT + i * d, dst, i * dh, dh);
        }

        /// <summary>src[T, dh] をサンプル b・ヘッド h の位置に足す。</summary>
        private static void ScatterAddHead(float[] src, int b, int h, int t, int d, int dh, float[] x)
        {
            int baseT = b * t * d + h * dh;
            for (int i = 0; i < t; i++) AddInto(x, baseT + i * d, src, i * dh, dh);
        }

        /// <summary>
        /// マルチヘッドのスケール付き内積注意。q・k・v は [N, T, D]（D = heads × headDim、射影済み）。
        /// validLengths[n] はサンプル n の有効なトークン数で、それ以降のキーはマスクされる（null なら全トークン有効）。
        /// 出力は [N, T, D]（ヘッドを連結したもの。出力射影は呼び出し側で行う）。
        /// サンプル・ヘッドごとに Q・K・V を連続領域に集め、QKᵀ と PV を SIMD の行列積で計算する。
        /// </summary>
        [MethodImpl(Gemm.Hot)]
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
            float[] qh = Ensure(ref attnQ, t * dh), kt = Ensure(ref attnK, t * dh), vh = Ensure(ref attnV, t * dh), oh = Ensure(ref attnO, t * dh);
            float[] kh = Ensure(ref attnT, t * dh);
            float[] pd = probs.Data, od = o.Data;
            for (int b = 0; b < n; b++)
            {
                int len = validLengths == null ? t : validLengths[b];
                if (len < 1 || len > t) throw new ArgumentOutOfRangeException(nameof(validLengths), "valid length " + len + " out of [1, " + t + "]");
                for (int h = 0; h < heads; h++)
                {
                    GatherHead(q.Data, b, h, t, d, dh, qh);
                    GatherHead(k.Data, b, h, t, d, dh, kh);
                    GatherHead(v.Data, b, h, t, d, dh, vh);
                    Gemm.Transpose(kh, 0, t, dh, kt, 0);
                    int pOff = (b * heads + h) * t * t;
                    // S = Q Kᵀ（[T, T]）
                    Gemm.MatMul(qh, 0, kt, 0, pd, pOff, t, dh, t, false);
                    for (int i = 0; i < t; i++)
                    {
                        int row = pOff + i * t;
                        float max = float.NegativeInfinity;
                        for (int j = 0; j < len; j++)
                        {
                            float sv = pd[row + j] * scale;
                            pd[row + j] = sv;
                            if (sv > max) max = sv;
                        }
                        float sum = 0f;
                        for (int j = 0; j < len; j++)
                        {
                            float ex = MathF.Exp(pd[row + j] - max);
                            pd[row + j] = ex;
                            sum += ex;
                        }
                        float inv = 1f / sum;
                        for (int j = 0; j < len; j++) pd[row + j] *= inv;
                        for (int j = len; j < t; j++) pd[row + j] = 0f;
                    }
                    // O = P V（P の行の幅は T。マスクした列の P は 0 なので全列で掛けてよい）
                    Gemm.MatMul(pd, pOff, vh, 0, oh, 0, t, t, dh, false);
                    int baseT = b * t * d + h * dh;
                    for (int i = 0; i < t; i++) Array.Copy(oh, i * dh, od, baseT + i * d, dh);
                }
            }
            Record(OpKind.Attention, o, q, k, v, s0: probs, i0: heads, ints: validLengths);
            AttentionCapture?.Add(probs);
            return o;
        }

        private void AttentionBackward(ref OpRecord r)
        {
            Tensor q = r.A, k = r.B, v = r.C, o = r.Out, probs = r.S0;
            int heads = r.I0;
            int[] validLengths = r.Ints;
            int n = q.Dim(0), t = q.Dim(1), d = q.Dim(2), dh = d / heads;
            float scale = 1f / MathF.Sqrt(dh);
            bool gq = HasGrad(q), gk = HasGrad(k), gv = HasGrad(v);
            float[] qh = Ensure(ref attnQ, t * dh), kh = Ensure(ref attnK, t * dh), vh = Ensure(ref attnV, t * dh), doh = Ensure(ref attnO, t * dh);
            float[] tmp = Ensure(ref attnT, t * dh), dp = Ensure(ref attnD, t * t);
            float[] pd = probs.Data;
            for (int b = 0; b < n; b++)
            {
                int len = validLengths == null ? t : validLengths[b];
                for (int h = 0; h < heads; h++)
                {
                    int pOff = (b * heads + h) * t * t;
                    GatherHead(o.Grad, b, h, t, d, dh, doh);
                    if (gv)
                    {
                        // dV = Pᵀ dO（マスクしたキーの行は P が 0 なので 0 になる）
                        Gemm.MatMulTransA(pd, pOff, doh, 0, tmp, 0, t, t, dh, false);
                        ScatterAddHead(tmp, b, h, t, d, dh, v.Grad);
                    }
                    if (!gq && !gk) continue;
                    GatherHead(v.Data, b, h, t, d, dh, vh);
                    // dP = dO Vᵀ
                    Gemm.MatMulTransB(doh, 0, vh, 0, dp, 0, t, dh, len, false);
                    // dS = P ⊙ (dP − Σ P·dP) × scale（[T, len] に詰めて置く）
                    for (int i = 0; i < t; i++)
                    {
                        int row = pOff + i * t, drow = i * len;
                        float dot = 0f;
                        for (int j = 0; j < len; j++) dot += pd[row + j] * dp[drow + j];
                        for (int j = 0; j < len; j++) dp[drow + j] = pd[row + j] * (dp[drow + j] - dot) * scale;
                    }
                    if (gq)
                    {
                        // dQ = dS K
                        GatherHead(k.Data, b, h, t, d, dh, kh);
                        Gemm.MatMul(dp, 0, kh, 0, tmp, 0, t, len, dh, false);
                        ScatterAddHead(tmp, b, h, t, d, dh, q.Grad);
                    }
                    if (gk)
                    {
                        // dK = dSᵀ Q（有効な len 行）
                        GatherHead(q.Data, b, h, t, d, dh, qh);
                        Gemm.MatMulTransA(dp, 0, qh, 0, tmp, 0, len, t, dh, false);
                        Array.Clear(tmp, len * dh, (t - len) * dh);
                        ScatterAddHead(tmp, b, h, t, d, dh, k.Grad);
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
