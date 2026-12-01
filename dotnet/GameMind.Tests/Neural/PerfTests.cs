using System;
using System.Diagnostics;
using GameMind.Neural;
using Xunit;
using Xunit.Abstractions;

namespace GameMind.Tests.Neural
{
    /// <summary>
    /// 推論のレイテンシとスループットの計測（NFR-04）。結果は出力に書き、docs/progress/M3.md に記録する。
    /// 他のテストと並行して動くと数値がぶれるので、正確に測るときは
    /// <c>dotnet test -c Release --filter Category=Perf</c> で単独に走らせる。
    /// アサーションは CI の遅いマシンでも落ちないよう緩い上限にしている。
    /// </summary>
    [Trait("Category", "Perf")]
    [Collection(TimingCollection.Name)]
    public class PerfTests
    {
        private readonly ITestOutputHelper output;

        public PerfTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        /// <summary>1 回の推論の時間（µs）の中央値。</summary>
        private static double MedianMicros(Network net, int batch, int iterations, int[] counts)
        {
            var rng = new Xoshiro256(1);
            var x = NetworkTests.RandomInput(net, batch, rng);
            var tape = new Tape(false);
            var o = net.CreateOutput();
            for (int i = 0; i < 50; i++)
            {
                tape.Reset();
                net.Forward(tape, x, counts, o);
            }
            var times = new double[iterations];
            var sw = new Stopwatch();
            for (int i = 0; i < iterations; i++)
            {
                sw.Restart();
                tape.Reset();
                net.Forward(tape, x, counts, o);
                sw.Stop();
                times[i] = sw.Elapsed.TotalMilliseconds * 1000.0;
            }
            Array.Sort(times);
            return times[iterations / 2];
        }

        private static NetworkConfig ResMlp128x4() => NetworkConfig.ResMlp(EncoderShape.Vector(128), 128, 2, width: 128, blocks: 4);

        [Fact]
        public void ResMlp128x4LatencyNfr04()
        {
            var net = Network.Create(ResMlp128x4(), 1);
            double simd = MedianMicros(net, 1, 3000, null);
            double scalar;
            using (Gemm.ScalarScope()) scalar = MedianMicros(net, 1, 3000, null);
            output.WriteLine($"ResMLP 128x4 (in 128, policy 128, {net.ParameterCount} params) batch 1: SIMD {simd:F1} us, scalar {scalar:F1} us, Vector<float>.Count={System.Numerics.Vector<float>.Count}");
            Assert.True(simd < 500, $"batch-1 latency {simd} us");
        }

        [Fact]
        public void ResMlp128x4Throughput()
        {
            var net = Network.Create(ResMlp128x4(), 1);
            foreach (int batch in new[] { 16, 64, 256 })
            {
                double us = MedianMicros(net, batch, batch >= 256 ? 100 : 300, null);
                int old = Gemm.MaxDegreeOfParallelism;
                Gemm.MaxDegreeOfParallelism = 1;
                double single;
                try { single = MedianMicros(net, batch, batch >= 256 ? 100 : 300, null); }
                finally { Gemm.MaxDegreeOfParallelism = old; }
                output.WriteLine($"ResMLP 128x4 batch {batch}: {us:F0} us ({batch / us * 1e6:F0} pos/s, parallel), {single:F0} us ({batch / single * 1e6:F0} pos/s, 1 thread)");
            }
        }

        [Fact]
        public void ResNetAndTransformerLatency()
        {
            var resnet = Network.Create(NetworkConfig.ResNet(EncoderShape.Spatial(8, 8, 8), 65, 2, channels: 64, blocks: 6), 1);
            foreach (int batch in new[] { 1, 32 })
            {
                double us = MedianMicros(resnet, batch, batch == 1 ? 300 : 30, null);
                output.WriteLine($"ResNet 64ch x6 on 8x8 ({resnet.ParameterCount} params) batch {batch}: {us:F0} us ({batch / us * 1e6:F0} pos/s)");
            }
            var tf = Network.Create(NetworkConfig.Transformer(EncoderShape.Tokens(32, 16), 64, 2, dim: 64, blocks: 4, heads: 4), 1);
            foreach (int batch in new[] { 1, 32 })
            {
                var counts = new int[batch];
                for (int i = 0; i < batch; i++) counts[i] = 32;
                double us = MedianMicros(tf, batch, batch == 1 ? 300 : 30, counts);
                output.WriteLine($"Transformer d64 x4 heads4, 32 tokens ({tf.ParameterCount} params) batch {batch}: {us:F0} us ({batch / us * 1e6:F0} pos/s)");
            }
        }

        [Fact]
        public void GemmThroughput()
        {
            var rng = new Xoshiro256(1);
            foreach (int size in new[] { 128, 512 })
            {
                var a = new float[size * size];
                var b = new float[size * size];
                var c = new float[size * size];
                for (int i = 0; i < a.Length; i++) { a[i] = rng.NextFloat(); b[i] = rng.NextFloat(); }
                double flops = 2.0 * size * size * size;
                double Measure(int reps)
                {
                    Gemm.MatMul(a, 0, b, 0, c, 0, size, size, size, false);
                    var sw = Stopwatch.StartNew();
                    for (int r = 0; r < reps; r++) Gemm.MatMul(a, 0, b, 0, c, 0, size, size, size, false);
                    return flops * reps / sw.Elapsed.TotalSeconds / 1e9;
                }
                int reps = size == 128 ? 200 : 10;
                double par = Measure(reps);
                int old = Gemm.MaxDegreeOfParallelism;
                Gemm.MaxDegreeOfParallelism = 1;
                double one;
                try { one = Measure(reps); }
                finally { Gemm.MaxDegreeOfParallelism = old; }
                double scalar;
                Gemm.MaxDegreeOfParallelism = 1;
                try
                {
                    using (Gemm.ScalarScope()) scalar = Measure(Math.Max(1, reps / 4));
                }
                finally { Gemm.MaxDegreeOfParallelism = old; }
                output.WriteLine($"GEMM {size}^3: SIMD parallel {par:F1} GFLOPS, SIMD 1 thread {one:F1} GFLOPS, scalar 1 thread {scalar:F1} GFLOPS");
            }
        }
    }
}
