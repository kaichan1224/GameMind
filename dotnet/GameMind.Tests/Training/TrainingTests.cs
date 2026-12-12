using System;
using System.Collections.Generic;
using System.IO;
using GameMind.Neural;
using GameMind.Samples.CommandBattle;
using GameMind.Samples.Gomoku;
using GameMind.Samples.TestGames;
using GameMind.Samples.Training;
using GameMind.Training;
using Xunit;
using Xunit.Abstractions;

namespace GameMind.Tests.Training
{
    public class TrainingComponentTests
    {
        private readonly ITestOutputHelper output;

        public TrainingComponentTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        // ------------------------------------------------------------------
        // 対称性
        // ------------------------------------------------------------------

        private static TicTacToeState Transform(TicTacToeState s, int sym)
        {
            var t = new TicTacToeState { Turn = s.Turn, Outcome = s.Outcome };
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                {
                    GridSymmetry.Map(sym, r, c, 3, out int nr, out int nc);
                    t.Cells[nr * 3 + nc] = s.Cells[r * 3 + c];
                }
            return t;
        }

        [Fact]
        public void GridSymmetryMapsObservationsAndActionsConsistently()
        {
            var game = new TicTacToeGame();
            var sym = game.Symmetry;
            var enc = game.Encoder;
            var rules = game.Rules;
            var positions = TicTacToeOracle.AllPositions();
            var a = new float[18];
            var b = new float[18];
            var c = new float[18];
            var seen = new HashSet<string>();
            for (int k = 0; k < sym.Count; k++)
            {
                // 8 通りがすべて異なる変換であること
                string key = "";
                for (int i = 0; i < 9; i++) key += sym.TransformAction(k, i) + ",";
                Assert.True(seen.Add(key));
            }
            foreach (var s in positions)
            {
                for (int k = 0; k < sym.Count; k++)
                {
                    var t = Transform(s, k);
                    Array.Clear(a, 0, 18); Array.Clear(b, 0, 18); Array.Clear(c, 0, 18);
                    enc.Encode(s, s.Turn, a);
                    sym.TransformInput(k, a, b);
                    enc.Encode(t, t.Turn, c);
                    Assert.Equal(c, b);
                    // 行動の対応：s で a を指してから写す == 写してから T(a) を指す
                    for (int act = 0; act < 9; act++)
                    {
                        if (s.Cells[act] != 0) continue;
                        var s1 = s.Copy();
                        rules.Step(s1, new[] { act }, null);
                        var t1 = t.Copy();
                        rules.Step(t1, new[] { sym.TransformAction(k, act) }, null);
                        Assert.Equal(Transform(s1, k).ToString(), t1.ToString());
                        Assert.Equal(s1.Outcome, t1.Outcome);
                    }
                }
            }
        }

        [Fact]
        public void GomokuGridSymmetryMatchesTheEncoder()
        {
            var game = new GomokuGame(7);
            var rules = game.Rules;
            var rng = new Xoshiro256(3);
            var legal = new ActionBuffer<int>(64);
            var sym = game.Symmetry;
            int size = game.Encoder.Shape.Size;
            for (int trial = 0; trial < 20; trial++)
            {
                var s = game.CreateInitialState(rng);
                int moves = 1 + rng.NextInt(12);
                for (int m = 0; m < moves && !rules.IsTerminal(s); m++)
                {
                    legal.Clear();
                    rules.GetLegalActions(s, s.Turn, legal);
                    rules.Step(s, new[] { legal[rng.NextInt(legal.Count)] }, rng);
                }
                for (int k = 0; k < 8; k++)
                {
                    // 写した局面を手で作る
                    var t = GomokuState.Create(7);
                    for (int r = 0; r < 7; r++)
                        for (int c = 0; c < 7; c++)
                        {
                            int v = s[r, c];
                            if (v == 0) continue;
                            GridSymmetry.Map(k, r, c, 7, out int nr, out int nc);
                            t.PutStone(GomokuState.Index(nr, nc), v - 1);
                        }
                    t.Turn = s.Turn;
                    if (s.LastMove >= 0)
                    {
                        GridSymmetry.Map(k, s.LastMove / 15, s.LastMove % 15, 7, out int lr, out int lc);
                        t.LastMove = GomokuState.Index(lr, lc);
                    }
                    var a = new float[size];
                    var b = new float[size];
                    var c2 = new float[size];
                    game.Encoder.Encode(s, s.Turn, a);
                    sym.TransformInput(k, a, b);
                    game.Encoder.Encode(t, t.Turn, c2);
                    Assert.Equal(c2, b);
                    // 行動の番号：点 (r, c) → 写した点
                    for (int r = 0; r < 7; r++)
                        for (int c = 0; c < 7; c++)
                        {
                            GridSymmetry.Map(k, r, c, 7, out int nr, out int nc);
                            Assert.Equal(game.ActionSpace.ToIndex(GomokuState.Index(nr, nc)), sym.TransformAction(k, game.ActionSpace.ToIndex(GomokuState.Index(r, c))));
                        }
                }
            }
        }

