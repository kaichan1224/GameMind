using System;
using System.Runtime.CompilerServices;

namespace GameMind.Neural
{
    public sealed partial class Tape
    {
        private float[] backwardScratch;

        private float[] BackwardScratch(int size)
        {
            if (backwardScratch == null || backwardScratch.Length < size) backwardScratch = new float[size];
            return backwardScratch;
        }

        // ================= 正規化 =================

        /// <summary>LayerNorm：最後の次元で平均 0・分散 1 に正規化し、gamma 倍して beta を足す。</summary>
        [MethodImpl(Gemm.Hot)]
        public Tensor LayerNorm(Tensor x, Tensor gamma, Tensor beta, float epsilon = 1e-5f)
        {
            int cols = x.Cols, rows = x.Rows;
            if (gamma.Length != cols || beta.Length != cols) throw new ArgumentException("LayerNorm: gamma/beta length must be " + cols);
            var y = NewLike(x);
            var stats = New(rows, 2);
            float[] xd = x.Data, yd = y.Data, gd = gamma.Data, bd = beta.Data, sd = stats.Data;
            for (int i = 0; i < rows; i++)
            {
                int o = i * cols;
                float mean = 0f;
                for (int j = 0; j < cols; j++) mean += xd[o + j];
                mean /= cols;
                float var = 0f;
                for (int j = 0; j < cols; j++)
                {
                    float d = xd[o + j] - mean;
                    var += d * d;
                }
                float rstd = 1f / MathF.Sqrt(var / cols + epsilon);
                sd[2 * i] = mean;
                sd[2 * i + 1] = rstd;
                for (int j = 0; j < cols; j++) yd[o + j] = (xd[o + j] - mean) * rstd * gd[j] + bd[j];
            }
            Record(OpKind.LayerNorm, y, x, gamma, beta, s0: stats);
            return y;
        }

        private void LayerNormBackward(ref OpRecord r)
        {
            Tensor x = r.A, gamma = r.B, beta = r.C, y = r.Out;
            int cols = x.Cols, rows = x.Rows;
            float[] xd = x.Data, gd = gamma.Data, dy = y.Grad, sd = r.S0.Data;
            bool gx = HasGrad(x), gg = HasGrad(gamma), gb = HasGrad(beta);
            for (int i = 0; i < rows; i++)
            {
                int o = i * cols;
                float mean = sd[2 * i], rstd = sd[2 * i + 1];
                float sumG = 0f, sumGx = 0f;
                for (int j = 0; j < cols; j++)
                {
                    float xh = (xd[o + j] - mean) * rstd;
                    float g = dy[o + j] * gd[j];
                    sumG += g;
                    sumGx += g * xh;
                    if (gg) gamma.Grad[j] += dy[o + j] * xh;
                    if (gb) beta.Grad[j] += dy[o + j];
                }
                if (!gx) continue;
                float mg = sumG / cols, mgx = sumGx / cols;
                for (int j = 0; j < cols; j++)
                {
                    float xh = (xd[o + j] - mean) * rstd;
                    float g = dy[o + j] * gd[j];
                    x.Grad[o + j] += rstd * (g - mg - xh * mgx);
                }
            }
        }

        /// <summary>RMSNorm：最後の次元の二乗平均平方根で割り、gamma 倍する。</summary>
        [MethodImpl(Gemm.Hot)]
        public Tensor RmsNorm(Tensor x, Tensor gamma, float epsilon = 1e-6f)
        {
            int cols = x.Cols, rows = x.Rows;
            if (gamma.Length != cols) throw new ArgumentException("RmsNorm: gamma length must be " + cols);
            var y = NewLike(x);
            var stats = New(rows);
            float[] xd = x.Data, yd = y.Data, gd = gamma.Data, sd = stats.Data;
            for (int i = 0; i < rows; i++)
            {
                int o = i * cols;
                float ss = 0f;
                for (int j = 0; j < cols; j++) ss += xd[o + j] * xd[o + j];
                float rstd = 1f / MathF.Sqrt(ss / cols + epsilon);
                sd[i] = rstd;
                for (int j = 0; j < cols; j++) yd[o + j] = xd[o + j] * rstd * gd[j];
            }
            Record(OpKind.RmsNorm, y, x, gamma, s0: stats);
            return y;
        }

