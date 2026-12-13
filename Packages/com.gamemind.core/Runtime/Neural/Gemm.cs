using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace GameMind.Neural
{
    /// <summary>
    /// 行列積（GEMM）。すべて行優先で、C[M,N] = A[M,K] · B[K,N] の形を基本にする。
    /// <list type="bullet">
    /// <item>SIMD：<see cref="Vector{T}"/> で N 方向を並列化し、4 行 × 4 ベクトル（ARM64、SIMD レジスタ 32 本）または
    /// 4 行 × 2 ベクトル（x64、16 本）のレジスタブロックで計算する。N がベクトル幅の倍数なら Span&lt;Vector&lt;float&gt;&gt; で
    /// 境界検査の少ない経路を使う。1 行（バッチ 1 の推論）は 4 ベクトル幅のパネルで計算する。</item>
    /// <item>キャッシュ：K を <see cref="KBlock"/> ごとに分割し、B のパネルを L1 に載せたまま行を走査する。</item>
    /// <item>重みの事前転置：Linear の重みは [入力, 出力] で持つので、順伝播は転置なしでこの形になる。</item>
    /// <item>並列：積和の回数が <see cref="ParallelThreshold"/> 以上なら行（行が少なければ列）を Parallel.For で分ける。</item>
    /// <item>SIMD 非対応の環境、または <see cref="ScalarScope"/> の中ではスカラー経路を使う（結果の一致をテストで確認している）。</item>
    /// </list>
    /// 並列経路は Parallel.For の内部で少量の割り当てがある。割り当てゼロが必要な推論は閾値未満に収まる。
    /// </summary>
    public static partial class Gemm
    {
        /// <summary>K 方向のブロックの大きさ。</summary>
        public const int KBlock = 256;

        [ThreadStatic] private static int scalarDepth;
        [ThreadStatic] private static float[] scratchA;
        [ThreadStatic] private static float[] scratchB;

        private static int maxDegree = Environment.ProcessorCount;

        /// <summary>並列に使う最大スレッド数。1 なら並列化しない（自己対戦を複数スレッドで回すときなど）。</summary>
        public static int MaxDegreeOfParallelism
        {
            get => maxDegree;
            set => maxDegree = value < 1 ? 1 : value;
        }

        /// <summary>この積和回数（M×K×N）以上の行列積を並列化する。</summary>
        public static long ParallelThreshold { get; set; } = 1L << 20;

        /// <summary>
        /// 大きな行列積を肩代わりする計算装置（GPU など）。null なら CPU だけで計算する（既定）。
        /// 積和の回数が <see cref="AcceleratorThreshold"/> 以上の行列積だけを渡し、装置が断ったら（false を返したら）CPU で計算する。
        /// ランタイムは装置の実装を持たない。.NET 専用の追加パッケージ（dotnet/GameMind.Gpu）が設定する。
        /// </summary>
        public static IGemmAccelerator Accelerator { get; set; }

        /// <summary>
        /// この積和回数（M×K×N）以上の行列積を <see cref="Accelerator"/> に渡す。転送の手間があるので、小さい行列積
        /// （自己対戦の推論など）は CPU の方が速い。既定は 2^27（約 1.3 億）。Apple M2 の計測では 7,500 万（15×15 の畳み込み、
        /// バッチ 16）でも CPU の方が速く、学習のミニバッチ（バッチ 128 で約 6 億）から GPU が速くなった。
        /// </summary>
        public static long AcceleratorThreshold { get; set; } = 1L << 27;

        /// <summary>この環境で SIMD が使えるか。</summary>
        public static bool IsSimdAvailable => Vector.IsHardwareAccelerated;

        /// <summary>現在のスレッドで SIMD 経路を使うか。</summary>
        public static bool UseSimd => scalarDepth == 0 && Vector.IsHardwareAccelerated;

        /// <summary>
        /// 現在のスレッドだけ、スコープの間スカラー経路を強制する（SIMD との一致テスト・比較用）。
        /// <code>using (Gemm.ScalarScope()) { ... }</code>
        /// </summary>
        public static ScalarScopeToken ScalarScope()
        {
            scalarDepth++;
            return new ScalarScopeToken(true);
        }

        /// <summary><see cref="ScalarScope"/> の戻り値。Dispose で元に戻す。</summary>
        public readonly struct ScalarScopeToken : IDisposable
        {
            private readonly bool active;

            internal ScalarScopeToken(bool active) { this.active = active; }

            public void Dispose()
            {
                if (active && scalarDepth > 0) scalarDepth--;
            }
        }

        /// <summary>C[M,N] = (accumulate ? C : 0) + A[M,K] · B[K,N]。各配列は offset から行優先で詰めて置く。</summary>
        public static void MatMul(float[] a, int aOffset, float[] b, int bOffset, float[] c, int cOffset, int m, int k, int n, bool accumulate)
            => MatMulCore(a, aOffset, b, bOffset, c, cOffset, m, k, n, accumulate, true);

        private static void MatMulCore(float[] a, int aOffset, float[] b, int bOffset, float[] c, int cOffset, int m, int k, int n, bool accumulate, bool allowAccelerator)
        {
            if (m == 0 || n == 0) return;
            CheckRange(a, aOffset, (long)m * k, nameof(a));
            CheckRange(b, bOffset, (long)k * n, nameof(b));
            CheckRange(c, cOffset, (long)m * n, nameof(c));
            if (k == 0)
            {
                if (!accumulate) Array.Clear(c, cOffset, m * n);
                return;
            }

            long work = (long)m * k * n;
            if (allowAccelerator && TryAccelerate(a, aOffset, false, b, bOffset, false, c, cOffset, m, k, n, accumulate, work)) return;

            bool simd = UseSimd;
            int threads = maxDegree;
            if (threads > 1 && work >= ParallelThreshold)
            {
                RunParallel(a, aOffset, b, bOffset, c, cOffset, m, k, n, accumulate, simd, threads);
                return;
            }
            Run(a, aOffset, b, bOffset, c, cOffset, m, k, n, accumulate, simd, 0, m, 0, n);
        }

        /// <summary>C[M,N] = (accumulate ? C : 0) + A[M,K] · Bᵀ。B は [N,K] で置く。</summary>
        public static void MatMulTransB(float[] a, int aOffset, float[] b, int bOffset, float[] c, int cOffset, int m, int k, int n, bool accumulate)
        {
            if (m == 0 || n == 0) return;
            CheckRange(b, bOffset, (long)k * n, nameof(b));
            if (k > 0)
            {
                CheckRange(a, aOffset, (long)m * k, nameof(a));
                CheckRange(c, cOffset, (long)m * n, nameof(c));
                if (TryAccelerate(a, aOffset, false, b, bOffset, true, c, cOffset, m, k, n, accumulate, (long)m * k * n)) return;
            }
            float[] bt = Scratch(ref scratchB, k * n);
            Transpose(b, bOffset, n, k, bt, 0);
            MatMulCore(a, aOffset, bt, 0, c, cOffset, m, k, n, accumulate, false);
        }

        /// <summary>C[M,N] = (accumulate ? C : 0) + Aᵀ · B[K,N]。A は [K,M] で置く。</summary>
        public static void MatMulTransA(float[] a, int aOffset, float[] b, int bOffset, float[] c, int cOffset, int m, int k, int n, bool accumulate)
        {
            if (m == 0 || n == 0) return;
            CheckRange(a, aOffset, (long)k * m, nameof(a));
            if (k > 0)
            {
                CheckRange(b, bOffset, (long)k * n, nameof(b));
                CheckRange(c, cOffset, (long)m * n, nameof(c));
                if (TryAccelerate(a, aOffset, true, b, bOffset, false, c, cOffset, m, k, n, accumulate, (long)m * k * n)) return;
            }
            float[] at = Scratch(ref scratchA, k * m);
            Transpose(a, aOffset, k, m, at, 0);
            MatMulCore(at, 0, b, bOffset, c, cOffset, m, k, n, accumulate, false);
        }

        /// <summary>src[rows,cols] を dst[cols,rows] に転置する（32×32 のブロック単位）。</summary>
        public static void Transpose(float[] src, int srcOffset, int rows, int cols, float[] dst, int dstOffset)
        {
            const int T = 32;
            for (int i0 = 0; i0 < rows; i0 += T)
            {
                int i1 = Math.Min(rows, i0 + T);
                for (int j0 = 0; j0 < cols; j0 += T)
                {
                    int j1 = Math.Min(cols, j0 + T);
                    for (int i = i0; i < i1; i++)
                    {
                        int s = srcOffset + i * cols;
                        for (int j = j0; j < j1; j++) dst[dstOffset + j * rows + i] = src[s + j];
                    }
                }
            }
        }

        private static bool TryAccelerate(float[] a, int aOffset, bool transA, float[] b, int bOffset, bool transB, float[] c, int cOffset,
            int m, int k, int n, bool accumulate, long work)
        {
            var accel = Accelerator;
            if (accel == null || work < AcceleratorThreshold || scalarDepth > 0) return false;
            return accel.TryMatMul(a, aOffset, transA, b, bOffset, transB, c, cOffset, m, k, n, accumulate);
        }

        private static float[] Scratch(ref float[] buffer, int size)
        {
            if (buffer == null || buffer.Length < size) buffer = new float[Math.Max(size, 1024)];
            return buffer;
        }

        private static void CheckRange(float[] array, int offset, long length, string name)
        {
            if (array == null) throw new ArgumentNullException(name);
            if (offset < 0 || offset + length > array.Length) throw new ArgumentOutOfRangeException(name, "matrix does not fit in the array");
        }

        private static void RunParallel(float[] a, int aOff, float[] b, int bOff, float[] c, int cOff, int m, int k, int n, bool acc, bool simd, int threads)
        {
            int v = simd ? Vector<float>.Count : 1;
            if (m >= 8 * threads || m >= 64)
            {
                // 行で分ける（4 行単位にそろえてレジスタブロックを崩さない）
                int chunks = Math.Min(threads * 2, (m + 3) / 4);
                int rowsPer = ((m + chunks - 1) / chunks + 3) & ~3;
                chunks = (m + rowsPer - 1) / rowsPer;
                Parallel.For(0, chunks, new ParallelOptions { MaxDegreeOfParallelism = threads }, ci =>
                {
                    int r0 = ci * rowsPer;
                    int r1 = Math.Min(m, r0 + rowsPer);
                    Run(a, aOff, b, bOff, c, cOff, m, k, n, acc, simd, r0, r1, 0, n);
                });
            }
            else
            {
                // 行が少ないときは列で分ける（4 ベクトル幅単位）
                int unit = 4 * v;
                int units = (n + unit - 1) / unit;
                int chunks = Math.Min(threads, units);
                if (chunks <= 1)
                {
                    Run(a, aOff, b, bOff, c, cOff, m, k, n, acc, simd, 0, m, 0, n);
                    return;
                }
                int unitsPer = (units + chunks - 1) / chunks;
                Parallel.For(0, chunks, new ParallelOptions { MaxDegreeOfParallelism = threads }, ci =>
                {
                    int c0 = ci * unitsPer * unit;
                    int c1 = Math.Min(n, c0 + unitsPer * unit);
                    if (c0 < c1) Run(a, aOff, b, bOff, c, cOff, m, k, n, acc, simd, 0, m, c0, c1);
                });
            }
        }

        private static void Run(float[] a, int aOff, float[] b, int bOff, float[] c, int cOff, int m, int k, int n, bool acc,
            bool simd, int r0, int r1, int c0, int c1)
        {
            if (!acc)
            {
                for (int i = r0; i < r1; i++) Array.Clear(c, cOff + i * n + c0, c1 - c0);
            }
            if (simd) RunSimd(a, aOff, b, bOff, c, cOff, k, n, r0, r1, c0, c1);
            else RunScalar(a, aOff, b, bOff, c, cOff, k, n, r0, r1, c0, c1);
        }

        // ---------------- スカラー経路 ----------------

        [MethodImpl(Hot)]
        private static void RunScalar(float[] a, int aOff, float[] b, int bOff, float[] c, int cOff, int k, int n, int r0, int r1, int c0, int c1)
        {
            int w = c1 - c0;
            for (int k0 = 0; k0 < k; k0 += KBlock)
            {
                int k1 = Math.Min(k, k0 + KBlock);
                for (int i = r0; i < r1; i++)
                {
                    Span<float> crow = new Span<float>(c, cOff + i * n + c0, w);
                    int ai = aOff + i * k;
                    for (int kk = k0; kk < k1; kk++)
                    {
                        float av = a[ai + kk];
                        if (av == 0f) continue;
                        ReadOnlySpan<float> brow = new ReadOnlySpan<float>(b, bOff + kk * n + c0, w);
                        for (int j = 0; j < crow.Length; j++) crow[j] += av * brow[j];
                    }
                }
            }
        }

        // ---------------- SIMD 経路 ----------------

        [MethodImpl(Hot)]
        private static void RunSimd(float[] a, int aOff, float[] b, int bOff, float[] c, int cOff, int k, int n, int r0, int r1, int c0, int c1)
        {
            if (n % Vector<float>.Count == 0)
            {
                RunAligned(a, aOff, b, bOff, c, cOff, k, n, r0, r1, c0, c1);
                return;
            }
            int rows4End = r0 + ((r1 - r0) & ~3);
            if (rows4End > r0)
            {
                for (int k0 = 0; k0 < k; k0 += KBlock)
                {
                    int k1 = Math.Min(k, k0 + KBlock);
                    Block4Rows(a, aOff, b, bOff, c, cOff, k, n, r0, rows4End, c0, c1, k0, k1);
                }
            }
            for (int i = rows4End; i < r1; i++) Row1(a, aOff + i * k, b, bOff, c, cOff + i * n, k, n, c0, c1);
        }

        /// <summary>4 行 × 2 ベクトルのマイクロカーネルで [r0,r1) × [c0,c1) を K ブロック [k0,k1) 分だけ累積する。</summary>
        [MethodImpl(Hot)]
        private static void Block4Rows(float[] a, int aOff, float[] b, int bOff, float[] c, int cOff, int k, int n,
            int r0, int r1, int c0, int c1, int k0, int k1)
        {
            int V = Vector<float>.Count;
            int j = c0;
            for (; j + 2 * V <= c1; j += 2 * V)
            {
                for (int i = r0; i < r1; i += 4)
                {
                    int ci0 = cOff + i * n + j, ci1 = ci0 + n, ci2 = ci1 + n, ci3 = ci2 + n;
                    var s00 = new Vector<float>(c, ci0); var s01 = new Vector<float>(c, ci0 + V);
                    var s10 = new Vector<float>(c, ci1); var s11 = new Vector<float>(c, ci1 + V);
                    var s20 = new Vector<float>(c, ci2); var s21 = new Vector<float>(c, ci2 + V);
                    var s30 = new Vector<float>(c, ci3); var s31 = new Vector<float>(c, ci3 + V);
                    int a0 = aOff + i * k, a1 = a0 + k, a2 = a1 + k, a3 = a2 + k;
                    int bi = bOff + k0 * n + j;
                    for (int kk = k0; kk < k1; kk++, bi += n)
                    {
                        var b0 = new Vector<float>(b, bi);
                        var b1 = new Vector<float>(b, bi + V);
                        var x = new Vector<float>(a[a0 + kk]);
                        s00 += x * b0; s01 += x * b1;
                        x = new Vector<float>(a[a1 + kk]);
                        s10 += x * b0; s11 += x * b1;
                        x = new Vector<float>(a[a2 + kk]);
                        s20 += x * b0; s21 += x * b1;
                        x = new Vector<float>(a[a3 + kk]);
                        s30 += x * b0; s31 += x * b1;
                    }
                    s00.CopyTo(c, ci0); s01.CopyTo(c, ci0 + V);
                    s10.CopyTo(c, ci1); s11.CopyTo(c, ci1 + V);
                    s20.CopyTo(c, ci2); s21.CopyTo(c, ci2 + V);
                    s30.CopyTo(c, ci3); s31.CopyTo(c, ci3 + V);
                }
            }
            for (; j + V <= c1; j += V)
            {
                for (int i = r0; i < r1; i += 4)
                {
                    int ci0 = cOff + i * n + j, ci1 = ci0 + n, ci2 = ci1 + n, ci3 = ci2 + n;
                    var s0 = new Vector<float>(c, ci0);
                    var s1 = new Vector<float>(c, ci1);
                    var s2 = new Vector<float>(c, ci2);
                    var s3 = new Vector<float>(c, ci3);
                    int a0 = aOff + i * k, a1 = a0 + k, a2 = a1 + k, a3 = a2 + k;
                    int bi = bOff + k0 * n + j;
                    for (int kk = k0; kk < k1; kk++, bi += n)
                    {
                        var bv = new Vector<float>(b, bi);
                        s0 += new Vector<float>(a[a0 + kk]) * bv;
                        s1 += new Vector<float>(a[a1 + kk]) * bv;
                        s2 += new Vector<float>(a[a2 + kk]) * bv;
                        s3 += new Vector<float>(a[a3 + kk]) * bv;
                    }
                    s0.CopyTo(c, ci0); s1.CopyTo(c, ci1); s2.CopyTo(c, ci2); s3.CopyTo(c, ci3);
                }
            }
            if (j < c1)
            {
                for (int i = r0; i < r1; i++)
                {
                    int ai = aOff + i * k;
                    int ci = cOff + i * n;
                    for (int kk = k0; kk < k1; kk++)
                    {
                        float av = a[ai + kk];
                        int bi = bOff + kk * n;
                        for (int jj = j; jj < c1; jj++) c[ci + jj] += av * b[bi + jj];
                    }
                }
            }
        }

        /// <summary>1 行の行列ベクトル積。4 ベクトル幅のパネルごとに K を 2 段展開し、8 本の累積で FMA の待ちを隠す。</summary>
        [MethodImpl(Hot)]
        private static void Row1(float[] a, int ai, float[] b, int bOff, float[] c, int ci, int k, int n, int c0, int c1)
        {
            int V = Vector<float>.Count;
            int j = c0;
            for (; j + 4 * V <= c1; j += 4 * V)
            {
                var s0 = new Vector<float>(c, ci + j); var s1 = new Vector<float>(c, ci + j + V);
                var s2 = new Vector<float>(c, ci + j + 2 * V); var s3 = new Vector<float>(c, ci + j + 3 * V);
                var t0 = Vector<float>.Zero; var t1 = Vector<float>.Zero; var t2 = Vector<float>.Zero; var t3 = Vector<float>.Zero;
                int bi = bOff + j;
                int kk = 0;
                for (; kk + 1 < k; kk += 2, bi += 2 * n)
                {
                    var x = new Vector<float>(a[ai + kk]);
                    s0 += x * new Vector<float>(b, bi);
                    s1 += x * new Vector<float>(b, bi + V);
                    s2 += x * new Vector<float>(b, bi + 2 * V);
                    s3 += x * new Vector<float>(b, bi + 3 * V);
                    var y = new Vector<float>(a[ai + kk + 1]);
                    int bj = bi + n;
                    t0 += y * new Vector<float>(b, bj);
                    t1 += y * new Vector<float>(b, bj + V);
                    t2 += y * new Vector<float>(b, bj + 2 * V);
                    t3 += y * new Vector<float>(b, bj + 3 * V);
                }
                if (kk < k)
                {
                    var x = new Vector<float>(a[ai + kk]);
                    s0 += x * new Vector<float>(b, bi);
                    s1 += x * new Vector<float>(b, bi + V);
                    s2 += x * new Vector<float>(b, bi + 2 * V);
                    s3 += x * new Vector<float>(b, bi + 3 * V);
                }
                (s0 + t0).CopyTo(c, ci + j);
                (s1 + t1).CopyTo(c, ci + j + V);
                (s2 + t2).CopyTo(c, ci + j + 2 * V);
                (s3 + t3).CopyTo(c, ci + j + 3 * V);
            }
            for (; j + V <= c1; j += V)
            {
                var s = new Vector<float>(c, ci + j);
                var t = Vector<float>.Zero;
                int bi = bOff + j;
                int kk = 0;
                for (; kk + 1 < k; kk += 2, bi += 2 * n)
                {
                    s += new Vector<float>(a[ai + kk]) * new Vector<float>(b, bi);
                    t += new Vector<float>(a[ai + kk + 1]) * new Vector<float>(b, bi + n);
                }
                if (kk < k) s += new Vector<float>(a[ai + kk]) * new Vector<float>(b, bi);
                (s + t).CopyTo(c, ci + j);
            }
            if (j < c1)
            {
                for (int kk = 0; kk < k; kk++)
                {
                    float av = a[ai + kk];
                    int bi = bOff + kk * n;
                    for (int jj = j; jj < c1; jj++) c[ci + jj] += av * b[bi + jj];
                }
            }
        }
    }
}