        /// <summary>
        /// 学習のミニバッチでも対称性が正しい：1 局面で「マス a」を教えると、写したどの局面でも写したマスが最大になる。
        /// </summary>
        [Fact]
        public void TrainerSymmetryAugmentationKeepsPolicyCorrespondence()
        {
            var game = new TicTacToeGame();
            var cfg = NetworkConfig.ResMlp(game.Encoder.Shape, 9, 2, 32, 1);
            var net = Network.Create(cfg, 5);
            var buffer = new ReplayBuffer(1, 18, 9, 2);
            var s = TicTacToeState.Parse("XO......."); // X の手番。対称な変換で自分に戻らない局面
            int slot = buffer.Add();
            game.Encoder.Encode(s, s.Turn, buffer.InputSpan(slot));
            for (int i = 2; i < 9; i++) buffer.MaskSpan(slot)[i] = 1;
            buffer.PolicySpan(slot)[5] = 1f; // 非対称な手（辺の中央）を教える
            var trainer = new NetworkTrainer(net, new TrainerConfig { BatchSize = 32, LearningRate = 5e-3f, WarmupSteps = 1, EmaDecay = 0f }, game.Symmetry);
            var rng = new Xoshiro256(1);
            for (int step = 0; step < 300; step++) trainer.TrainStep(buffer, rng);
            var enc = new float[18];
            var tape = new Tape(false);
            var outp = net.CreateOutput();
            var x = new Tensor(1, 18);
            for (int k = 0; k < 8; k++)
            {
                var t = Transform(s, k);
                Array.Clear(x.Data, 0, 18);
                game.Encoder.Encode(t, t.Turn, x.Data);
                tape.Reset();
                net.Forward(tape, x, null, outp);
                int best = -1;
                for (int i = 0; i < 9; i++)
                {
                    if (t.Cells[i] != 0) continue;
                    if (best < 0 || outp.Policy.Data[i] > outp.Policy.Data[best]) best = i;
                }
                Assert.Equal(game.Symmetry.TransformAction(k, 5), best);
            }
        }

        // ------------------------------------------------------------------
        // Policy Target Pruning・温度
        // ------------------------------------------------------------------

        [Fact]
        public void PolicyTargetPruningRemovesForcedVisits()
        {
            // 最善手 0（訪問 80、Q 0.5）、1（訪問 15、事前確率 0.3、Q −0.2 で明らかに悪い → 強制分を除く）、2（訪問 1 → 0 に）
            var actions = new List<ActionStats<int>>
            {
                new ActionStats<int>(0, 80, 0.5f, 0.4f),
                new ActionStats<int>(1, 15, -0.2f, 0.3f),
                new ActionStats<int>(2, 1, -0.5f, 0.3f),
            };
            Span<float> v = stackalloc float[] { 80, 15, 1 };
            GameRunner<TicTacToeState, int>.PruneVisits(actions, v, 0, 96, 2f, 1.25f);
            Assert.Equal(80f, v[0]);
            Assert.True(v[1] < 15f && v[1] >= 15f - (float)Math.Sqrt(2 * 0.3 * 96) - 1e-3f, "pruned " + v[1]);
            Assert.Equal(0f, v[2]);
            // 最善手に近い手（Q が高い）は削られない
            var close = new List<ActionStats<int>> { new ActionStats<int>(0, 50, 0.3f, 0.5f), new ActionStats<int>(1, 45, 0.29f, 0.5f) };
            Span<float> w = stackalloc float[] { 50, 45 };
            GameRunner<TicTacToeState, int>.PruneVisits(close, w, 0, 95, 2f, 1.25f);
            Assert.True(w[1] >= 44f, "close move kept " + w[1]);
        }

        /// <summary>
        /// MCTS-Solver で勝ちが証明された手があれば、訪問回数に関係なくそれだけを教師にする（証明で探索が早く止まるため）。
        /// </summary>
        [Fact]
        public void PolicyTargetFollowsSolverProofs()
        {
            var game = new GomokuGame(9);
            var s = GomokuState.Create(9);
            // 黒の四 (4,2)〜(4,5)、白は離れた場所。黒の手番
            int[] black = { GomokuState.Index(4, 2), GomokuState.Index(4, 3), GomokuState.Index(4, 4), GomokuState.Index(4, 5) };
            int[] white = { GomokuState.Index(0, 0), GomokuState.Index(0, 8), GomokuState.Index(8, 0), GomokuState.Index(8, 8) };
            for (int i = 0; i < 4; i++) { s.PutStone(black[i], 0); s.PutStone(white[i], 1); }
            var cfg = game.CreateSearchConfig();
            cfg.Budget = SearchBudget.Simulations(64);
            var agent = new MctsAgent<GomokuState, int>(game.Rules, new UniformEvaluator<GomokuState, int>(game.Rules), cfg);
            var r = agent.Search(s, 0, 1);
            var target = new float[game.ActionSpace.Size];
            GameRunner<GomokuState, int>.PolicyTarget(r, game.ActionSpace, false, true, 2f, 1.25f, target);
            float onWins = target[game.ActionSpace.ToIndex(GomokuState.Index(4, 1))] + target[game.ActionSpace.ToIndex(GomokuState.Index(4, 6))];
            Assert.Equal(1f, onWins, 4);
        }

        [Fact]
        public void TemperatureScheduleAndSampling()
        {
            var sp = new SelfPlayConfig { InitialTemperature = 1f, FinalTemperature = 0.2f, TemperatureHalfLife = 4 };
            Assert.Equal(1f, sp.TemperatureAt(0), 5);
            Assert.Equal(0.6f, sp.TemperatureAt(4), 5);
            Assert.True(sp.TemperatureAt(100) < 0.2001f);
            var rng = new Xoshiro256(2);
            float[] p = { 0.1f, 0.6f, 0.3f };
            Assert.Equal(1, GameRunner<TicTacToeState, int>.SampleWithTemperature(p, 0f, rng));
            int[] counts = new int[3];
            for (int i = 0; i < 20000; i++) counts[GameRunner<TicTacToeState, int>.SampleWithTemperature(p, 1f, rng)]++;
            Assert.InRange(counts[1] / 20000.0, 0.57, 0.63);
        }