        private void RmsNormBackward(ref OpRecord r)
        {
            Tensor x = r.A, gamma = r.B, y = r.Out;
            int cols = x.Cols, rows = x.Rows;
            float[] xd = x.Data, gd = gamma.Data, dy = y.Grad, sd = r.S0.Data;
            bool gx = HasGrad(x), gg = HasGrad(gamma);
            for (int i = 0; i < rows; i++)
            {
                int o = i * cols;
                float rstd = sd[i];
                float sumGx = 0f;
                for (int j = 0; j < cols; j++)
                {
                    float g = dy[o + j] * gd[j];
                    sumGx += g * xd[o + j];
                    if (gg) gamma.Grad[j] += dy[o + j] * xd[o + j] * rstd;
                }
                if (!gx) continue;
                float k = rstd * rstd * sumGx / cols;
                for (int j = 0; j < cols; j++)
                {
                    float g = dy[o + j] * gd[j];
                    x.Grad[o + j] += rstd * (g - xd[o + j] * k);
                }
            }
        }

        // ================= 畳み込み =================

        /// <summary>
        /// 2 次元畳み込み（NHWC、ストライド 1、"same" パディング）。x は [N, H, W, C]、weight は [k·k·C, Cout]（(ky, kx, c) の順）、
        /// bias は [Cout] か null。kernel は奇数。im2col で 1 回の行列積にまとめる。kernel = 1 なら Linear と同じ。
        /// </summary>
        public Tensor Conv2D(Tensor x, Tensor weight, Tensor bias, int kernel)
        {
            if (x.Rank != 4) throw new ArgumentException("Conv2D: input must be [N, H, W, C], got " + x.ShapeString());
            if (kernel < 1 || (kernel & 1) == 0) throw new ArgumentOutOfRangeException(nameof(kernel), "kernel must be odd");
            int n = x.Dim(0), h = x.Dim(1), w = x.Dim(2), c = x.Dim(3);
            int kc = kernel * kernel * c;
            if (weight.Dim(0) != kc) throw new ArgumentException("Conv2D: weight " + weight.ShapeString() + " expects " + kc + " rows");
            if (kernel == 1) return Linear(x, weight, bias);
            int cout = weight.Dim(1);
            int positions = n * h * w;
            var col = New(positions, kc);
            Im2Col(x.Data, n, h, w, c, kernel, col.Data);
            var y = New(n, h, w, cout);
            Gemm.MatMul(col.Data, 0, weight.Data, 0, y.Data, 0, positions, kc, cout, false);
            if (bias != null) AddRowBroadcast(y.Data, positions, cout, bias.Data);
            Record(OpKind.Conv2D, y, x, weight, bias, s0: col, i0: kernel);
            return y;
        }

        [MethodImpl(Gemm.Hot)]
        private static void Im2Col(float[] x, int n, int h, int w, int c, int k, float[] col)
        {
            int p = k / 2, kc = k * k * c;
            for (int b = 0; b < n; b++)
            {
                for (int yy = 0; yy < h; yy++)
                {
                    for (int xx = 0; xx < w; xx++)
                    {
                        int row = ((b * h + yy) * w + xx) * kc;
                        for (int ky = 0; ky < k; ky++)
                        {
                            int sy = yy + ky - p;
                            for (int kx = 0; kx < k; kx++)
                            {
                                int sx = xx + kx - p;
                                int dst = row + (ky * k + kx) * c;
                                if (sy < 0 || sy >= h || sx < 0 || sx >= w) Array.Clear(col, dst, c);
                                else Array.Copy(x, ((b * h + sy) * w + sx) * c, col, dst, c);
                            }
                        }
                    }
                }
            }
        }

        private void Conv2DBackward(ref OpRecord r)
        {
            Tensor x = r.A, weight = r.B, bias = r.C, y = r.Out, col = r.S0;
            int k = r.I0;
            int n = x.Dim(0), h = x.Dim(1), w = x.Dim(2), c = x.Dim(3);
            int kc = k * k * c, cout = weight.Dim(1), positions = n * h * w;
            if (HasGrad(weight)) Gemm.MatMulTransA(col.Data, 0, y.Grad, 0, weight.Grad, 0, kc, positions, cout, true);
            if (HasGrad(bias)) SumRowsInto(y.Grad, positions, cout, bias.Grad);
            if (!HasGrad(x)) return;
            float[] dcol = BackwardScratch(positions * kc);
            Gemm.MatMulTransB(y.Grad, 0, weight.Data, 0, dcol, 0, positions, cout, kc, false);
            int p = k / 2;
            float[] dx = x.Grad;
            for (int b = 0; b < n; b++)
            {
                for (int yy = 0; yy < h; yy++)
                {
                    for (int xx = 0; xx < w; xx++)
                    {
                        int row = ((b * h + yy) * w + xx) * kc;
                        for (int ky = 0; ky < k; ky++)
                        {
                            int sy = yy + ky - p;
                            if (sy < 0 || sy >= h) continue;
                            for (int kx = 0; kx < k; kx++)
                            {
                                int sx = xx + kx - p;
                                if (sx < 0 || sx >= w) continue;
                                AddInto(dx, ((b * h + sy) * w + sx) * c, dcol, row + (ky * k + kx) * c, c);
                            }
                        }
                    }
                }
            }
        }

