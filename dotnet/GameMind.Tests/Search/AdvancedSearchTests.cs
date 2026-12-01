using System;
using System.Linq;
using GameMind.Samples.TestGames;
using Xunit;
using Xunit.Abstractions;

namespace GameMind.Tests.Search
{
    public class AdvancedSearchTests
    {
        private readonly ITestOutputHelper output;

        public AdvancedSearchTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        private static MctsAgent<TicTacToeState, int> Ttt(SearchConfig config)
        {
            var rules = new TicTacToeRules();
            return new MctsAgent<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules), config);
        }

        // ---------------- Gumbel ----------------

        [Fact]
        public void GumbelFindsWinWith64Simulations()
        {
            var state = TicTacToeState.Parse("XX.OO....");
            for (ulong seed = 0; seed < 10; seed++)
            {
                var r = Ttt(new SearchConfig { Budget = SearchBudget.Simulations(64), UseGumbel = true }).Search(state, 0, seed);
                Assert.True(r.UsedGumbel);
                Assert.Equal(2, r.BestAction);
                var policy = r.ImprovedPolicy();
                Assert.InRange(policy.Sum(), 0.999f, 1.001f);
                Assert.Equal(2, r.Actions[Array.IndexOf(policy, policy.Max())].Action);
            }
        }

        [Fact]
        public void GumbelBlocksWithFewSimulations()
        {
            var state = TicTacToeState.Parse("XX..O....");
            int correct = 0;
            for (ulong seed = 0; seed < 20; seed++)
            {
                var r = Ttt(new SearchConfig { Budget = SearchBudget.Simulations(64), UseGumbel = true }).Search(state, 1, seed);
                if (r.BestAction == 2) correct++;
            }
            output.WriteLine($"Gumbel 64 sims blocks: {correct}/20");
            Assert.True(correct >= 18, $"{correct}/20");
        }

        // ---------------- LCB ----------------

        [Fact]
        public void LcbSelectionFindsWinAndPrefersReliableMoves()
        {
            var r = Ttt(new SearchConfig { Budget = SearchBudget.Simulations(400), FinalSelection = FinalActionSelection.Lcb })
                .Search(TicTacToeState.Parse("XX.OO...."), 0, 1);
            Assert.Equal(2, r.BestAction);
            var r2 = Ttt(new SearchConfig { Budget = SearchBudget.Simulations(1000), FinalSelection = FinalActionSelection.Lcb })
                .Search(TicTacToeState.Parse("XX..O...."), 1, 1);
            Assert.Equal(2, r2.BestAction);
        }

        // ---------------- MCTS-Solver ----------------

        [Fact]
        public void SolverProvesImmediateWin()
        {
            var r = Ttt(new SearchConfig { Budget = SearchBudget.Simulations(5000), UseSolver = true })
                .Search(TicTacToeState.Parse("XX.OO...."), 0, 1);
            Assert.True(r.IsProven);
            Assert.Equal(1f, r.ProvenValues[0]);
            Assert.Equal(2, r.BestAction);
            Assert.Equal(ProofStatus.Win, r.Actions.First(a => a.Action == 2).Proof);
            Assert.True(r.Simulations < 5000, "search should stop once the root is proven");
        }

        [Fact]
        public void SolverProvesTicTacToeIsADraw()
        {
            var config = new SearchConfig
            {
                Budget = SearchBudget.Simulations(200000),
                UseSolver = true,
                UseGraph = true,
                StableLegalActions = true,
            };
            // 角と中央を取り合った局面から（X の手番）。引き分けの証明には全応手の反証が要るので、残り 7 マスから始める。
            var r = Ttt(config).Search(TicTacToeState.Parse("X...O...."), 0, 1);
            output.WriteLine($"proven={r.IsProven} sims={r.Simulations} nodes={r.NodeCount}");
            foreach (var a in r.Actions) output.WriteLine(a.ToString());
            Assert.True(r.IsProven);
            Assert.Equal(0f, r.ProvenValues[0]);
            Assert.All(r.Actions, a => Assert.NotEqual(ProofStatus.Unknown, a.Proof));
            Assert.Contains(r.Actions, a => a.Proof == ProofStatus.Draw && a.Action == r.BestAction);
        }

        [Fact]
        public void SolverAvoidsProvenLosses()
        {
            // O の手番で、X の 2 を止めない手はすべて負けと証明される
            var r = Ttt(new SearchConfig { Budget = SearchBudget.Simulations(3000), UseSolver = true })
                .Search(TicTacToeState.Parse("XX..O...."), 1, 5);
            Assert.Equal(2, r.BestAction);
            Assert.Contains(r.Actions, a => a.Proof == ProofStatus.Loss);
        }

        // ---------------- Graph search ----------------

        [Fact]
        public void GraphSearchSharesTranspositions()
        {
            var tree = Ttt(new SearchConfig { Budget = SearchBudget.Simulations(20000), StableLegalActions = true }).Search(new TicTacToeState(), 0, 1);
            var graph = Ttt(new SearchConfig { Budget = SearchBudget.Simulations(20000), StableLegalActions = true, UseGraph = true }).Search(new TicTacToeState(), 0, 1);
            output.WriteLine($"tree nodes={tree.NodeCount}, graph nodes={graph.NodeCount}");
            Assert.True(graph.NodeCount <= 5478, $"graph nodes {graph.NodeCount} must not exceed the number of positions");
            Assert.True(tree.NodeCount > 2 * graph.NodeCount);
            Assert.InRange(graph.RootWinRate, 0.4f, 0.75f);
        }

        // ---------------- Progressive widening ----------------

        [Fact]
        public void ProgressiveWideningLimitsCandidates()
        {
            var config = new SearchConfig { Budget = SearchBudget.Simulations(100), ProgressiveWidening = true, WideningConstant = 1f, WideningExponent = 0.5f, WideningMinActions = 2 };
            var r = Ttt(config).Search(new TicTacToeState(), 0, 1);
            int visited = r.Actions.Count(a => a.Visits > 0);
            Assert.True(visited <= (int)Math.Ceiling(Math.Sqrt(101)), $"visited {visited}");
            var full = Ttt(new SearchConfig { Budget = SearchBudget.Simulations(100) }).Search(new TicTacToeState(), 0, 1);
            Assert.Equal(9, full.Actions.Count(a => a.Visits > 0));
        }

        // ---------------- Chance nodes ----------------

        [Fact]
        public void DiceGamblePassesValidator()
        {
            var report = RulesValidator.Run(new DiceGambleRules(), new DiceGambleState());
            Assert.True(report.Passed, report.ToString());
        }

        [Fact]
        public void ChanceNodesEstimateExpectationAccurately()
        {
            var rules = new DiceGambleRules();
            var withChance = new MctsAgent<DiceGambleState, int>(rules, new UniformEvaluator<DiceGambleState, int>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(1200), UseChanceNodes = true, CPuct = 5f });
            var r = withChance.Search(new DiceGambleState(), 0, 1);
            var gamble = r.Actions.First(a => a.Action == DiceGambleRules.Gamble);
            output.WriteLine($"chance nodes: gamble visits={gamble.Visits} value={gamble.MeanValue:F4} (exact {DiceGambleRules.ExpectedGamble:F4})");
            Assert.Equal(DiceGambleRules.Safe, r.BestAction);
            Assert.InRange(gamble.MeanValue, DiceGambleRules.ExpectedGamble - 0.02f, DiceGambleRules.ExpectedGamble + 0.02f);

            // Open-Loop（既定）でも正しい手を選ぶ（期待値の推定は標本平均になる）
            var openLoop = new MctsAgent<DiceGambleState, int>(rules, new UniformEvaluator<DiceGambleState, int>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(1200), CPuct = 5f });
            Assert.Equal(DiceGambleRules.Safe, openLoop.Search(new DiceGambleState(), 0, 1).BestAction);
        }

        // ---------------- Regret matching ----------------

        [Fact]
        public void RegretMatchingConvergesOnPrisonersDilemmaQuickly()
        {
            var p0 = new float[,] { { 0.3f, -1f }, { 1f, -0.5f } };
            var p1 = new float[,] { { 0.3f, 1f }, { -1f, -0.5f } };
            var rules = new MatrixGameRules(p0, p1);
            int ok = 0;
            for (ulong seed = 0; seed < 10; seed++)
            {
                var agent = new MctsAgent<MatrixGameState, int>(rules, new UniformEvaluator<MatrixGameState, int>(rules),
                    new SearchConfig { Budget = SearchBudget.Simulations(1000), SimultaneousSelection = SimultaneousSelection.RegretMatching });
                var r = agent.Search(new MatrixGameState(), 0, seed);
                var opp = r.RootPolicies.First(p => p.Player == 1);
                if (r.BestAction == 1 && opp.Actions.First(a => a.Action == 1).ImprovedPolicy > 0.8f) ok++;
            }
            // M1 の Decoupled PUCT は 20,000 回必要だった。Regret Matching は 1,000 回で収束する。
            Assert.Equal(10, ok);
        }

        [Fact]
        public void RegretMatchingAveragePolicyApproachesUniformInRockPaperScissors()
        {
            var rules = MatrixGameRules.RockPaperScissors();
            var agent = new MctsAgent<MatrixGameState, int>(rules, new UniformEvaluator<MatrixGameState, int>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(20000) });
            var r = agent.Search(new MatrixGameState(), 0, 3);
            foreach (var pol in r.RootPolicies)
            {
                var avg = pol.Actions.Select(a => a.ImprovedPolicy).ToArray();
                output.WriteLine($"P{pol.Player} average policy: " + string.Join(", ", avg.Select(x => x.ToString("F3"))));
                Assert.All(avg, x => Assert.InRange(x, 0.3f, 0.367f));
            }
        }

        [Fact]
        public void RegretMatchingFindsMixedEquilibriumOfBiasedGame()
        {
            // 偏ったじゃんけん：グーで勝つと 2 点。均衡はグー 1/4、チョキ 1/4、パー 1/2（2 人とも。相手を無差別にする条件から）
            var payoff = new float[,]
            {
                { 0, 2, -1 },
                { -2, 0, 1 },
                { 1, -1, 0 },
            };
            var rules = new MatrixGameRules(payoff);
            var agent = new MctsAgent<MatrixGameState, int>(rules, new UniformEvaluator<MatrixGameState, int>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(40000) });
            var r = agent.Search(new MatrixGameState(), 0, 9);
            var avg = r.RootPolicies.First(p => p.Player == 0).Actions.OrderBy(a => a.Action).Select(a => a.ImprovedPolicy).ToArray();
            output.WriteLine("biased RPS: " + string.Join(", ", avg.Select(x => x.ToString("F3"))));
            Assert.InRange(avg[0], 0.2f, 0.3f);
            Assert.InRange(avg[1], 0.2f, 0.3f);
            Assert.InRange(avg[2], 0.44f, 0.56f);
        }

        // ---------------- Belief model ----------------

        private sealed class BiasedCardBelief : IBeliefModel<GuessCardState>
        {
            public GuessCardState Sample(GuessCardState s, int observer, IRng rng)
            {
                var c = new GuessCardState { Card = s.Card, Guess = s.Guess };
                if (observer != 0) c.Card = rng.NextFloat() < 0.9f ? 1 : 0; // 統計上、親は 9 割で 1 を持つ
                return c;
            }
        }

        [Fact]
        public void BeliefModelIsUsedForDeterminization()
        {
            var rules = new GuessCardRules();
            var agent = new MctsAgent<GuessCardState, int>(rules, new UniformEvaluator<GuessCardState, int>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(3000) });
            Assert.Equal(GuessCardRules.Fold, agent.Search(new GuessCardState { Card = 0 }, 1, 1).BestAction);
            agent.BeliefModel = new BiasedCardBelief();
            // 信念では 9 割で 1 なので「1 と予想」（期待値 0.8）が「降りる」（0.1）より良い。実際のカードは見ない。
            Assert.Equal(1, agent.Search(new GuessCardState { Card = 0 }, 1, 1).BestAction);
        }

        [Fact]
        public void UsageStatisticsSamplesUnseenItemsByFrequency()
        {
            var stats = new UsageStatistics(1, 6, prior: 0.01f);
            for (int i = 0; i < 90; i++) stats.Record(0, 4);
            for (int i = 0; i < 10; i++) stats.Record(0, 5);
            var rng = new Xoshiro256(1);
            int[] candidates = { 0, 1, 2, 3, 4, 5 };
            int[] known = { 1 };
            Span<int> dest = stackalloc int[2];
            Span<float> scratch = stackalloc float[6];
            int both = 0;
            for (int t = 0; t < 1000; t++)
            {
                int n = stats.SampleDistinct(0, candidates, known, dest, scratch, rng);
                Assert.Equal(2, n);
                Assert.NotEqual(dest[0], dest[1]);
                Assert.DoesNotContain(1, dest.ToArray());
                if ((dest[0] == 4 || dest[1] == 4) && (dest[0] == 5 || dest[1] == 5)) both++;
            }
            Assert.True(both > 900, $"{both}");
        }

        // ---------------- Frame-split / tree reuse / difficulty ----------------

        [Fact]
        public void FrameSplitMatchesSingleSearch()
        {
            var state = TicTacToeState.Parse("X...O....");
            var whole = Ttt(new SearchConfig { Budget = SearchBudget.Simulations(500) }).Search(state, 0, 11);
            var agent = Ttt(new SearchConfig { Budget = SearchBudget.Simulations(500) });
            var session = agent.BeginSearch(state, 0, 11);
            int frames = 0;
            while (!session.IsComplete)
            {
                session.Run(32);
                frames++;
            }
            var split = session.GetResult();
            Assert.Equal(16, frames);
            Assert.Equal(500, split.Simulations);
            Assert.Equal(whole.BestAction, split.BestAction);
            Assert.Equal(whole.Actions.Select(a => a.Visits), split.Actions.Select(a => a.Visits));
            agent.Search(state, 0, 1);
            Assert.Throws<InvalidOperationException>(() => session.Run(1));
        }

        [Fact]
        public void TreeReuseKeepsSubtree()
        {
            var rules = new TicTacToeRules();
            var agent = Ttt(new SearchConfig { Budget = SearchBudget.Simulations(2000), ReuseTree = true });
            var s = new TicTacToeState();
            var r1 = agent.Search(s, 0, 1);
            Assert.Equal(0, r1.ReusedVisits);
            int mine = r1.BestAction;
            rules.Step(s, new[] { mine }, null);
            int reply = mine == 4 ? 0 : 4;
            rules.Step(s, new[] { reply }, null);
            Assert.True(agent.AdvanceRoot(0, mine));
            Assert.True(agent.AdvanceRoot(1, reply));
            var r2 = agent.Search(s, 0, 2);
            output.WriteLine($"reused visits = {r2.ReusedVisits}");
            Assert.True(r2.ReusedVisits > 0);
            Assert.Equal(r2.ReusedVisits - 1 + 2000, r2.Actions.Sum(a => a.Visits)); // ルートの展開に使った 1 回を除く
            // 再利用しない探索（AdvanceRoot を呼ばない）は新しい木になる
            var r3 = agent.Search(s, 0, 3);
            Assert.Equal(0, r3.ReusedVisits);
        }

        [Fact]
        public void DifficultyControlsMistakes()
        {
            var state = TicTacToeState.Parse("XX.OO....");
            int beginnerMisses = 0, hardMisses = 0;
            for (ulong seed = 0; seed < 40; seed++)
            {
                if (Ttt(Difficulty.Beginner.CreateConfig()).Search(state, 0, seed).BestAction != 2) beginnerMisses++;
                if (Ttt(Difficulty.Hard.CreateConfig()).Search(state, 0, seed).BestAction != 2) hardMisses++;
            }
            output.WriteLine($"misses: beginner {beginnerMisses}/40, hard {hardMisses}/40");
            Assert.Equal(0, hardMisses);
            Assert.True(beginnerMisses >= 4, $"{beginnerMisses}");
        }
    }
}