        // ------------------------------------------------------------------
        // 並列自己対戦（葉のまとめ推論）
        // ------------------------------------------------------------------

        [Fact]
        public void ParallelSelfPlayBatchesLeavesAndIsDeterministic()
        {
            var game = new TicTacToeGame();
            var net = Network.Create(TrainingHeadsConfig(game), 3);
            PlayedGame<TicTacToeState>[] Run(out double avgBatch)
            {
                var model = PlayerModel<TicTacToeState, int>.FromNetwork("n", net, game, game.CreateSearchConfig(), 8);
                var sp = new SelfPlayConfig { FullSimulations = 24, FastSimulations = 8, FullSearchProbability = 0.5f, UseGumbel = false, Threads = 6 };
                var runner = new GameRunner<TicTacToeState, int>(game, new[] { model }, sp);
                var jobs = new List<GameJob>();
                for (int g = 0; g < 18; g++) jobs.Add(new GameJob { Id = g, Seed = (ulong)(100 + g), SeatModels = new[] { 0, 0 }, RecordSeats = new[] { true, true } });
                var res = runner.Play(jobs);
                avgBatch = (double)runner.LastEvaluatedCount / runner.LastBatchCount;
                return res;
            }
            var a = Run(out double batchA);
            var b = Run(out _);
            output.WriteLine($"average batch {batchA:F2} (6 games in parallel)");
            Assert.True(batchA > 4.0, "leaves of parallel games should be batched, avg " + batchA);
            for (int g = 0; g < a.Length; g++)
            {
                Assert.Equal(a[g].Log.Actions, b[g].Log.Actions);
                Assert.Equal(a[g].Samples.Count, b[g].Samples.Count);
                for (int i = 0; i < a[g].Samples.Count; i++) Assert.Equal(a[g].Samples[i].Policy, b[g].Samples[i].Policy);
            }
        }

        private static NetworkConfig TrainingHeadsConfig(TicTacToeGame game)
        {
            var c = game.CreateNetworkConfig();
            TrainingHeads.AddTo<TicTacToeState>(c, null);
            return c;
        }

        // ------------------------------------------------------------------
        // Reanalyse
        // ------------------------------------------------------------------

        [Fact]
        public void ReanalyseRebuildsPositionsAndRefreshesTargets()
        {
            var game = new TicTacToeGame();
            var cfg = SelfPlayTests.SmallConfig(21, threads: 3);
            cfg.MinReplaySamples = 1_000_000; // 学習しない（ランダムなネットの教師のまま）
            cfg.GamesPerIteration = 24;
            cfg.SelfPlay.FullSimulations = 8;
            var pipeline = new AlphaZeroPipeline<TicTacToeState, int>(game, cfg);
            pipeline.RunIteration();
            var buffer = pipeline.Replay;
            int n = buffer.Count;
            Assert.True(n > 50);

            // 局面の再現：記録から作り直した局面の観測が保存した観測と一致する
            var obs = new float[18];
            for (int i = 0; i < n; i++)
            {
                Assert.True(pipeline.Store.TryGet(buffer.GameId(i), out var log));
                var s = log.Reconstruct(game, buffer.Ply(i));
                Array.Clear(obs, 0, 18);
                game.Encoder.Encode(s, buffer.Perspective(i), obs);
                Assert.Equal(buffer.InputSpan(i).ToArray(), obs);
            }

            double OptimalTargetRate()
            {
                int ok = 0;
                for (int i = 0; i < n; i++)
                {
                    pipeline.Store.TryGet(buffer.GameId(i), out var log);
                    var s = log.Reconstruct(game, buffer.Ply(i));
                    var pol = buffer.PolicySpan(i);
                    int best = 0;
                    for (int j = 1; j < 9; j++) if (pol[j] > pol[best]) best = j;
                    if (TicTacToeOracle.BestMoves(s).Contains(best)) ok++;
                }
                return (double)ok / n;
            }

            double before = OptimalTargetRate();
            var oldQ = new float[n];
            for (int i = 0; i < n; i++) oldQ[i] = buffer.QSpan(i)[0];
            // 強いモデル（ロールアウトの MCTS 400 回）で探索し直す
            var strong = PlayerModel<TicTacToeState, int>.FromFactory("rollout", () => new RolloutEvaluator<TicTacToeState, int>(game.Rules), new SearchConfig());
            var re = new Reanalyser<TicTacToeState, int>(game, new SelfPlayConfig { FullSimulations = 400, UseGumbel = false, Threads = 3 });
            var all = new List<int>();
            for (int i = 0; i < n; i++) all.Add(i);
            int updated = re.RunOn(buffer, pipeline.Store, strong, all, 9, 2);
            double after = OptimalTargetRate();
            int qChanged = 0;
            for (int i = 0; i < n; i++) if (buffer.QSpan(i)[0] != oldQ[i]) qChanged++;
            output.WriteLine($"reanalysed {updated}/{n}: optimal policy targets {before:P1} -> {after:P1}, q changed {qChanged}");
            Assert.Equal(n, updated);
            Assert.True(after > before + 0.1, $"targets should improve: {before:P1} -> {after:P1}");
            Assert.True(after > 0.85);
            Assert.True(qChanged > n / 2);
            for (int i = 0; i < n; i++) Assert.Equal(2, buffer.Iteration(i));
        }

