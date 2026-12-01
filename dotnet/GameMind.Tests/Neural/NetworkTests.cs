using System;
using System.Collections.Generic;
using GameMind.Neural;
using Xunit;

namespace GameMind.Tests.Neural
{
    public class NetworkTests
    {
        internal static NetworkConfig SmallConfig(NetworkKind kind, int players = 2)
        {
            NetworkConfig c;
            switch (kind)
            {
                case NetworkKind.ResMlp:
                    c = NetworkConfig.ResMlp(EncoderShape.Vector(6), 5, players, width: 8, blocks: 2);
                    break;
                case NetworkKind.ResNet:
                    c = NetworkConfig.ResNet(EncoderShape.Spatial(2, 3, 4), 5, players, channels: 4, blocks: 2);
                    c.GlobalPoolingInterval = 1; // 両方のブロックで Global Pooling Bias
                    break;
                default:
                    c = NetworkConfig.Transformer(EncoderShape.Tokens(6, 3, 2, 2), 5, players, dim: 8, blocks: 2, heads: 2);
                    break;
            }
            c.ValueHidden = 6;
            c.AuxHeads.Add(new AuxHeadConfig("opp_policy", 5, AuxTargetKind.Categorical, 0.5f));
            c.AuxHeads.Add(new AuxHeadConfig("hidden", 3, AuxTargetKind.Binary, 0.3f));
            c.AuxHeads.Add(new AuxHeadConfig("score", 2, AuxTargetKind.Regression, 0.2f));
            return c;
        }

        internal static Tensor RandomInput(Network net, int batch, IRng rng, bool requiresGrad = false)
        {
            var x = new Tensor(batch, net.InputSize, requiresGrad);
            for (int i = 0; i < x.Length; i++) x.Data[i] = rng.NextGaussian();
            return x;
        }

        internal static TrainingTargets RandomTargets(NetworkConfig c, int batch, IRng rng)
        {
            var t = new TrainingTargets(c.AuxHeads.Count);
            t.Policy = new Tensor(batch, c.PolicySize);
            t.PolicyMask = new Tensor(batch, c.PolicySize);
            for (int b = 0; b < batch; b++)
            {
                float s = 0f;
                for (int a = 0; a < c.PolicySize; a++)
                {
                    bool legal = (a + b) % 3 != 0;
                    t.PolicyMask.Data[b * c.PolicySize + a] = legal ? 1f : 0f;
                    float v = legal ? rng.NextFloat() + 0.05f : 0f;
                    t.Policy.Data[b * c.PolicySize + a] = v;
                    s += v;
                }
                for (int a = 0; a < c.PolicySize; a++) t.Policy.Data[b * c.PolicySize + a] /= s;
            }
            t.Value = new Tensor(batch, c.ValueSize);
            for (int b = 0; b < batch; b++)
            {
                if (c.ValueHead == ValueHeadKind.Wdl) t.Value.Data[b * 3 + rng.NextInt(3)] = 1f;
                else for (int k = 0; k < c.ValueSize; k++) t.Value.Data[b * c.ValueSize + k] = rng.NextFloat() * 2f - 1f;
            }
            for (int i = 0; i < c.AuxHeads.Count; i++)
            {
                var h = c.AuxHeads[i];
                var a = new Tensor(batch, h.Size);
                for (int b = 0; b < batch; b++)
                {
                    if (h.Kind == AuxTargetKind.Categorical) a.Data[b * h.Size + rng.NextInt(h.Size)] = 1f;
                    else for (int k = 0; k < h.Size; k++) a.Data[b * h.Size + k] = h.Kind == AuxTargetKind.Binary ? rng.NextInt(2) : rng.NextGaussian();
                }
                t.Aux[i] = a;
            }
            return t;
        }

        private static void PerturbNorms(Network net, IRng rng)
        {
            // 初期値（gamma = 1, beta = 0, 埋め込みが小さい）のままだと一部の勾配の経路が自明になるので崩す
            foreach (var p in net.Parameters)
            {
                if (p.Kind == ParameterKind.Weight) continue;
                for (int i = 0; i < p.Length; i++) p.Value.Data[i] += 0.3f * rng.NextGaussian();
            }
        }

