using System;
using System.Runtime.CompilerServices;
using System.Numerics;

namespace GameMind.Neural
{
    public sealed partial class Tape
    {
        private Tensor NewLike(Tensor x, int lastDim)
        {
            switch (x.Rank)
            {
                case 1: return New(lastDim);
                case 2: return New(x.Dim(0), lastDim);
                case 3: return New(x.Dim(0), x.Dim(1), lastDim);
                default: return New(x.Dim(0), x.Dim(1), x.Dim(2), lastDim);
            }
        }

        private Tensor NewLike(Tensor x) => NewLike(x, x.Cols);

        // ================= Linear =================

        /// <summary>
        /// 全結合：y = x · W + b。x は [..., In]、W は [In, Out]（事前転置済みの形）、b は [Out] か null。出力は [..., Out]。
        /// </summary>
        public Tensor Linear(Tensor x, Tensor weight, Tensor bias)
        {
            int inDim = weight.Dim(0), outDim = weight.Dim(1);
            if (x.Cols != inDim) throw new ArgumentException("Linear: input " + x.ShapeString() + " does not match weight " + weight.ShapeString());
            if (bias != null && bias.Length != outDim) throw new ArgumentException("Linear: bias length " + bias.Length + " != " + outDim);
            var y = NewLike(x, outDim);
            int rows = x.Rows;
            Gemm.MatMul(x.Data, 0, weight.Data, 0, y.Data, 0, rows, inDim, outDim, false);
            if (bias != null) AddRowBroadcast(y.Data, rows, outDim, bias.Data);
            Record(OpKind.Linear, y, x, weight, bias);
            return y;
        }

        private void LinearBackward(ref OpRecord r)
        {
            Tensor x = r.A, w = r.B, b = r.C, y = r.Out;
            int inDim = w.Dim(0), outDim = w.Dim(1), rows = x.Rows;
            if (HasGrad(x)) Gemm.MatMulTransB(y.Grad, 0, w.Data, 0, x.Grad, 0, rows, outDim, inDim, true);
            if (HasGrad(w)) Gemm.MatMulTransA(x.Data, 0, y.Grad, 0, w.Grad, 0, inDim, rows, outDim, true);
            if (HasGrad(b)) SumRowsInto(y.Grad, rows, outDim, b.Grad);
        }

        /// <summary>data[rows, cols] の各行に bias[cols] を足す。</summary>
        internal static void AddRowBroadcast(float[] data, int rows, int cols, float[] bias)
        {
            int V = Vector<float>.Count;
            bool simd = Gemm.UseSimd;
            for (int i = 0; i < rows; i++)
            {
                int o = i * cols;
                int j = 0;
                if (simd)
                {
                    for (; j + V <= cols; j += V) (new Vector<float>(data, o + j) + new Vector<float>(bias, j)).CopyTo(data, o + j);
                }
                for (; j < cols; j++) data[o + j] += bias[j];
            }
        }

        /// <summary>g[rows, cols] の列ごとの和を dst[cols] に足す。</summary>
        internal static void SumRowsInto(float[] g, int rows, int cols, float[] dst)
        {
            for (int i = 0; i < rows; i++)
            {
                int o = i * cols;
                for (int j = 0; j < cols; j++) dst[j] += g[o + j];
            }
        }

        internal static void AddInto(float[] dst, int dOff, float[] src, int sOff, int n)
        {
            int j = 0;
            if (Gemm.UseSimd)
            {
                int V = Vector<float>.Count;
                for (; j + V <= n; j += V) (new Vector<float>(dst, dOff + j) + new Vector<float>(src, sOff + j)).CopyTo(dst, dOff + j);
            }
            for (; j < n; j++) dst[dOff + j] += src[sOff + j];
        }

        // ================= 加算・スケール =================

