using System;
using GameMind.Neural;
using GameMind.Samples.TestGames;
using Xunit;

namespace GameMind.Tests.Neural
{
    public class NeuralEvaluatorTests
    {
        private static EvaluationContext<int> Prepare(TicTacToeRules rules, TicTacToeState s)
        {
            var ctx = new EvaluationContext<int>(2);
            ctx.Reset();
            var legal = ctx.AddActivePlayer(s.Turn);
            rules.GetLegalActions(s, s.Turn, legal);
            ctx.PrepareSlot(0);
            return ctx;
        }

        [Fact]
        public void PriorsCoverLegalMovesAndValuesAreZeroSum()
        {
            var rules = new TicTacToeRules();
            var net = Network.Create(NetworkConfig.ResMlp(EncoderShape.Vector(18), 9, 2, 16, 1), 4);
            var eval = new NeuralEvaluator<TicTacToeState, int>(net, new TicTacToeVectorEncoder(), new CellActionSpace());
            var s = TicTacToeState.Parse("X.O..X...");
            var ctx = Prepare(rules, s);
            eval.Evaluate(s, ctx, new Xoshiro256(1));
            Assert.True(ctx.PriorsWritten);
            var priors = ctx.Priors(0);
            Assert.Equal(6, priors.Length);
            float sum = 0f;
            foreach (var p in priors)
            {
                Assert.True(p > 0f);
                sum += p;
            }
            Assert.Equal(1f, sum, 5);
            Assert.Equal(0f, ctx.Values[0] + ctx.Values[1], 6);
            Assert.InRange(ctx.Values[0], -1f, 1f);

            // 優先度は対応するロジットのソフトマックスと一致する
            var x = new Tensor(1, 18);
            new TicTacToeVectorEncoder().Encode(s, s.Turn, x.AsSpan());
            var o = net.CreateOutput();
            net.Forward(new Tape(false), x, null, o);
            var legal = ctx.LegalActions(0);
            float max = float.NegativeInfinity, z = 0f;
            for (int i = 0; i < legal.Count; i++) max = Math.Max(max, o.Policy.Data[legal[i]]);
            for (int i = 0; i < legal.Count; i++) z += MathF.Exp(o.Policy.Data[legal[i]] - max);
            for (int i = 0; i < legal.Count; i++) Assert.Equal(MathF.Exp(o.Policy.Data[legal[i]] - max) / z, priors[i], 5);
            // 価値：視点（手番 = 後手 1）の W − L
            float a = o.Value.Data[0], b = o.Value.Data[1], c = o.Value.Data[2];
            float m = Math.Max(a, Math.Max(b, c));
            float v = (MathF.Exp(a - m) - MathF.Exp(c - m)) / (MathF.Exp(a - m) + MathF.Exp(b - m) + MathF.Exp(c - m));
            Assert.Equal(1, s.Turn);
            Assert.Equal(v, ctx.Values[1], 5);
        }

        [Fact]
        public void SeatRelativeValuesAreRotatedToAbsoluteSeats()
        {
            // 3 人：k 番目の出力 = 視点から k 席後ろ
            var config = NetworkConfig.ResMlp(EncoderShape.Vector(18), 9, 3, 8, 1);
            var net = Network.Create(config, 2);
            // 価値の出力バイアスを席ごとに違う値にして、回転を見分ける
            var bias = net.FindParameter("value.out.bias");
            var w = net.FindParameter("value.out.weight");
            Array.Clear(w.Value.Data, 0, w.Length);
            bias.Value.Data[0] = 0.1f;
            bias.Value.Data[1] = 0.2f;
            bias.Value.Data[2] = 0.3f;
            var enc = new FixedPerspectiveEncoder();
            var eval = new NeuralEvaluator<int, int>(net, enc, new CellActionSpace());
            var ctx = new EvaluationContext<int>(3);
            ctx.Reset();
            ctx.AddActivePlayer(2).Add(0);
            ctx.PrepareSlot(0);
            eval.Evaluate(0, ctx, new Xoshiro256(1));
            Assert.Equal(MathF.Tanh(0.1f), ctx.Values[2], 5); // 自分
            Assert.Equal(MathF.Tanh(0.2f), ctx.Values[0], 5); // 1 席後ろ
            Assert.Equal(MathF.Tanh(0.3f), ctx.Values[1], 5); // 2 席後ろ
        }

