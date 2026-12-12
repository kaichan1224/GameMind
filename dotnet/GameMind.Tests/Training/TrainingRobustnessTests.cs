using System;
using System.Collections.Generic;
using System.Threading;
using GameMind.Neural;
using GameMind.Samples.TestGames;
using GameMind.Samples.Training;
using GameMind.Training;
using Xunit;

namespace GameMind.Tests.Training
{
    /// <summary>コード点検（M3・L6・L7）で直した学習まわりの不具合の回帰テスト。</summary>
    public class TrainingRobustnessTests
    {
        // ---------------- M3：打ち切った対局の価値教師 ----------------

        private static PlayedGame<TicTacToeState>[] PlayTruncated(TruncatedGameTarget target)
        {
            var game = new TicTacToeGame();
            var net = Network.Create(game.CreateNetworkConfig(), 3);
            var model = PlayerModel<TicTacToeState, int>.FromNetwork("n", net, game, game.CreateSearchConfig(), 4);
            // 3 手では三目並べは終わらないので、すべての対局が打ち切りになる
            var sp = new SelfPlayConfig { FullSimulations = 8, FastSimulations = 4, FullSearchProbability = 1f, UseGumbel = false, Threads = 2, MaxMoves = 3, TruncatedGames = target };
            var runner = new GameRunner<TicTacToeState, int>(game, new[] { model }, sp);
            var jobs = new List<GameJob>();
            for (int g = 0; g < 4; g++) jobs.Add(new GameJob { Id = g, Seed = (ulong)(10 + g), SeatModels = new[] { 0, 0 }, RecordSeats = new[] { true, true } });
            return runner.Play(jobs);
        }

        [Fact]
        public void TruncatedGamesCanUseSearchValueOrBeDropped()
        {
            foreach (var g in PlayTruncated(TruncatedGameTarget.Returns))
            {
                Assert.True(g.Truncated);
                Assert.NotEmpty(g.Samples);
                foreach (var s in g.Samples) Assert.Equal(new[] { 0f, 0f }, s.Z); // 三目並べの非終局の GetReturns は 0
            }
            foreach (var g in PlayTruncated(TruncatedGameTarget.SearchValue))
            {
                Assert.NotEmpty(g.Samples);
                foreach (var s in g.Samples) Assert.Equal(s.Q, s.Z);
            }
            foreach (var g in PlayTruncated(TruncatedGameTarget.Drop)) Assert.Empty(g.Samples);
        }

        [Fact]
        public void TruncatedGamesSettingRoundTripsThroughJson()
        {
            var c = new SelfPlayConfig { TruncatedGames = TruncatedGameTarget.SearchValue };
            Assert.Equal(TruncatedGameTarget.SearchValue, SelfPlayConfig.FromJson(c.ToJson()).TruncatedGames);
            var bad = c.ToJson();
            bad.Set("truncatedGames", "Sometimes");
            Assert.Throws<FormatException>(() => SelfPlayConfig.FromJson(bad));
        }

        // ---------------- L6：リプレイバッファの大きさ ----------------

        [Fact]
        public void ReplayBufferRejectsSizesThatOverflowSampleOffsets()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new ReplayBuffer(10_000_000, 1000, 10, 2));
        }

        // ---------------- L7：バッチ非対応のモデルを混ぜたまとめ推論 ----------------

        private sealed class CountingBatch : IBatchEvaluator<int, int>
        {
            public int Evaluated;
            public int MaxBatchSize => 8;
            public void Evaluate(int state, EvaluationContext<int> context, IRng rng) => Evaluated++;
            public void EvaluateBatch(int[] states, EvaluationContext<int>[] contexts, int count, IRng rng) => Evaluated += count;
        }

        [Fact]
        public void SuspendedWorkerDoesNotStallBatchedEvaluation()
        {
            var batch = new CountingBatch();
            var scheduler = new LockstepScheduler<int, int>(new IBatchEvaluator<int, int>[] { batch }, 2);
            var client = scheduler.CreateClient(1, 0);
            var suspended = new ManualResetEventSlim();
            var done = new ManualResetEventSlim();
            bool finishedWhileSuspended = false;
            scheduler.Run(2, (w, j) =>
            {
                if (w == 0)
                {
                    // バッチ非対応の評価器で長く考えている、という想定
                    scheduler.Suspend(0);
                    suspended.Set();
                    finishedWhileSuspended = done.Wait(TimeSpan.FromSeconds(10));
                    scheduler.Resume(0);
                }
                else
                {
                    suspended.Wait();
                    var ctx = new EvaluationContext<int>(1);
                    for (int i = 0; i < 3; i++) client.Evaluate(i, ctx, null);
                    done.Set();
                }
            });
            // 以前は worker 0 の提出を待ち続け、worker 1 の推論が進まなかった
            Assert.True(finishedWhileSuspended);
            Assert.Equal(3, batch.Evaluated);
        }
    }
}