        /// <summary>要素ごとの和 a + b（同じ要素数）。出力は a の形。</summary>
        public Tensor Add(Tensor a, Tensor b)
        {
            CheckSameLength(a, b, "Add");
            var y = NewLike(a);
            int n = a.Length;
            Array.Copy(a.Data, y.Data, n);
            AddInto(y.Data, 0, b.Data, 0, n);
            Record(OpKind.Add, y, a, b);
            return y;
        }

        private void AddBackward(ref OpRecord r)
        {
            int n = r.Out.Length;
            if (HasGrad(r.A)) AddInto(r.A.Grad, 0, r.Out.Grad, 0, n);
            if (HasGrad(r.B)) AddInto(r.B.Grad, 0, r.Out.Grad, 0, n);
        }

        /// <summary>a + w·b（同じ要素数）。損失の重み付き和などに使う。</summary>
        public Tensor AddScaled(Tensor a, Tensor b, float weight)
        {
            CheckSameLength(a, b, "AddScaled");
            var y = NewLike(a);
            for (int i = 0; i < a.Length; i++) y.Data[i] = a.Data[i] + weight * b.Data[i];
            Record(OpKind.AddScaled, y, a, b, f0: weight);
            return y;
        }

        private void AddScaledBackward(ref OpRecord r)
        {
            int n = r.Out.Length;
            float[] g = r.Out.Grad;
            if (HasGrad(r.A)) AddInto(r.A.Grad, 0, g, 0, n);
            if (HasGrad(r.B)) for (int i = 0; i < n; i++) r.B.Grad[i] += r.F0 * g[i];
        }

        /// <summary>w·a。</summary>
        public Tensor Scale(Tensor a, float weight)
        {
            var y = NewLike(a);
            for (int i = 0; i < a.Length; i++) y.Data[i] = weight * a.Data[i];
            Record(OpKind.Scale, y, a, f0: weight);
            return y;
        }

        private void ScaleBackward(ref OpRecord r)
        {
            if (!HasGrad(r.A)) return;
            float[] g = r.Out.Grad;
            for (int i = 0; i < r.Out.Length; i++) r.A.Grad[i] += r.F0 * g[i];
        }

        /// <summary>x[..., F] の各行に b[F] を足す（位置埋め込みなど）。b の長さは x の行の長さ（最後の次元）の約数ではなく、ちょうど一致すること。</summary>
        public Tensor AddBias(Tensor x, Tensor bias)
        {
            int cols = bias.Length;
            if (x.Length % cols != 0) throw new ArgumentException("AddBias: " + x.ShapeString() + " is not a multiple of bias length " + cols);
            var y = NewLike(x);
            Array.Copy(x.Data, y.Data, x.Length);
            AddRowBroadcast(y.Data, x.Length / cols, cols, bias.Data);
            Record(OpKind.AddBias, y, x, bias);
            return y;
        }

        private void AddBiasBackward(ref OpRecord r)
        {
            int n = r.Out.Length, cols = r.B.Length;
            if (HasGrad(r.A)) AddInto(r.A.Grad, 0, r.Out.Grad, 0, n);
            if (HasGrad(r.B)) SumRowsInto(r.Out.Grad, n / cols, cols, r.B.Grad);
        }

        // ================= 活性化 =================

        private const float GeluC = 0.7978845608f; // sqrt(2/pi)
        private const float GeluA = 0.044715f;

        /// <summary>GELU（tanh 近似。tanh は <see cref="FastMath.Tanh(float)"/> で計算し、SIMD で並列化する）。</summary>
        [MethodImpl(Gemm.Hot)]
        public Tensor Gelu(Tensor x)
        {
            var y = NewLike(x);
            float[] xd = x.Data, yd = y.Data;
            int n = x.Length, i = 0;
            if (Gemm.UseSimd)
            {
                int V = Vector<float>.Count;
                var c = new Vector<float>(GeluC);
                var a = new Vector<float>(GeluA);
                var half = new Vector<float>(0.5f);
                for (; i + V <= n; i += V)
                {
                    var v = new Vector<float>(xd, i);
                    var t = FastMath.Tanh(c * (v + a * v * v * v));
                    (half * v * (Vector<float>.One + t)).CopyTo(yd, i);
                }
            }
            for (; i < n; i++)
            {
                float v = xd[i];
                yd[i] = 0.5f * v * (1f + FastMath.Tanh(GeluC * (v + GeluA * v * v * v)));
            }
            Record(OpKind.Gelu, y, x);
            return y;
        }