        private sealed class FixedPerspectiveEncoder : IStateEncoder<int>
        {
            public EncoderShape Shape => EncoderShape.Vector(18);

            public int Encode(int state, int perspective, Span<float> destination)
            {
                destination[perspective] = 1f;
                return 1;
            }
        }

        [Fact]
        public void BatchEvaluationMatchesSingleAndAllocatesNothing()
        {
            var rules = new TicTacToeRules();
            var config = NetworkConfig.Transformer(new TicTacToeTokenEncoder().Shape, 9, 2, 16, 2, 2);
            var net = Network.Create(config, 6);
            var single = new NeuralEvaluator<TicTacToeState, int>(net, new TicTacToeTokenEncoder(), new CellActionSpace());
            var batch = new NeuralEvaluator<TicTacToeState, int>(net, new TicTacToeTokenEncoder(), new CellActionSpace(), maxBatchSize: 3);
            var states = TrainingTests.RandomPositions(7, 12).ToArray();
            var ctxs = new EvaluationContext<int>[states.Length];
            for (int i = 0; i < states.Length; i++) ctxs[i] = Prepare(rules, states[i]);
            var rng = new Xoshiro256(1);
            batch.EvaluateBatch(states, ctxs, states.Length, rng); // 3 + 3 + 1 に分けて推論
            for (int i = 0; i < states.Length; i++)
            {
                var c = Prepare(rules, states[i]);
                single.Evaluate(states[i], c, rng);
                for (int j = 0; j < c.Priors(0).Length; j++) Assert.Equal(c.Priors(0)[j], ctxs[i].Priors(0)[j], 5);
                Assert.Equal(c.Values[0], ctxs[i].Values[0], 5);
            }

            // 定常状態の割り当てゼロ
            for (int i = 0; i < states.Length; i++) ctxs[i] = Prepare(rules, states[i]);
            batch.EvaluateBatch(states, ctxs, states.Length, rng);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int r = 0; r < 20; r++)
            {
                batch.EvaluateBatch(states, ctxs, states.Length, rng);
                single.Evaluate(states[0], ctxs[0], rng);
            }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        [Fact]
        public void MismatchedEncoderOrActionSpaceIsRejected()
        {
            var net = Network.Create(NetworkConfig.ResMlp(EncoderShape.Vector(18), 9, 2, 8, 1), 1);
            Assert.Throws<ArgumentException>(() => new NeuralEvaluator<TicTacToeState, int>(net, new TicTacToeSpatialEncoder(), new CellActionSpace()));
            var net10 = Network.Create(NetworkConfig.ResMlp(EncoderShape.Vector(18), 10, 2, 8, 1), 1);
            Assert.Throws<ArgumentException>(() => new NeuralEvaluator<TicTacToeState, int>(net10, new TicTacToeVectorEncoder(), new CellActionSpace()));
        }

        [Fact]
        public void TrainedNetworkFindsWinningMove()
        {
            // 「勝てる手」を教師にした小さな学習で、評価器の事前確率が勝ち手に集中する
            var rules = new TicTacToeRules();
            var enc = new TicTacToeVectorEncoder();
            var config = NetworkConfig.ResMlp(enc.Shape, 9, 2, 32, 2);
            var net = Network.Create(config, 8);
            var positions = new[] { "XX.OO....", "X..X.O.O.", ".O.XX.O..", "XOX.O.X.." };
            int n = positions.Length;
            var x = new Tensor(n, 18);
            var targets = new TrainingTargets(0) { Policy = new Tensor(n, 9), Value = new Tensor(n, 3) };
            int[] winning = { 2, 6, 5, 7 };
            for (int i = 0; i < n; i++)
            {
                var s = TicTacToeState.Parse(positions[i]);
                enc.Encode(s, s.Turn, new Span<float>(x.Data, i * 18, 18));
                targets.Policy.Data[i * 9 + winning[i]] = 1f;
                targets.Value.Data[i * 3] = 1f;
            }
            var opt = new AdamW(net.Parameters, 1e-2f);
            var tape = new Tape(true);
            var o = net.CreateOutput();
            for (int step = 0; step < 150; step++)
            {
                tape.Reset();
                net.Forward(tape, x, null, o);
                tape.Backward(Losses.Compute(tape, config, o, targets));
                opt.Step();
                opt.ZeroGrad();
            }
            var eval = new NeuralEvaluator<TicTacToeState, int>(net, enc, new CellActionSpace());
            for (int i = 0; i < n; i++)
            {
                var s = TicTacToeState.Parse(positions[i]);
                var ctx = Prepare(rules, s);
                eval.Evaluate(s, ctx, new Xoshiro256(1));
                var legal = ctx.LegalActions(0);
                int best = 0;
                for (int j = 1; j < legal.Count; j++) if (ctx.Priors(0)[j] > ctx.Priors(0)[best]) best = j;
                Assert.Equal(winning[i], legal[best]);
                Assert.True(ctx.Values[s.Turn] > 0.5f);
            }
        }

