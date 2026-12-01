using System;
using GameMind.Neural;
using Xunit;

namespace GameMind.Tests.Neural
{
    public class GemmTests
    {
        private static float[] Random(IRng rng, int n)
        {
            var a = new float[n];
            for (int i = 0; i < n; i++) a[i] = rng.NextFloat() * 2f - 1f;
            return a;
        }

        private static double[] Naive(float[] a, float[] b, int m, int k, int n)
        {
            var c = new double[m * n];
            for (int i = 0; i < m; i++)
                for (int j = 0; j < n; j++)
                {
                    double s = 0;
                    for (int t = 0; t < k; t++) s += (double)a[i * k + t] * b[t * n + j];
                    c[i * n + j] = s;
                }
            return c;
        }

        private static void AssertClose(double[] expected, float[] actual, int offset, int count, double tol)
        {
            for (int i = 0; i < count; i++)
            {
                double e = expected[i], a = actual[offset + i];
                Assert.True(Math.Abs(e - a) <= tol * (1 + Math.Abs(e)), $"index {i}: expected {e}, got {a}");
            }
        }

        [Theory]
        [InlineData(1, 1, 1)]
        [InlineData(1, 128, 128)]
        [InlineData(1, 7, 33)]
        [InlineData(3, 5, 7)]
        [InlineData(4, 16, 8)]
        [InlineData(7, 300, 19)]
        [InlineData(17, 513, 70)]
        [InlineData(64, 64, 64)]
        [InlineData(5, 0, 6)]
        // ベクトル幅 8・16（AVX2・AVX-512）の端数と境界：4 の倍数だが 8 の倍数でない列、8 の倍数だが 16・32 の倍数でない列など
        [InlineData(5, 33, 12)]
        [InlineData(4, 64, 24)]
        [InlineData(9, 40, 40)]
        [InlineData(1, 17, 36)]
        [InlineData(3, 9, 72)]
        [InlineData(8, 257, 48)]
        [InlineData(6, 20, 100)]
        public void SimdAndScalarMatchReference(int m, int k, int n)
        {
            var rng = new Xoshiro256((ulong)(m * 1000 + k * 10 + n));
            var a = Random(rng, m * k + 3);
            var b = Random(rng, k * n + 5);
            // オフセット付きで呼び、範囲外を書かないことも確かめる
            var simd = new float[m * n + 4];
            var scalar = new float[m * n + 4];
            for (int i = 0; i < simd.Length; i++) simd[i] = scalar[i] = 42f;
            var aShift = new float[a.Length + 3];
            Array.Copy(a, 0, aShift, 3, a.Length);
            Gemm.MatMul(aShift, 3, b, 0, simd, 2, m, k, n, false);
            using (Gemm.ScalarScope()) Gemm.MatMul(aShift, 3, b, 0, scalar, 2, m, k, n, false);
            var expected = Naive(a, b, m, k, n);
            AssertClose(expected, simd, 2, m * n, 1e-5);
            AssertClose(expected, scalar, 2, m * n, 1e-5);
            for (int i = 0; i < m * n; i++) Assert.True(Math.Abs(simd[2 + i] - scalar[2 + i]) <= 1e-5f * (1f + Math.Abs(scalar[2 + i])), $"simd {simd[2 + i]} vs scalar {scalar[2 + i]}");
            Assert.Equal(42f, simd[0]);
            Assert.Equal(42f, simd[1]);
            Assert.Equal(42f, simd[m * n + 2]);
            Assert.Equal(42f, simd[m * n + 3]);
        }

        [Fact]
        public void AccumulateAddsToExisting()
        {
            var rng = new Xoshiro256(3);
            int m = 6, k = 9, n = 11;
            var a = Random(rng, m * k);
            var b = Random(rng, k * n);
            var c = Random(rng, m * n);
            var c0 = (float[])c.Clone();
            Gemm.MatMul(a, 0, b, 0, c, 0, m, k, n, true);
            var e = Naive(a, b, m, k, n);
            for (int i = 0; i < e.Length; i++) e[i] += c0[i];
            AssertClose(e, c, 0, m * n, 1e-5);
        }

        [Fact]
        public void TransposedVariantsMatchReference()
        {
            var rng = new Xoshiro256(4);
            int m = 9, k = 13, n = 10;
            var a = Random(rng, m * k);
            var b = Random(rng, k * n);
            var expected = Naive(a, b, m, k, n);
            var bt = new float[n * k];
            Gemm.Transpose(b, 0, k, n, bt, 0);
            var c = new float[m * n];
            Gemm.MatMulTransB(a, 0, bt, 0, c, 0, m, k, n, false);
            AssertClose(expected, c, 0, m * n, 1e-5);
            var at = new float[k * m];
            Gemm.Transpose(a, 0, m, k, at, 0);
            Array.Clear(c, 0, c.Length);
            Gemm.MatMulTransA(at, 0, b, 0, c, 0, m, k, n, false);
            AssertClose(expected, c, 0, m * n, 1e-5);
        }

        [Fact]
        public void ParallelPathMatchesReference()
        {
            var rng = new Xoshiro256(5);
            // 既定の閾値（1M 積和）を超える大きさ：行で分ける場合と列で分ける場合
            foreach (var (m, k, n) in new[] { (256, 96, 160), (2, 1200, 1100) })
            {
                Assert.True((long)m * k * n >= Gemm.ParallelThreshold);
                var a = Random(rng, m * k);
                var b = Random(rng, k * n);
                var par = new float[m * n];
                Gemm.MatMul(a, 0, b, 0, par, 0, m, k, n, false);
                AssertClose(Naive(a, b, m, k, n), par, 0, m * n, 1e-4);
            }
        }

        [Fact]
        public void RejectsOutOfRangeBuffers()
        {
            var a = new float[4];
            var b = new float[4];
            var c = new float[3];
            Assert.Throws<ArgumentOutOfRangeException>(() => Gemm.MatMul(a, 0, b, 0, c, 0, 2, 2, 2, false));
        }
    }
}
