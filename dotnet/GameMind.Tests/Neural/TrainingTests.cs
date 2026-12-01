using System;
using System.Collections.Generic;
using GameMind.Neural;
using GameMind.Samples.TestGames;
using Xunit;

namespace GameMind.Tests.Neural
{
    public class TrainingTests
    {
        [Fact]
        public void XorIsLearned()
        {
            var config = NetworkConfig.ResMlp(EncoderShape.Vector(2), 2, 2, width: 16, blocks: 2);
            var net = Network.Create(config, 11);
            var x = new Tensor(4, 2);
            var targets = new TrainingTargets(0) { Policy = new Tensor(4, 2), Value = new Tensor(4, 3), ValueWeight = 0f };
            for (int i = 0; i < 4; i++)
            {
                int a = i & 1, b = i >> 1;
                x.Data[i * 2] = a;
                x.Data[i * 2 + 1] = b;
                targets.Policy.Data[i * 2 + (a ^ b)] = 1f;
                targets.Value.Data[i * 3 + 1] = 1f;
            }
            var opt = new AdamW(net.Parameters, 1e-2f, 0f);
            var tape = new Tape(true);
            var output = net.CreateOutput();
            float first = 0f, last = 0f;
            for (int step = 0; step < 300; step++)
            {
                tape.Reset();
                net.Forward(tape, x, null, output);
                var loss = Losses.Compute(tape, config, output, targets);
                if (step == 0) first = loss.Data[0];
                last = loss.Data[0];
                tape.Backward(loss);
                opt.Step();
                opt.ZeroGrad();
            }
            Assert.True(last < 0.02f, $"XOR loss {first} -> {last}");
            // 予測も正しい
            var infer = new Tape(false);
            net.Forward(infer, x, null, output);
            for (int i = 0; i < 4; i++)
            {
                int expected = (i & 1) ^ (i >> 1);
                int predicted = output.Policy.Data[i * 2 + 1] > output.Policy.Data[i * 2] ? 1 : 0;
                Assert.Equal(expected, predicted);
            }
        }

        internal static List<TicTacToeState> RandomPositions(int count, ulong seed)
        {
            var rules = new TicTacToeRules();
            var rng = new Xoshiro256(seed);
            var legal = new ActionBuffer<int>(9);
            var list = new List<TicTacToeState>();
            var seen = new HashSet<string>();
            var joint = new int[1];
            while (list.Count < count)
            {
                var s = new TicTacToeState();
                int depth = rng.NextInt(8);
                for (int d = 0; d < depth && !rules.IsTerminal(s); d++)
                {
                    legal.Clear();
                    rules.GetLegalActions(s, s.Turn, legal);
                    joint[0] = legal[rng.NextInt(legal.Count)];
                    rules.Step(s, new ReadOnlySpan<int>(joint), rng);
                }
                if (rules.IsTerminal(s) || !seen.Add(s.ToString())) continue;
                list.Add(s);
            }
            return list;
        }

        /// <summary>三目並べの局面 → ランダムに作った教師方策（合法手上のソフト分布）と WDL を学習し、損失が下がることを確かめる。</summary>
        private static (float first, float last) TrainTicTacToe(NetworkConfig config, IStateEncoder<TicTacToeState> encoder, Func<Network, Optimizer> makeOptimizer, int steps)
        {
            var positions = RandomPositions(24, 77);
            int n = positions.Count, size = encoder.Shape.Size;
            var rng = new Xoshiro256(5);
            var x = new Tensor(n, size);
            var counts = new int[n];
            var targets = new TrainingTargets(config.AuxHeads.Count) { Policy = new Tensor(n, 9), PolicyMask = new Tensor(n, 9), Value = new Tensor(n, 3) };
            for (int i = 0; i < n; i++)
            {
                var s = positions[i];
                counts[i] = encoder.Encode(s, s.Turn, new Span<float>(x.Data, i * size, size));
                float sum = 0f;
                for (int c = 0; c < 9; c++)
                {
                    if (s.Cells[c] != 0) continue;
                    targets.PolicyMask.Data[i * 9 + c] = 1f;
                    float v = MathF.Pow(rng.NextFloat(), 3f) + 0.01f;
                    targets.Policy.Data[i * 9 + c] = v;
                    sum += v;
                }
                for (int c = 0; c < 9; c++) targets.Policy.Data[i * 9 + c] /= sum;
                targets.Value.Data[i * 3 + rng.NextInt(3)] = 1f;
            }
            var net = Network.Create(config, 3);
            var opt = makeOptimizer(net);
            var tape = new Tape(true);
            var output = net.CreateOutput();
            float first = 0f, last = 0f;
            for (int step = 0; step < steps; step++)
            {
                opt.LearningRate = LearningRateSchedule.WarmupCosine(step, 10, steps, 3e-3f, 3e-4f);
                tape.Reset();
                net.Forward(tape, x, counts, output);
                var loss = Losses.Compute(tape, config, output, targets);
                if (step == 0) first = loss.Data[0];
                last = loss.Data[0];
                tape.Backward(loss);
                GradientClipping.ClipByGlobalNorm(net.Parameters, 5f);
                opt.Step();
                opt.ZeroGrad();
            }
            return (first, last);
        }

