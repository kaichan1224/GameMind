using System;
using System.Collections.Generic;
using System.IO;
using GameMind.Neural;
using GameMind.Samples.TestGames;
using GameMind.Samples.Training;
using GameMind.Training;
using Xunit;
using Xunit.Abstractions;

namespace GameMind.Tests.Training
{
    public class SelfPlayTests
    {
        private readonly ITestOutputHelper output;

        public SelfPlayTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        internal static PipelineConfig SmallConfig(ulong seed, int threads = 4, bool gumbel = false)
        {
            return new PipelineConfig
            {
                Seed = seed,
                GamesPerIteration = 48,
                ReplayCapacity = 4000,
                MinReplaySamples = 64,
                SampleReuse = 6,
                SelfPlay = new SelfPlayConfig
                {
                    FullSimulations = 64,
                    FastSimulations = 12,
                    FullSearchProbability = 1f,
                    UseGumbel = gumbel,
                    GumbelSampledActions = 9,
                    Threads = threads,
                },
                Trainer = new TrainerConfig { BatchSize = 64, LearningRate = 3e-3f, MinLearningRate = 1e-3f, WarmupSteps = 20, EmaDecay = 0.9f, ValueQWeight = 0.25f },
            };
        }

        /// <summary>ネットの方策の最大の手が最善手に入っている局面の割合（全局面 4,520）。</summary>
        internal static double OptimalMoveRate(Network net, bool all = true)
        {
            var positions = all ? TicTacToeOracle.AllPositions() : TicTacToeOracle.PositionsWithOneOptimalSide();
            var enc = new TicTacToeEncoder();
            var ev = new NeuralEvaluator<TicTacToeState, int>(net, enc, new IdentityActionSpace(9), 1);
            var ctx = new EvaluationContext<int>(2);
            var rules = new TicTacToeRules();
            var rng = new Xoshiro256(1);
            int ok = 0;
            foreach (var s in positions)
            {
                ctx.Reset();
                var legal = ctx.AddActivePlayer(s.Turn);
                rules.GetLegalActions(s, s.Turn, legal);
                ctx.PrepareSlot(0);
                ev.Evaluate(s, ctx, rng);
                var pri = ctx.Priors(0);
                int best = 0;
                for (int i = 1; i < legal.Count; i++) if (pri[i] > pri[best]) best = i;
                if (TicTacToeOracle.BestMoves(s).Contains(legal[best])) ok++;
            }
            return (double)ok / positions.Count;
        }

        /// <summary>
        /// PUCT（Dirichlet・Forced Playouts・Policy Target Pruning・温度）の自己対戦で、方策が最善手に収束する。
        /// </summary>
        [Fact]
        public void TicTacToeSelfPlayConvergesToOptimalMoves()
        {
            var game = new TicTacToeGame();
            var pipeline = new AlphaZeroPipeline<TicTacToeState, int>(game, SmallConfig(7)) { Log = output.WriteLine };
            double before = OptimalMoveRate(pipeline.PlayNetwork);
            pipeline.Run(30);
            double after = OptimalMoveRate(pipeline.PlayNetwork);
            double relevant = OptimalMoveRate(pipeline.PlayNetwork, false);
            output.WriteLine($"optimal-move rate (all 4,520 positions): {before:P1} -> {after:P1}");
            output.WriteLine($"optimal-move rate (positions where one side plays optimally): {relevant:P1}");
            Assert.True(after >= 0.95, $"optimal-move rate {after:P1} (before {before:P1})");
            Assert.True(relevant >= 0.95, $"optimal-move rate on relevant positions {relevant:P1}");
        }

        /// <summary>
        /// Gumbel（改善方策を教師に）の自己対戦でも最善手の割合が大きく上がる（PUCT より局面の多様性が低く、収束は遅い）。
        /// </summary>
        [Fact]
        public void TicTacToeGumbelSelfPlayImproves()
        {
            var game = new TicTacToeGame();
            var cfg = SmallConfig(11, gumbel: true);
            cfg.SelfPlay.FullSimulations = 16;
            var pipeline = new AlphaZeroPipeline<TicTacToeState, int>(game, cfg) { Log = output.WriteLine };
            double before = OptimalMoveRate(pipeline.PlayNetwork);
            pipeline.Run(30);
            double after = OptimalMoveRate(pipeline.PlayNetwork);
            output.WriteLine($"optimal-move rate: {before:P1} -> {after:P1}");
            Assert.True(after >= 0.85, $"optimal-move rate {after:P1} (before {before:P1})");
        }
    }
}