        // ================= Global Pooling =================

        /// <summary>
        /// 位置方向のプーリング：x[N, ..., C] → [N, 2C]（前半が平均、後半が最大）。KataGo の Global Pooling に使う。
        /// </summary>
        [MethodImpl(Gemm.Hot)]
        public Tensor GlobalPool(Tensor x)
        {
            int n = x.Dim(0), c = x.Cols;
            int positions = x.Length / (n * c);
            var y = New(n, 2 * c);
            int[] arg = RentInts(n * c);
            float[] xd = x.Data, yd = y.Data;
            float inv = 1f / positions;
            for (int b = 0; b < n; b++)
            {
                int yo = b * 2 * c;
                int xo = b * positions * c;
                for (int j = 0; j < c; j++)
                {
                    yd[yo + j] = 0f;
                    yd[yo + c + j] = float.NegativeInfinity;
                }
                for (int p = 0; p < positions; p++)
                {
                    int o = xo + p * c;
                    for (int j = 0; j < c; j++)
                    {
                        float v = xd[o + j];
                        yd[yo + j] += v;
                        if (v > yd[yo + c + j])
                        {
                            yd[yo + c + j] = v;
                            arg[b * c + j] = p;
                        }
                    }
                }
                for (int j = 0; j < c; j++) yd[yo + j] *= inv;
            }
            Record(OpKind.GlobalPool, y, x, ints: arg, i0: positions);
            return y;
        }

        private void GlobalPoolBackward(ref OpRecord r)
        {
            Tensor x = r.A, y = r.Out;
            if (!HasGrad(x)) return;
            int n = x.Dim(0), c = x.Cols, positions = r.I0;
            float inv = 1f / positions;
            float[] dx = x.Grad, dy = y.Grad;
            int[] arg = r.Ints;
            for (int b = 0; b < n; b++)
            {
                int yo = b * 2 * c, xo = b * positions * c;
                for (int p = 0; p < positions; p++)
                {
                    int o = xo + p * c;
                    for (int j = 0; j < c; j++) dx[o + j] += dy[yo + j] * inv;
                }
                for (int j = 0; j < c; j++) dx[xo + arg[b * c + j] * c + j] += dy[yo + c + j];
            }
        }

        /// <summary>x[N, ..., C] の各位置に、サンプルごとのバイアス b[N, C] を足す（Global Pooling Bias）。</summary>
        [MethodImpl(Gemm.Hot)]
        public Tensor AddPerSample(Tensor x, Tensor bias)
        {
            int n = x.Dim(0), c = x.Cols;
            if (bias.Length != n * c) throw new ArgumentException("AddPerSample: bias must be [" + n + ", " + c + "], got " + bias.ShapeString());
            int positions = x.Length / (n * c);
            var y = NewLike(x);
            Array.Copy(x.Data, y.Data, x.Length);
            for (int b = 0; b < n; b++)
            {
                for (int p = 0; p < positions; p++) AddInto(y.Data, (b * positions + p) * c, bias.Data, b * c, c);
            }
            Record(OpKind.AddPerSample, y, x, bias, i0: positions);
            return y;
        }

        private void AddPerSampleBackward(ref OpRecord r)
        {
            Tensor x = r.A, bias = r.B, y = r.Out;
            int n = x.Dim(0), c = x.Cols, positions = r.I0;
            if (HasGrad(x)) AddInto(x.Grad, 0, y.Grad, 0, x.Length);
            if (!HasGrad(bias)) return;
            for (int b = 0; b < n; b++)
            {
                for (int p = 0; p < positions; p++) AddInto(bias.Grad, b * c, y.Grad, (b * positions + p) * c, c);
            }
        }
    }
}