        [Fact]
        public void TicTacToeResMlpLossDecreases()
        {
            var (first, last) = TrainTicTacToe(NetworkConfig.ResMlp(EncoderShape.Vector(18), 9, 2, 32, 2), new TicTacToeVectorEncoder(), n => new AdamW(n.Parameters), 200);
            Assert.True(last < first * 0.5f, $"loss {first} -> {last}");
        }

        [Fact]
        public void TicTacToeResNetLossDecreases()
        {
            var (first, last) = TrainTicTacToe(NetworkConfig.ResNet(EncoderShape.Spatial(3, 3, 3), 9, 2, 16, 2), new TicTacToeSpatialEncoder(), n => new AdamW(n.Parameters), 200);
            Assert.True(last < first * 0.5f, $"loss {first} -> {last}");
        }

        [Fact]
        public void TicTacToeTransformerLossDecreases()
        {
            var (first, last) = TrainTicTacToe(NetworkConfig.Transformer(new TicTacToeTokenEncoder().Shape, 9, 2, 16, 2, 2), new TicTacToeTokenEncoder(), n => new AdamW(n.Parameters), 200);
            Assert.True(last < first * 0.5f, $"loss {first} -> {last}");
        }

        [Fact]
        public void TicTacToeMuonLossDecreases()
        {
            Muon muon = null;
            var (first, last) = TrainTicTacToe(NetworkConfig.ResMlp(EncoderShape.Vector(18), 9, 2, 32, 2), new TicTacToeVectorEncoder(),
                n => muon = new Muon(n.Parameters), 200);
            Assert.True(last < first * 0.5f, $"loss {first} -> {last}");
            // 胴体の行列は Muon、入力・出力・バイアス・正規化は AdamW
            int muonCount = 0;
            for (int i = 0; i < muon.Parameters.Count; i++)
            {
                var p = muon.Parameters[i];
                bool expected = p.Kind == ParameterKind.Weight && !p.IsBoundary;
                Assert.Equal(expected, muon.IsMuonParameter(i));
                if (expected) muonCount++;
            }
            Assert.True(muonCount >= 4);
        }

        [Fact]
        public void AuxHeadsAreTrained()
        {
            var config = NetworkConfig.ResMlp(EncoderShape.Vector(18), 9, 2, 32, 2);
            config.AuxHeads.Add(new AuxHeadConfig("opp_policy", 9, AuxTargetKind.Categorical, 1f));
            config.AuxHeads.Add(new AuxHeadConfig("hidden", 4, AuxTargetKind.Binary, 1f));
            config.AuxHeads.Add(new AuxHeadConfig("score", 1, AuxTargetKind.Regression, 1f));
            var (first, last) = TrainTicTacToe(config, new TicTacToeVectorEncoder(), n => new AdamW(n.Parameters), 150);
            Assert.True(last < first * 0.6f, $"loss {first} -> {last}");
        }