        [Theory]
        [InlineData(NetworkKind.ResMlp, 2)]
        [InlineData(NetworkKind.ResNet, 2)]
        [InlineData(NetworkKind.Transformer, 2)]
        [InlineData(NetworkKind.ResMlp, 3)]
        [InlineData(NetworkKind.Transformer, 4)]
        public void WholeNetworkGradientMatchesNumeric(NetworkKind kind, int players)
        {
            var rng = new Xoshiro256(100 + (ulong)kind);
            var config = SmallConfig(kind, players);
            var net = Network.Create(config, 7);
            PerturbNorms(net, rng);
            int batch = 3;
            var x = RandomInput(net, batch, rng, requiresGrad: true);
            var counts = new[] { 6, 2, 0 };
            var targets = RandomTargets(config, batch, rng);
            var output = net.CreateOutput();
            var wrt = new List<Tensor> { x };
            foreach (var p in net.Parameters) wrt.Add(p.Value);
            GradCheck.Check(tape =>
            {
                net.Forward(tape, x, kind == NetworkKind.Transformer ? counts : null, output);
                return Losses.Compute(tape, config, output, targets);
            }, wrt.ToArray(), maxPerTensor: 6);
        }

        [Fact]
        public void DistillationLossGradient()
        {
            var rng = new Xoshiro256(5);
            var config = SmallConfig(NetworkKind.ResMlp);
            var student = Network.Create(config, 1);
            var teacher = Network.Create(config, 2);
            var x = RandomInput(student, 3, rng);
            var mask = RandomTargets(config, 3, rng).PolicyMask;
            var tout = teacher.CreateOutput();
            var ttape = new Tape(false);
            teacher.Forward(ttape, x, null, tout);
            var sout = student.CreateOutput();
            var wrt = new List<Tensor>();
            foreach (var p in student.Parameters) wrt.Add(p.Value);
            GradCheck.Check(tape =>
            {
                student.Forward(tape, x, null, sout);
                return Losses.Distillation(tape, config, sout, tout, mask, temperature: 2f);
            }, wrt.ToArray(), maxPerTensor: 4);
        }

        [Fact]
        public void InferenceModeRecordsNothingAndAllocatesNoGradients()
        {
            var rng = new Xoshiro256(1);
            foreach (NetworkKind kind in new[] { NetworkKind.ResMlp, NetworkKind.ResNet, NetworkKind.Transformer })
            {
                var net = Network.Create(SmallConfig(kind), 3);
                var tape = new Tape(recording: false);
                var output = net.CreateOutput();
                net.Forward(tape, RandomInput(net, 2, rng), null, output);
                Assert.Equal(0, tape.RecordCount);
                Assert.Null(output.Policy.Grad);
                Assert.Null(output.Value.Grad);
                foreach (var p in net.Parameters) Assert.Null(p.Value.Grad);
                Assert.Throws<InvalidOperationException>(() => tape.Backward(output.Value));
            }
        }

        [Fact]
        public void TrainingModeRecordsOps()
        {
            var rng = new Xoshiro256(1);
            var net = Network.Create(SmallConfig(NetworkKind.ResMlp), 3);
            var tape = new Tape(recording: true);
            var output = net.CreateOutput();
            net.Forward(tape, RandomInput(net, 2, rng), null, output);
            Assert.True(tape.RecordCount > 10);
            tape.Reset();
            Assert.Equal(0, tape.RecordCount);
        }

        [Fact]
        public void InferenceSharedAcrossThreadsMatchesSingleThread()
        {
            var rng = new Xoshiro256(2);
            var net = Network.Create(SmallConfig(NetworkKind.Transformer), 4);
            var x = RandomInput(net, 4, rng);
            var counts = new[] { 6, 5, 1, 3 };
            var refOut = net.CreateOutput();
            net.Forward(new Tape(false), x, counts, refOut);
            var expected = (float[])refOut.Policy.Data.Clone();
            var failures = 0;
            System.Threading.Tasks.Parallel.For(0, 8, i =>
            {
                var tape = new Tape(false);
                var o = net.CreateOutput();
                for (int r = 0; r < 50; r++)
                {
                    tape.Reset();
                    net.Forward(tape, x, counts, o);
                    for (int j = 0; j < o.Policy.Length; j++)
                        if (o.Policy.Data[j] != expected[j]) System.Threading.Interlocked.Increment(ref failures);
                }
            });
            Assert.Equal(0, failures);
        }