        // ------------------------------------------------------------------
        // Elo・SPRT・Arena
        // ------------------------------------------------------------------

        [Fact]
        public void EloConversions()
        {
            Assert.Equal(0.0, Elo.FromScore(0.5), 6);
            Assert.Equal(190.85, Elo.FromScore(0.75), 1);
            Assert.Equal(0.75, Elo.ExpectedScore(Elo.FromScore(0.75)), 6);
        }

        private static SprtDecision SimulateSprt(Sprt sprt, double eloDiff, double drawRate, IRng rng, out int games)
        {
            double s = Elo.ExpectedScore(eloDiff);
            double win = s - drawRate / 2, loss = 1 - win - drawRate;
            var r = new MatchResult();
            for (games = 1; games <= 20000; games++)
            {
                double u = rng.NextDouble();
                r.Add(u < win ? 1.0 : u < win + drawRate ? 0.5 : 0.0);
                var d = sprt.Decide(r);
                if (d != SprtDecision.Continue) return d;
            }
            return SprtDecision.Continue;
        }

        [Fact]
        public void SprtDetectsKnownStrengthDifferences()
        {
            var sprt = new Sprt(0, 30, 0.05, 0.05);
            var rng = new Xoshiro256(4);
            int h1Strong = 0, h0Equal = 0, h0Weaker = 0, trials = 40;
            double gamesStrong = 0;
            for (int t = 0; t < trials; t++)
            {
                if (SimulateSprt(sprt, 100, 0.3, rng, out int g) == SprtDecision.AcceptH1) h1Strong++;
                gamesStrong += g;
                if (SimulateSprt(sprt, 0, 0.3, rng, out _) == SprtDecision.AcceptH0) h0Equal++;
                if (SimulateSprt(sprt, -50, 0.3, rng, out _) == SprtDecision.AcceptH0) h0Weaker++;
            }
            output.WriteLine($"+100 Elo: H1 {h1Strong}/{trials} (avg {gamesStrong / trials:F0} games), equal: H0 {h0Equal}/{trials}, −50 Elo: H0 {h0Weaker}/{trials}");
            Assert.True(h1Strong >= trials - 1);
            Assert.True(h0Equal >= trials * 0.85);
            Assert.Equal(trials, h0Weaker);
            Assert.True(gamesStrong / trials < 300);
        }

        [Fact]
        public void ArenaSprtPromotesAStrongerSearch()
        {
            var game = new TicTacToeGame();
            var strong = PlayerModel<TicTacToeState, int>.FromFactory("mcts400", () => new RolloutEvaluator<TicTacToeState, int>(game.Rules), new SearchConfig { Budget = SearchBudget.Simulations(400) });
            var weak = PlayerModel<TicTacToeState, int>.FromFactory("mcts2", () => new RolloutEvaluator<TicTacToeState, int>(game.Rules), new SearchConfig { Budget = SearchBudget.Simulations(2) });
            var arena = new Arena<TicTacToeState, int>(game, new SelfPlayConfig { Threads = 4, EvaluationOpeningMoves = 1 });
            var res = arena.PlayUntilDecided(strong, weak, new Sprt(0, 50), 400, 20, 5, out var decision);
            output.WriteLine($"strong vs weak: {res} → {decision}");
            Assert.Equal(SprtDecision.AcceptH1, decision);
            var res2 = arena.PlayUntilDecided(weak, strong, new Sprt(0, 50), 400, 20, 6, out var decision2);
            output.WriteLine($"weak vs strong: {res2} → {decision2}");
            Assert.Equal(SprtDecision.AcceptH0, decision2);
        }

        // ------------------------------------------------------------------
        // PFSP リーグ
        // ------------------------------------------------------------------

        [Fact]
        public void PfspPrefersHardOpponentsAndVariants()
        {
            var league = new League(new LeagueConfig { Weighting = PfspWeighting.Hard, VariantWeighting = PfspWeighting.Hard, MaxEntries = 3 });
            for (int i = 0; i < 4; i++) league.Add(new LeagueEntry { Name = "e" + i, Weights = new float[0][] });
            Assert.Equal(3, league.Entries.Count); // 上限で古いものから外れる
            Assert.Equal("e1", league.Entries[0].Name);
            for (int g = 0; g < 50; g++)
            {
                league.Record(0, 0, 3, 1.0);   // e1 には全勝
                league.Record(1, 1, 3, 0.5);   // e2 とは五分
                league.Record(2, 2, 3, 0.0);   // e3 には全敗
            }
            var rng = new Xoshiro256(8);
            var counts = new int[3];
            var vcounts = new int[3];
            for (int i = 0; i < 6000; i++)
            {
                counts[league.SampleOpponent(rng)]++;
                vcounts[league.SampleVariant(3, rng)]++;
            }
            output.WriteLine($"opponents {string.Join(",", counts)}, variants {string.Join(",", vcounts)}");
            Assert.True(counts[2] > counts[1] && counts[1] > counts[0]);
            Assert.True(counts[0] < 100);
            Assert.True(vcounts[2] > vcounts[1] && vcounts[1] > vcounts[0]);
        }

        // ------------------------------------------------------------------
        // チェックポイントと再開
        // ------------------------------------------------------------------