        [Fact]
        public void DistillationMovesStudentTowardTeacher()
        {
            var config = NetworkConfig.ResMlp(EncoderShape.Vector(18), 9, 2, 32, 2);
            var teacher = Network.Create(config, 1);
            var studentConfig = NetworkConfig.ResMlp(EncoderShape.Vector(18), 9, 2, 16, 1);
            var student = Network.Create(studentConfig, 2);
            // 教師の出力に差が出るよう、方策・価値ヘッドを大きくする
            foreach (var p in teacher.Parameters)
                if (p.Name.StartsWith("policy.") || p.Name.StartsWith("value.")) for (int i = 0; i < p.Length; i++) p.Value.Data[i] *= 10f;
            var positions = RandomPositions(32, 9);
            var enc = new TicTacToeVectorEncoder();
            var x = new Tensor(positions.Count, 18);
            var mask = new Tensor(positions.Count, 9);
            for (int i = 0; i < positions.Count; i++)
            {
                enc.Encode(positions[i], positions[i].Turn, new Span<float>(x.Data, i * 18, 18));
                for (int c = 0; c < 9; c++) mask.Data[i * 9 + c] = positions[i].Cells[c] == 0 ? 1f : 0f;
            }
            var tout = teacher.CreateOutput();
            teacher.Forward(new Tape(false), x, null, tout);
            var opt = new AdamW(student.Parameters, 3e-3f);
            var tape = new Tape(true);
            var sout = student.CreateOutput();
            float first = 0f, last = 0f;
            for (int step = 0; step < 200; step++)
            {
                tape.Reset();
                student.Forward(tape, x, null, sout);
                var loss = Losses.Distillation(tape, studentConfig, sout, tout, mask, 1f);
                if (step == 0) first = loss.Data[0];
                last = loss.Data[0];
                tape.Backward(loss);
                opt.Step();
                opt.ZeroGrad();
            }
            Assert.True(last < first * 0.6f, $"distillation loss {first} -> {last}");
        }

        [Fact]
        public void AdamWSkipsWeightDecayForBiasNormEmbedding()
        {
            var config = NetworkConfig.Transformer(EncoderShape.Tokens(3, 2), 4, 2, 8, 1, 2);
            var net = Network.Create(config, 1);
            var before = new float[net.Parameters.Count][];
            for (int i = 0; i < before.Length; i++) before[i] = (float[])net.Parameters[i].Value.Data.Clone();
            var opt = new AdamW(net.Parameters, 0.1f, 0.5f);
            opt.Step(); // 勾配 0 なので変化は重み減衰だけ
            for (int i = 0; i < before.Length; i++)
            {
                var p = net.Parameters[i];
                bool changed = false;
                for (int j = 0; j < p.Length; j++) if (p.Value.Data[j] != before[i][j]) changed = true;
                Assert.Equal(p.Kind == ParameterKind.Weight, changed);
            }
        }

        [Fact]
        public void ScheduleClipAndEma()
        {
            Assert.Equal(0.1f, LearningRateSchedule.WarmupCosine(0, 10, 100, 1f), 5);
            Assert.Equal(1f, LearningRateSchedule.WarmupCosine(9, 10, 100, 1f), 5);
            Assert.Equal(1f, LearningRateSchedule.WarmupCosine(10, 10, 100, 1f), 5);
            Assert.Equal(0.55f, LearningRateSchedule.WarmupCosine(55, 10, 100, 1f, 0.1f), 4);
            Assert.Equal(0.1f, LearningRateSchedule.WarmupCosine(100, 10, 100, 1f, 0.1f), 5);

            var p = new Parameter("w", ParameterKind.Weight, 2, 2);
            p.Value.EnsureGrad();
            p.Value.Grad[0] = 3f;
            p.Value.Grad[3] = 4f;
            var list = new[] { p };
            Assert.Equal(5f, GradientClipping.ClipByGlobalNorm(list, 1f), 5);
            Assert.Equal(1f, GradientClipping.GlobalNorm(list), 5);

            var config = NetworkConfig.ResMlp(EncoderShape.Vector(3), 2, 2, 4, 1);
            var net = Network.Create(config, 1);
            var ema = new ExponentialMovingAverage(net.Parameters, 0.9f);
            var target = Network.Create(config, 2);
            for (int i = 0; i < net.Parameters[0].Length; i++) net.Parameters[0].Value.Data[i] = 1f;
            for (int k = 0; k < 200; k++) ema.Update();
            ema.CopyTo(target);
            for (int i = 0; i < net.Parameters[0].Length; i++) Assert.Equal(1f, target.Parameters[0].Value.Data[i], 3);
        }
    }
}