        [Theory]
        [InlineData(NetworkKind.ResMlp)]
        [InlineData(NetworkKind.ResNet)]
        [InlineData(NetworkKind.Transformer)]
        public void InferenceAllocatesNothingAfterWarmup(NetworkKind kind)
        {
            var rng = new Xoshiro256(3);
            var net = Network.Create(SmallConfig(kind), 5);
            var x = RandomInput(net, 2, rng);
            var counts = new[] { 4, 6 };
            var tape = new Tape(false);
            var output = net.CreateOutput();
            for (int i = 0; i < 3; i++)
            {
                tape.Reset();
                net.Forward(tape, x, counts, output);
            }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                tape.Reset();
                net.Forward(tape, x, counts, output);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0, allocated);
        }

        [Fact]
        public void TrainingStepAllocatesNothingAfterWarmup()
        {
            var rng = new Xoshiro256(4);
            var config = SmallConfig(NetworkKind.Transformer);
            var net = Network.Create(config, 5);
            var x = RandomInput(net, 3, rng);
            var counts = new[] { 6, 2, 4 };
            var targets = RandomTargets(config, 3, rng);
            var tape = new Tape(true);
            var output = net.CreateOutput();
            var opt = new AdamW(net.Parameters);
            void Step()
            {
                tape.Reset();
                net.Forward(tape, x, counts, output);
                tape.Backward(Losses.Compute(tape, config, output, targets));
                GradientClipping.ClipByGlobalNorm(net.Parameters, 1f);
                opt.Step();
                opt.ZeroGrad();
            }
            for (int i = 0; i < 3; i++) Step();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 20; i++) Step();
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        [Theory]
        [InlineData(NetworkKind.ResMlp)]
        [InlineData(NetworkKind.ResNet)]
        [InlineData(NetworkKind.Transformer)]
        public void SimdAndScalarNetworksAgree(NetworkKind kind)
        {
            var rng = new Xoshiro256(6);
            var config = SmallConfig(kind);
            config.Width = kind == NetworkKind.ResNet ? 12 : 24; // 端数を含む幅
            var net = Network.Create(config, 9);
            var x = RandomInput(net, 5, rng);
            var simdOut = net.CreateOutput();
            net.Forward(new Tape(false), x, null, simdOut);
            var simd = (float[])simdOut.Policy.Data.Clone();
            var scalarOut = net.CreateOutput();
            using (Gemm.ScalarScope())
            {
                Assert.False(Gemm.UseSimd);
                net.Forward(new Tape(false), x, null, scalarOut);
            }
            Assert.True(Gemm.UseSimd || !Gemm.IsSimdAvailable);
            // 加算順序の違い（SIMD の幅・累積の分け方）による丸め差だけを許す。小数点以下の桁数で比べると、
            // 0.133850008 と 0.133849993 のように丸めの境目をまたいだ値で落ちるので、相対誤差で比べる。
            for (int i = 0; i < simdOut.Policy.Length; i++) AssertClose(simd[i], scalarOut.Policy.Data[i]);
            for (int i = 0; i < simdOut.Value.Length; i++) AssertClose(simdOut.Value.Data[i], scalarOut.Value.Data[i]);
        }

        private static void AssertClose(float expected, float actual)
        {
            float tol = 1e-5f * (1f + Math.Abs(expected));
            Assert.True(Math.Abs(expected - actual) <= tol, $"SIMD {expected:G9} vs scalar {actual:G9} (Vector<float>.Count = {System.Numerics.Vector<float>.Count})");
        }

        [Fact]
        public void ConfigJsonRoundTrip()
        {
            foreach (NetworkKind kind in new[] { NetworkKind.ResMlp, NetworkKind.ResNet, NetworkKind.Transformer })
            {
                var c = SmallConfig(kind, 3);
                var json = c.ToJson().ToString();
                var back = NetworkConfig.FromJson(JsonValue.Parse(json));
                Assert.Equal(json, back.ToJson().ToString());
                Assert.Equal(c.Input, back.Input);
                Assert.Equal(3, back.AuxHeads.Count);
            }
        }

        [Fact]
        public void ConfigValidationRejectsMismatches()
        {
            Assert.Throws<ArgumentException>(() => Network.Create(NetworkConfig.ResMlp(EncoderShape.Spatial(1, 2, 2), 4, 2)));
            Assert.Throws<ArgumentException>(() => Network.Create(new NetworkConfig { Kind = NetworkKind.ResMlp, Input = EncoderShape.Vector(4), PolicySize = 3, PlayerCount = 3, ValueHead = ValueHeadKind.Wdl }));
            Assert.Throws<ArgumentException>(() => Network.Create(NetworkConfig.Transformer(EncoderShape.Tokens(4, 2), 4, 2, dim: 10, heads: 3)));
        }
    }
}