        private static PipelineConfig ResumeConfig()
        {
            var cfg = SelfPlayTests.SmallConfig(33, threads: 3);
            cfg.GamesPerIteration = 12;
            cfg.MinReplaySamples = 32;
            cfg.ReanalyseFraction = 0.25f;
            cfg.UseGating = true;
            cfg.GateMaxGames = 12;
            cfg.GateChunk = 6;
            cfg.GateSimulations = 8;
            cfg.League = new LeagueConfig { SelfPlayFraction = 0.5f, SnapshotInterval = 1 };
            cfg.SelfPlay.FullSimulations = 16;
            return cfg;
        }

        private static void AssertSameState(AlphaZeroPipeline<TicTacToeState, int> a, AlphaZeroPipeline<TicTacToeState, int> b)
        {
            Assert.Equal(a.Iteration, b.Iteration);
            for (int i = 0; i < a.TrainingNetwork.Parameters.Count; i++)
            {
                Assert.Equal(a.TrainingNetwork.Parameters[i].Value.AsSpan().ToArray(), b.TrainingNetwork.Parameters[i].Value.AsSpan().ToArray());
                Assert.Equal(a.PlayNetwork.Parameters[i].Value.AsSpan().ToArray(), b.PlayNetwork.Parameters[i].Value.AsSpan().ToArray());
            }
            Assert.Equal(a.Replay.Count, b.Replay.Count);
            for (int i = 0; i < a.Replay.Count; i++) Assert.Equal(a.Replay.PolicySpan(i).ToArray(), b.Replay.PolicySpan(i).ToArray());
            Assert.Equal(a.League.Entries.Count, b.League.Entries.Count);
        }

        [Fact]
        public void CheckpointResumeReproducesTheSameRun()
        {
            var game = new TicTacToeGame();
            var straight = new AlphaZeroPipeline<TicTacToeState, int>(game, ResumeConfig());
            straight.Run(4);

            var first = new AlphaZeroPipeline<TicTacToeState, int>(game, ResumeConfig());
            first.Run(2);
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) first.WriteCheckpoint(w);
            ms.Position = 0;
            AlphaZeroPipeline<TicTacToeState, int> resumed;
            using (var r = new BinaryReader(ms)) resumed = AlphaZeroPipeline<TicTacToeState, int>.ReadCheckpoint(game, r);
            Assert.Equal(2, resumed.Iteration);
            AssertSameState(first, resumed);
            resumed.Run(2);
            foreach (var h in resumed.History) output.WriteLine(h);
            AssertSameState(straight, resumed);

