using System;
using GameMind;
using GameMind.Gpu;
using GameMind.Neural;
using Xunit;

namespace GameMind.Tests.Gpu
{
    /// <summary>
    /// GPU の行列積が CPU と一致するか。GPU のない環境（CI など）では何もせずに通る。
    /// Metal と CUDA は同じカーネル本体を使うので、Mac で Metal を確かめることが CUDA のカーネルの確認にもなる。
    /// </summary>
    [Collection("Gemm accelerator")]
    public class GpuGemmTests
    {
        private static IGemmAccelerator Create()
        {
            var accel = GpuDevices.TryCreate("auto", out _);
            return accel;
        }

        [Theory]
        [InlineData(1, 1, 1)]
        [InlineData(64, 16, 64)]
        [InlineData(65, 17, 63)]
        [InlineData(130, 300, 7)]
        [InlineData(3, 1000, 129)]
        [InlineData(2880, 432, 48)]
        public void MatchesCpuForAllTransposes(int m, int k, int n)
        {
            var accel = Create();
            if (accel == null) return;
            try
            {
                var rng = new Xoshiro256((ulong)(m * 1000003 + k * 101 + n));
                foreach (bool transA in new[] { false, true })
                foreach (bool transB in new[] { false, true })
                foreach (bool accumulate in new[] { false, true })
                {
                    int aOff = 3, bOff = 5, cOff = 7;
                    var a = Random(rng, aOff + m * k);
                    var b = Random(rng, bOff + k * n);
                    var c0 = Random(rng, cOff + m * n);
                    var expected = (float[])c0.Clone();
                    var actual = (float[])c0.Clone();
                    if (transA && transB)
                    {
                        // CPU にはこの組み合わせがないので、A を転置してから TransB で計算する
                        var at = new float[m * k];
                        Gemm.Transpose(a, aOff, k, m, at, 0);
                        Gemm.MatMulTransB(at, 0, b, bOff, expected, cOff, m, k, n, accumulate);
                    }
                    else if (transA) Gemm.MatMulTransA(a, aOff, b, bOff, expected, cOff, m, k, n, accumulate);
                    else if (transB) Gemm.MatMulTransB(a, aOff, b, bOff, expected, cOff, m, k, n, accumulate);
                    else Gemm.MatMul(a, aOff, b, bOff, expected, cOff, m, k, n, accumulate);

                    Assert.True(accel.TryMatMul(a, aOff, transA, b, bOff, transB, actual, cOff, m, k, n, accumulate));
                    for (int i = 0; i < cOff; i++) Assert.Equal(c0[i], actual[i]);
                    float tol = 1e-4f * (float)Math.Sqrt(k) + 1e-5f;
                    for (int i = cOff; i < actual.Length; i++)
                        Assert.True(Math.Abs(expected[i] - actual[i]) <= tol * (1 + Math.Abs(expected[i])),
                            $"m={m} k={k} n={n} tA={transA} tB={transB} acc={accumulate} i={i}: {expected[i]} vs {actual[i]}");
                }
            }
            finally
            {
                (accel as IDisposable)?.Dispose();
            }
        }

        [Fact]
        public void GemmUsesAcceleratorOnlyAboveThreshold()
        {
            var counting = new CountingAccelerator();
            var previous = Gemm.Accelerator;
            long previousThreshold = Gemm.AcceleratorThreshold;
            try
            {
                Gemm.Accelerator = counting;
                Gemm.AcceleratorThreshold = 1000;
                var a = new float[10 * 10];
                var b = new float[10 * 10];
                var c = new float[10 * 10];
                Gemm.MatMul(a, 0, b, 0, c, 0, 10, 10, 9, false); // 900 < 1000
                Assert.Equal(0, counting.Calls);
                Gemm.MatMul(a, 0, b, 0, c, 0, 10, 10, 10, false);
                Gemm.MatMulTransA(a, 0, b, 0, c, 0, 10, 10, 10, false);
                Gemm.MatMulTransB(a, 0, b, 0, c, 0, 10, 10, 10, true);
                Assert.Equal(3, counting.Calls);
                Assert.Equal("NN TN NT", counting.Kinds.Trim());
                using (Gemm.ScalarScope()) Gemm.MatMul(a, 0, b, 0, c, 0, 10, 10, 10, false);
                Assert.Equal(3, counting.Calls);
            }
            finally
            {
                Gemm.Accelerator = previous;
                Gemm.AcceleratorThreshold = previousThreshold;
            }
        }

        [Fact]
        public void UnknownDeviceNameIsAnError()
        {
            Assert.Null(GpuDevices.TryCreate("cpu", out string none));
            Assert.Null(none);
            Assert.Null(GpuDevices.TryCreate("tpu", out string error));
            Assert.Contains("tpu", error);
        }

        private static float[] Random(IRng rng, int length)
        {
            var x = new float[length];
            for (int i = 0; i < length; i++) x[i] = (float)(rng.NextDouble() * 2 - 1);
            return x;
        }

        private sealed class CountingAccelerator : IGemmAccelerator
        {
            // 並行して走るほかのテストの行列積は数えない
            private readonly int thread = Environment.CurrentManagedThreadId;
            public int Calls;
            public string Kinds = "";

            public string Name => "counting";

            public bool TryMatMul(float[] a, int aOffset, bool transA, float[] b, int bOffset, bool transB, float[] c, int cOffset, int m, int k, int n, bool accumulate)
            {
                if (Environment.CurrentManagedThreadId != thread) return false;
                Calls++;
                Kinds += (transA ? "T" : "N") + (transB ? "T" : "N") + " ";
                return false; // CPU に任せる
            }
        }
    }
}