        private void GeluBackward(ref OpRecord r)
        {
            if (!HasGrad(r.A)) return;
            float[] xd = r.A.Data, g = r.Out.Grad, dx = r.A.Grad;
            for (int i = 0; i < r.A.Length; i++)
            {
                float v = xd[i];
                float t = FastMath.Tanh(GeluC * (v + GeluA * v * v * v));
                float d = 0.5f * (1f + t) + 0.5f * v * (1f - t * t) * GeluC * (1f + 3f * GeluA * v * v);
                dx[i] += g[i] * d;
            }
        }

        /// <summary>ReLU。</summary>
        public Tensor Relu(Tensor x)
        {
            var y = NewLike(x);
            float[] xd = x.Data, yd = y.Data;
            for (int i = 0; i < x.Length; i++) yd[i] = xd[i] > 0f ? xd[i] : 0f;
            Record(OpKind.Relu, y, x);
            return y;
        }

        private void ReluBackward(ref OpRecord r)
        {
            if (!HasGrad(r.A)) return;
            float[] xd = r.A.Data, g = r.Out.Grad, dx = r.A.Grad;
            for (int i = 0; i < r.A.Length; i++) if (xd[i] > 0f) dx[i] += g[i];
        }

        /// <summary>tanh。</summary>
        public Tensor Tanh(Tensor x)
        {
            var y = NewLike(x);
            for (int i = 0; i < x.Length; i++) y.Data[i] = MathF.Tanh(x.Data[i]);
            Record(OpKind.Tanh, y, x);
            return y;
        }

        private void TanhBackward(ref OpRecord r)
        {
            if (!HasGrad(r.A)) return;
            float[] yd = r.Out.Data, g = r.Out.Grad, dx = r.A.Grad;
            for (int i = 0; i < r.A.Length; i++) dx[i] += g[i] * (1f - yd[i] * yd[i]);
        }

        /// <summary>SwiGLU のゲート：silu(gate) ⊙ up（同じ形）。シグモイドは <see cref="FastMath.Sigmoid"/>。</summary>
        [MethodImpl(Gemm.Hot)]
        public Tensor SiluMul(Tensor gate, Tensor up)
        {
            CheckSameLength(gate, up, "SiluMul");
            var y = NewLike(gate);
            float[] a = gate.Data, b = up.Data, yd = y.Data;
            int n = gate.Length, i = 0;
            if (Gemm.UseSimd)
            {
                int V = Vector<float>.Count;
                var half = new Vector<float>(0.5f);
                for (; i + V <= n; i += V)
                {
                    var v = new Vector<float>(a, i);
                    var s = half + half * FastMath.Tanh(half * v);
                    (v * s * new Vector<float>(b, i)).CopyTo(yd, i);
                }
            }
            for (; i < n; i++)
            {
                float v = a[i];
                float s = FastMath.Sigmoid(v);
                yd[i] = v * s * b[i];
            }
            Record(OpKind.SiluMul, y, gate, up);
            return y;
        }

        private void SiluMulBackward(ref OpRecord r)
        {
            float[] a = r.A.Data, b = r.B.Data, g = r.Out.Grad;
            bool ga = HasGrad(r.A), gb = HasGrad(r.B);
            for (int i = 0; i < r.A.Length; i++)
            {
                float v = a[i];
                float s = FastMath.Sigmoid(v);
                if (ga) r.A.Grad[i] += g[i] * b[i] * (s + v * s * (1f - s));
                if (gb) r.B.Grad[i] += g[i] * v * s;
            }
        }
    }
}