            // ファイル経由（一時ファイルを置き換える保存）
            string path = Path.Combine(Path.GetTempPath(), "gamemind-ckpt-" + Guid.NewGuid().ToString("N") + ".ckpt");
            try
            {
                resumed.SaveCheckpoint(path);
                var again = AlphaZeroPipeline<TicTacToeState, int>.Resume(game, path);
                AssertSameState(resumed, again);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Fact]
        public void SavingOverAnExistingCheckpointReplacesItAndLeavesNoTempFile()
        {
            var game = new TicTacToeGame();
            var pipeline = new AlphaZeroPipeline<TicTacToeState, int>(game, ResumeConfig());
            string dir = Path.Combine(Path.GetTempPath(), "gamemind-save-" + Guid.NewGuid().ToString("N"));
            string ckpt = Path.Combine(dir, "run.ckpt"), model = Path.Combine(dir, "best.gmm");
            try
            {
                pipeline.SaveCheckpoint(ckpt);
                pipeline.SaveModel(model);
                pipeline.Run(1);
                // 2 回目は既存のファイルを置き換える経路（File.Replace）を通る
                pipeline.SaveCheckpoint(ckpt);
                pipeline.SaveModel(model);
                Assert.False(File.Exists(ckpt + ".tmp"));
                Assert.False(File.Exists(model + ".tmp"));
                var again = AlphaZeroPipeline<TicTacToeState, int>.Resume(game, ckpt);
                Assert.Equal(1, again.Iteration);
                AssertSameState(pipeline, again);
                var loaded = GmmFormat.Load(File.ReadAllBytes(model));
                Assert.Equal("1", loaded.Metadata["iteration"]);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        // ------------------------------------------------------------------
        // WDL の価値教師
        // ------------------------------------------------------------------

        [Theory]
        [InlineData(1f, 1f, 0f, 0f)]
        [InlineData(0f, 0f, 1f, 0f)]
        [InlineData(-1f, 0f, 0f, 1f)]
        [InlineData(0.02f, 0.02f, 0.98f, 0f)]   // 時間切れの僅差は「ほぼ引き分け」（以前は完勝の one-hot）
        [InlineData(-0.5f, 0f, 0.5f, 0.5f)]
        [InlineData(3f, 1f, 0f, 0f)]            // 範囲外は丸める
        public void WdlTargetMapsOutcomesContinuously(float z, float w, float d, float l)
        {
            var dst = new float[3];
            NetworkTrainer.WdlTarget(z, 0f, 0f, dst);
            Assert.Equal(w, dst[0], 5);
            Assert.Equal(d, dst[1], 5);
            Assert.Equal(l, dst[2], 5);
        }

        [Fact]
        public void WdlTargetMixesSearchValueAndKeepsTheExpectation()
        {
            var dst = new float[3];
            NetworkTrainer.WdlTarget(0.4f, -0.2f, 0.25f, dst);
            Assert.Equal(1f, dst[0] + dst[1] + dst[2], 5);
            Assert.Equal(0.75f * 0.4f + 0.25f * -0.2f, dst[0] - dst[2], 5); // W − L は混ぜた価値に一致する
        }

        // ------------------------------------------------------------------
        // 蒸留
        // ------------------------------------------------------------------

        /// <summary>三目並べの全局面に完全解の方策（最善手に一様）と価値を付けたバッファ。</summary>
        internal static ReplayBuffer OracleBuffer(TicTacToeGame game, bool firstBestOnly = false)
        {
            var positions = TicTacToeOracle.AllPositions();
            var buffer = new ReplayBuffer(positions.Count, 18, 9, 2);
            foreach (var s in positions)
            {
                int slot = buffer.Add();
                game.Encoder.Encode(s, s.Turn, buffer.InputSpan(slot));
                var best = TicTacToeOracle.BestMoves(s);
                for (int a = 0; a < 9; a++) if (s.Cells[a] == 0) buffer.MaskSpan(slot)[a] = 1;
                if (firstBestOnly) buffer.PolicySpan(slot)[best[0]] = 1f;
                else foreach (int a in best) buffer.PolicySpan(slot)[a] = 1f / best.Count;
                float v = TicTacToeOracle.Value(s);
                buffer.ZSpan(slot)[0] = buffer.QSpan(slot)[0] = v;
                buffer.ZSpan(slot)[1] = buffer.QSpan(slot)[1] = -v;
            }
            return buffer;
        }

        [Fact]
        public void DistilledStudentAgreesWithTeacher()
        {
            var game = new TicTacToeGame();
            // 教師の好みをはっきりさせる（最善手が複数あっても番号の小さい手だけを教える）。対称性拡張は使わない
            var data = OracleBuffer(game, firstBestOnly: true);
            var teacher = Network.Create(NetworkConfig.ResMlp(game.Encoder.Shape, 9, 2, 64, 2), 1);
            var tr = new NetworkTrainer(teacher, new TrainerConfig { BatchSize = 128, LearningRate = 3e-3f, WarmupSteps = 20, TotalSteps = 1500, EmaDecay = 0f, ValueQWeight = 0f, UseSymmetry = false });
            var rng = new Xoshiro256(2);
            for (int i = 0; i < 1500; i++) tr.TrainStep(data, rng);
            double teacherRate = SelfPlayTests.OptimalMoveRate(teacher);

            var studentCfg = Distiller.PrepareStudentConfig(teacher.Config, NetworkKind.ResMlp, 48, 1);
            var rep = Distiller.Distill(teacher, studentCfg, data, new DistillConfig { Steps = 3000, BatchSize = 128, UseSymmetry = false }, null, 3, output.WriteLine);
            double studentRate = SelfPlayTests.OptimalMoveRate(rep.Student);
            var all = new List<int>();
            for (int i = 0; i < data.Count; i++) all.Add(i);
            double agreeAll = Metrics.Top1Agreement(teacher, rep.Student, data, all);
            output.WriteLine($"teacher {rep.TeacherParameters} params (optimal {teacherRate:P1}), student {rep.StudentParameters} params (optimal {studentRate:P1}); " +
                $"held-out agreement {rep.InitialAgreement:P1} -> {rep.Agreement:P1}, agreement on all positions {agreeAll:P1}");
            Assert.True(rep.StudentParameters * 2 < rep.TeacherParameters);
            Assert.True(agreeAll >= 0.9, "agreement " + agreeAll);
            Assert.True(rep.Agreement >= 0.8, "held-out agreement " + rep.Agreement);
            Assert.True(rep.Agreement > rep.InitialAgreement + 0.3);
            Assert.True(studentRate >= 0.95);
        }

        // ------------------------------------------------------------------
        // プレイログ（.gmr）とオフライン学習
        // ------------------------------------------------------------------

        /// <summary>完全解の打ち手（rating 2000）とランダムな打ち手（rating 800）の対局を記録する。</summary>
        internal static MemoryStream RecordLogs(int games, ulong seed)
        {
            var game = new TicTacToeGame();
            var rules = game.Rules;
            var ms = new MemoryStream();
            var rng = new Xoshiro256(seed);
            var legal = new ActionBuffer<int>(9);
            using (var rec = new GameRecorder<TicTacToeState, int>(ms, rules, game.Encoder, game.ActionSpace, game.SchemaVersion, game.Name, ownsStream: false))
            {
                for (int g = 0; g < games; g++)
                {
                    int expertSeat = g % 2;
                    var meta = JsonValue.NewObject();
                    var players = JsonValue.NewArray();
                    for (int p = 0; p < 2; p++)
                    {
                        var o = JsonValue.NewObject();
                        o.Set("name", p == expertSeat ? "expert" : "novice");
                        o.Set("rating", p == expertSeat ? 2000 : 800);
                        players.Add(o);
                    }
                    meta.Set("players", players);
                    rec.BeginGame(meta);
                    var s = new TicTacToeState();
                    while (!rules.IsTerminal(s))
                    {
                        int a;
                        if (s.Turn == expertSeat)
                        {
                            var best = TicTacToeOracle.BestMoves(s);
                            a = best[rng.NextInt(best.Count)];
                        }
                        else
                        {
                            legal.Clear();
                            rules.GetLegalActions(s, s.Turn, legal);
                            a = legal[rng.NextInt(legal.Count)];
                        }
                        rec.RecordAndStep(s, s.Turn, a, rng);
                    }
                    rec.EndGame(s);
                }
            }
            ms.Position = 0;
            return ms;
        }

        private static List<GmrGame> ReadLogs(MemoryStream ms, out GmrHeader header)
        {
            ms.Position = 0;
            var r = new BinaryReader(ms, System.Text.Encoding.UTF8, true);
            header = GmrFormat.ReadHeader(r);
            var list = new List<GmrGame>();
            GmrGame g;
            while ((g = GmrFormat.ReadGame(r, header)) != null) list.Add(g);
            return list;
        }

        [Fact]
        public void GmrRoundTripAndCorruptionDetection()
        {
            var ms = RecordLogs(20, 1);
            var games = ReadLogs(ms, out var header);
            var game = new TicTacToeGame();
            Assert.Empty(GmrFormat.FindDifferences(header, game.Encoder.Shape, 9, 2, game.SchemaVersion));
            Assert.NotEmpty(GmrFormat.FindDifferences(header, game.Encoder.Shape, 9, 2, "other"));
            Assert.Equal(20, games.Count);
            Assert.Equal(2000, games[0].Rating(0));
            Assert.Equal(800, games[0].Rating(1));
            // 記録した観測と手を再生すると同じ局面の列になる
            var rules = game.Rules;
            foreach (var g in games)
            {
                var s = new TicTacToeState();
                var obs = new float[18];
                foreach (var d in g.Decisions)
                {
                    Array.Clear(obs, 0, 18);
                    game.Encoder.Encode(s, d.Player, obs);
                    Assert.Equal(obs, d.Observation);
                    Assert.Equal(s.Turn, d.Player);
                    rules.Step(s, new[] { d.Chosen }, null);
                }
                var ret = new float[2];
                rules.GetReturns(s, ret);
                Assert.Equal(ret, g.Returns);
            }
            // 壊れたブロックは CRC で検出、書きかけのブロックは無視
            var bytes = ms.ToArray();
            var broken = (byte[])bytes.Clone();
            broken[bytes.Length / 2] ^= 0x5A;
            Assert.Throws<InvalidDataException>(() => ReadLogs(new MemoryStream(broken), out _));
            var truncated = new byte[bytes.Length - 7];
            Array.Copy(bytes, truncated, truncated.Length);
            Assert.Equal(19, ReadLogs(new MemoryStream(truncated), out _).Count);
        }

        [Fact]
        public void OfflineLearningByStrengthAndHandoverToSelfPlay()
        {
            var game = new TicTacToeGame();
            var games = ReadLogs(RecordLogs(600, 2), out var header);
            NetworkConfig Cfg() => NetworkConfig.ResMlp(game.Encoder.Shape, 9, 2, 64, 2);

            Network TrainWith(OfflineConfig oc, out OfflineReport report, out OfflineDataset data)
            {
                var net = Network.Create(Cfg(), 4);
                data = OfflineDataset.Build(header, games, oc, TrainingHeads.From(net.Config));
                oc.Epochs = 12;
                oc.Trainer = new TrainerConfig { BatchSize = 64, LearningRate = 3e-3f, WarmupSteps = 20, EmaDecay = 0.9f, ValueQWeight = 0f };
                report = OfflineTrainer.Train(net, data, oc, game.Symmetry, 5);
                return net;
            }

            var expert = TrainWith(new OfflineConfig { Mode = OfflineMode.Imitation, MinRating = 1500 }, out var repE, out var dataE);
            var novice = TrainWith(new OfflineConfig { Mode = OfflineMode.Imitation, MaxRating = 1000 }, out var repN, out var dataN);
            var awr = TrainWith(new OfflineConfig { Mode = OfflineMode.AdvantageWeighted, AwrBeta = 0.3f }, out var repA, out var dataA);
            var filtered = TrainWith(new OfflineConfig { Mode = OfflineMode.FilteredImitation, FilterMinReturn = -0.5f }, out var repF, out _);
            double rE = SelfPlayTests.OptimalMoveRate(expert, false), rN = SelfPlayTests.OptimalMoveRate(novice, false);
            double rA = SelfPlayTests.OptimalMoveRate(awr, false), rF = SelfPlayTests.OptimalMoveRate(filtered, false);
            output.WriteLine($"decisions: expert {dataE.Decisions} (skipped {dataE.Skipped}), novice {dataN.Decisions}, all {dataA.Decisions}");
            output.WriteLine($"optimal-move rate: expert-imitation {rE:P1} (val top-1 {repE.ValidationAccuracy:P1}), novice-imitation {rN:P1}, AWR {rA:P1}, filtered BC {rF:P1} (policy on {repF.PolicyFraction:P0})");
            Assert.Equal(dataE.Decisions + dataN.Decisions, dataA.Decisions);
            Assert.True(rE > rN + 0.2, "strength filter should change the imitated play");
            Assert.True(rE >= 0.85);
            Assert.True(rA > rN + 0.1, "AWR on mixed logs should beat imitating the novice");
            Assert.True(repF.PolicyFraction < 1.0);

            // 自己対戦への引き継ぎ：オフラインのネットから始めると、最初から同じ方策を持つ
            var pipeline = new AlphaZeroPipeline<TicTacToeState, int>(game, SelfPlayTests.SmallConfig(3), null, expert);
            Assert.Equal(rE, SelfPlayTests.OptimalMoveRate(pipeline.PlayNetwork, false), 6);
            Assert.NotEmpty(pipeline.TrainingNetwork.Config.AuxHeads); // 相手方策ヘッドが足され、残りの重みは引き継がれる
        }

        // ------------------------------------------------------------------
        // サンプルの部品
        // ------------------------------------------------------------------

        [Fact]
        public void SmallGomokuBoardUsesOnlyThePlayableArea()
        {
            var rules = new GomokuRules();
            var s = GomokuState.Create(9);
            var legal = new ActionBuffer<int>(256);
            rules.GetLegalActions(s, 0, legal);
            Assert.Equal(81, legal.Count);
            foreach (int a in legal.AsSpan()) Assert.True(a / 15 < 9 && a % 15 < 9);
            // 盤の端の四（壁に接する 4 連）は五の点にならない：(0,5)〜(0,8) の黒 4 つ。(0,9) は盤外
            var t = GomokuState.Create(9);
            t.PutStone(GomokuState.Index(0, 5), 0); t.PutStone(GomokuState.Index(0, 6), 0); t.PutStone(GomokuState.Index(0, 7), 0); t.PutStone(GomokuState.Index(0, 8), 0);
            Span<int> fives = stackalloc int[4];
            int n = GomokuRules.FivePoints(t, 0, fives);
            Assert.Equal(1, n);
            Assert.Equal(GomokuState.Index(0, 4), fives[0]);
            // 盤を埋めると引き分け
            var rng = new Xoshiro256(1);
            var full = GomokuState.Create(5);
            var lg = new ActionBuffer<int>(32);
            while (!rules.IsTerminal(full))
            {
                lg.Clear();
                rules.GetLegalActions(full, full.Turn, lg);
                rules.Step(full, new[] { lg[rng.NextInt(lg.Count)] }, rng);
            }
            Assert.True(full.MoveCount <= 25);
            var report = RulesValidator.Run(rules, GomokuState.Create(9), new ValidatorOptions { RandomGames = 20, Seed = 3 });
            Assert.True(report.Passed, report.ToString());
        }

        [Fact]
        public void BattleEncoderHidesUnrevealedOpponentMoves()
        {
            var game = new BattleGame();
            var rng = new Xoshiro256(5);
            var s = game.CreateInitialState(rng);
            var a = new float[game.Encoder.Shape.Size];
            var b = new float[game.Encoder.Shape.Size];
            int ta = game.Encoder.Encode(s, 0, a);
            var d = game.Rules.Determinize(s, 0, rng); // 相手の見えない技を選び直す
            game.Encoder.Encode(d, 0, b);
            Assert.Equal(BattleEncoder.TokenCount, ta);
            Assert.Equal(a, b);
            // 自分視点と相手視点は違う
            var c = new float[game.Encoder.Shape.Size];
            game.Encoder.Encode(s, 1, c);
            Assert.NotEqual(a, c);
            Assert.Equal(3, game.CreateScenarios().Count);
        }

        /// <summary>
        /// 意図のある行動の場面集が正しく作られている：十分に深い純 MCTS（ロールアウト 4,000 回）なら期待どおりの行動を選ぶ。
        /// 学習済みモデルの確認（CLI の arena --scenarios）の前提。
        /// </summary>
        [Fact]
        public void BattleScenariosAreSolvedByDeepSearch()
        {
            var game = new BattleGame();
            foreach (var sc in game.CreateScenarios())
            {
                var agent = new MctsAgent<BattleState, int>(game.Rules, game.CreateBaselineEvaluator(), new SearchConfig { Budget = SearchBudget.Simulations(4000) });
                var r = agent.Search(game.Rules.Clone(sc.State), sc.Player, 12345);
                output.WriteLine($"{sc.Name}: chose {r.BestAction}, expected {string.Join(",", sc.ExpectedActions)}");
                Assert.Contains(r.BestAction, sc.ExpectedActions);
            }
        }
    }

    /// <summary>割り当てを測るテスト（他のテストと並列に走らせない）。</summary>
    [Collection(TimingCollection.Name)]
    public class TrainingAllocationTests
    {
        /// <summary>学習ステップ（ミニバッチ作成・対称性・順伝播・逆伝播・クリップ・AdamW・EMA）は定常状態で割り当てなし。</summary>
        [Fact]
        public void TrainStepDoesNotAllocateInSteadyState()
        {
            var game = new TicTacToeGame();
            var data = TrainingComponentTests.OracleBuffer(game);
            var cfg = NetworkConfig.ResMlp(game.Encoder.Shape, 9, 2, 32, 2);
            TrainingHeads.AddTo<TicTacToeState>(cfg, null);
            var net = Network.Create(cfg, 2);
            var withAux = new ReplayBuffer(data.Count, 18, 9, 2, TrainingHeads.From(cfg).AuxSize);
            for (int i = 0; i < data.Count; i++)
            {
                int slot = withAux.Add();
                data.InputSpan(i).CopyTo(withAux.InputSpan(slot));
                data.PolicySpan(i).CopyTo(withAux.PolicySpan(slot));
                data.MaskSpan(i).CopyTo(withAux.MaskSpan(slot));
                data.ZSpan(i).CopyTo(withAux.ZSpan(slot));
                withAux.AuxSpan(slot)[i % 9] = 1f;
                withAux.HasOpponentPolicy(slot) = true;
            }
            var trainer = new NetworkTrainer(net, new TrainerConfig { BatchSize = 32 }, game.Symmetry);
            var rng = new Xoshiro256(3);
            for (int i = 0; i < 200; i++) trainer.TrainStep(withAux, rng); // 段階的コンパイルが落ち着くまで
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 50; i++) trainer.TrainStep(withAux, rng);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }

    }
}