        [Fact]
        public void BatchingQueueGroupsRequestsFromThreads()
        {
            // 決定的な検証：4 スレッド × 各 10 件、まとめる件数 4、待ち時間は事実上無限。
            // 各スレッドは自分の要求が終わるまで次を出せないので、どのバッチもちょうど各スレッド 1 件ずつの 4 件になり、
            // 推論はちょうど 10 回。結果は 1 件ずつの評価と一致し、取りこぼしもない（取りこぼせばスレッドが戻らない）。
            var rules = new TicTacToeRules();
            var net = Network.Create(NetworkConfig.ResMlp(EncoderShape.Vector(18), 9, 2, 16, 1), 4);
            var reference = new NeuralEvaluator<TicTacToeState, int>(net, new TicTacToeVectorEncoder(), new CellActionSpace());
            var inner = new NeuralEvaluator<TicTacToeState, int>(net, new TicTacToeVectorEncoder(), new CellActionSpace(), maxBatchSize: 4);
            const int workers = 4, perWorker = 10;
            var queue = new BatchingEvaluator<TicTacToeState, int>(inner, workers, maxWaitMilliseconds: 60_000);
            var states = TrainingTests.RandomPositions(workers * perWorker, 3).ToArray();
            var results = new float[states.Length];
            var threads = new System.Threading.Thread[workers];
            for (int t = 0; t < workers; t++)
            {
                int w = t;
                threads[t] = new System.Threading.Thread(() =>
                {
                    var rng = new Xoshiro256((ulong)w);
                    for (int i = w; i < states.Length; i += workers)
                    {
                        var ctx = Prepare(rules, states[i]);
                        queue.Evaluate(states[i], ctx, rng);
                        results[i] = ctx.Values[0];
                    }
                });
                threads[t].IsBackground = true;
                threads[t].Start();
            }
            foreach (var th in threads) Assert.True(th.Join(30_000), "a worker did not finish (lost request)");
            for (int i = 0; i < states.Length; i++)
            {
                var ctx = Prepare(rules, states[i]);
                reference.Evaluate(states[i], ctx, new Xoshiro256(1));
                Assert.Equal(ctx.Values[0], results[i], 5);
            }
            Assert.Equal(perWorker, queue.BatchCount);
        }

        [Fact]
        public void BatchingQueueFlushesOnTimeout()
        {
            var rules = new TicTacToeRules();
            var net = Network.Create(NetworkConfig.ResMlp(EncoderShape.Vector(18), 9, 2, 8, 1), 4);
            var inner = new NeuralEvaluator<TicTacToeState, int>(net, new TicTacToeVectorEncoder(), new CellActionSpace(), maxBatchSize: 8);
            var queue = new BatchingEvaluator<TicTacToeState, int>(inner, 8, maxWaitMilliseconds: 1);
            var s = TicTacToeState.Parse("X........");
            var ctx = Prepare(rules, s);
            queue.Evaluate(s, ctx, new Xoshiro256(1)); // 1 件だけでも時間切れで推論される
            Assert.True(ctx.PriorsWritten);
            Assert.Equal(1, queue.BatchCount);
        }
    }
}
