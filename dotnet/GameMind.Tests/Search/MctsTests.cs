using System;
using System.Linq;
using GameMind.Samples.TestGames;
using Xunit;
using Xunit.Abstractions;

namespace GameMind.Tests.Search
{
    public class MctsTests
    {
        private readonly ITestOutputHelper output;

        public MctsTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        private static MctsAgent<TicTacToeState, int> TicTacToeAgent(int sims)
        {
            var rules = new TicTacToeRules();
            return new MctsAgent<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(sims) });
        }

        [Fact]
        public void FindsImmediateWin()
        {
            // X は 0,1 に置いている。2 に置けば勝ち。
            var state = TicTacToeState.Parse("XX.OO....");
            var result = TicTacToeAgent(400).Search(state, 0, seed: 1);
            Assert.Equal(2, result.BestAction);
            Assert.True(result.RootWinRate > 0.9f, $"win rate {result.RootWinRate}");
        }

        [Fact]
        public void BlocksOpponentWin()
        {
            // O の手番。X が 0,1 に置いているので 2 を塞ぐしかない。
            var state = TicTacToeState.Parse("XX..O....");
            Assert.Equal(1, state.Turn);
            var result = TicTacToeAgent(1000).Search(state, 1, seed: 2);
            Assert.Equal(2, result.BestAction);
        }

        [Fact]
        public void BeatsRandomPlayer()
        {
            var rules = new TicTacToeRules();
            var agent = TicTacToeAgent(300);
            var rng = new Xoshiro256(99);
            var legal = new ActionBuffer<int>();
            int wins = 0, draws = 0, losses = 0;
            const int games = 100;
            for (int g = 0; g < games; g++)
            {
                int aiSeat = g % 2;
                var s = new TicTacToeState();
                while (!rules.IsTerminal(s))
                {
                    int action;
                    if (s.Turn == aiSeat)
                    {
                        action = agent.Search(s, aiSeat, (ulong)(g * 1000 + s.Cells.Count(c => c != 0))).BestAction;
                    }
                    else
                    {
                        legal.Clear();
                        rules.GetLegalActions(s, s.Turn, legal);
                        action = legal[rng.NextInt(legal.Count)];
                    }
                    rules.Step(s, new[] { action }, rng);
                }
                if (s.Outcome == aiSeat) wins++;
                else if (s.Outcome == 2) draws++;
                else losses++;
            }
            output.WriteLine($"vs random: {wins} wins, {draws} draws, {losses} losses");
            // 元構想の基準：対ランダム勝率 95%（負けない率）。勝ち切る率も 80% 以上を求める。
            Assert.True(wins + draws >= 0.95 * games, $"wins={wins}, draws={draws}, losses={losses}");
            Assert.True(wins >= 0.8 * games, $"wins={wins}, draws={draws}, losses={losses}");
        }

        [Fact]
        public void SelfPlayIsAlwaysADraw()
        {
            var rules = new TicTacToeRules();
            var agent = TicTacToeAgent(3000);
            for (int g = 0; g < 6; g++)
            {
                var s = new TicTacToeState();
                int ply = 0;
                while (!rules.IsTerminal(s))
                {
                    int a = agent.Search(s, s.Turn, (ulong)(g * 100 + ply)).BestAction;
                    rules.Step(s, new[] { a }, null);
                    ply++;
                }
                Assert.True(s.Outcome == 2, $"game {g} ended with outcome {s.Outcome}: {s}");
            }
        }

        [Fact]
        public void SameSeedGivesSameResult()
        {
            var state = TicTacToeState.Parse("X...O....");
            var a = TicTacToeAgent(500).Search(state, 0, seed: 77);
            var b = TicTacToeAgent(500).Search(state, 0, seed: 77);
            Assert.Equal(a.BestAction, b.BestAction);
            Assert.Equal(a.Actions.Select(x => x.Visits), b.Actions.Select(x => x.Visits));
            Assert.Equal(a.RootValues, b.RootValues);
        }

        [Fact]
        public void ResultContainsExplanationStatistics()
        {
            var state = new TicTacToeState();
            var r = TicTacToeAgent(800).Search(state, 0, seed: 5);
            Assert.Equal(800, r.Simulations);
            Assert.True(r.HasAction);
            Assert.Equal(9, r.Actions.Count);
            Assert.Equal(799, r.Actions.Sum(a => a.Visits)); // 1 回目はルートの展開に使われる
            Assert.InRange(r.Actions.Sum(a => a.Prior), 0.999f, 1.001f);
            Assert.True(r.PrincipalVariation.Count >= 2);
            Assert.Equal(0, r.PrincipalVariation[0].Player);
            Assert.Equal(r.BestAction, r.PrincipalVariation[0].Action);
            Assert.Equal(1, r.PrincipalVariation[1].Player);
        }

        [Fact]
        public void TimeBudgetStops()
        {
            var agent = TicTacToeAgent(1);
            agent.Config.Budget = SearchBudget.Milliseconds(30);
            var r = agent.Search(new TicTacToeState(), 0, 1);
            Assert.True(r.Simulations > 1);
            Assert.InRange(r.ElapsedMilliseconds, 0, 500);
        }

        [Fact]
        public void DirichletNoiseKeepsPriorsNormalized()
        {
            var agent = TicTacToeAgent(200);
            agent.Config.DirichletFraction = 0.25f;
            var r = agent.Search(new TicTacToeState(), 0, 3);
            Assert.InRange(r.Actions.Sum(a => a.Prior), 0.999f, 1.001f);
            Assert.True(r.Actions.Select(a => a.Prior).Distinct().Count() > 1);
        }

        [Fact]
        public void SimultaneousMovesAvoidDominatedAction()
        {
            // 囚人のジレンマ：どちらのプレイヤーにとっても「裏切る（1）」が支配戦略
            var p0 = new float[,] { { 0.3f, -1f }, { 1f, -0.5f } };
            var p1 = new float[,] { { 0.3f, 1f }, { -1f, -0.5f } };
            var rules = new MatrixGameRules(p0, p1);
            // Decoupled PUCT は相手の方策が動くため収束が遅い（M2 の Regret Matching で改善予定）。十分な回数で確認する。
            var agent = new MctsAgent<MatrixGameState, int>(rules, new UniformEvaluator<MatrixGameState, int>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(20000) });
            var r = agent.Search(new MatrixGameState(), 0, 1);
            Assert.Equal(1, r.BestAction);
            Assert.Equal(2, r.RootPolicies.Count);
            var opponent = r.RootPolicies.First(p => p.Player == 1);
            Assert.Equal(1, opponent.Actions[0].Action);
        }

        [Fact]
        public void RockPaperScissorsSpreadsVisits()
        {
            var rules = MatrixGameRules.RockPaperScissors();
            var agent = new MctsAgent<MatrixGameState, int>(rules, new UniformEvaluator<MatrixGameState, int>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(3000) });
            var r = agent.Search(new MatrixGameState(), 0, 1);
            var d = r.RootPolicies.First(p => p.Player == 0).VisitDistribution();
            output.WriteLine("RPS visits: " + string.Join(", ", d.Select(x => x.ToString("F3"))));
            Assert.All(d, x => Assert.InRange(x, 0.1f, 0.6f));
        }

        [Fact]
        public void HiddenInformationIsNotPeeked()
        {
            var rules = new GuessCardRules();
            var agent = new MctsAgent<GuessCardState, int>(rules, new UniformEvaluator<GuessCardState, int>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(4000) });
            for (int card = 0; card < 2; card++)
            {
                // 実際のカードがどちらでも、見えない子は降りるのが正しい
                var r = agent.Search(new GuessCardState { Card = card }, 1, (ulong)card + 10);
                Assert.Equal(GuessCardRules.Fold, r.BestAction);
            }
        }

        [Fact]
        public void PeekingSearchWouldGuess()
        {
            // 対照実験：決定化を無効にする（カードを見てしまう）と、当てに行ってしまうことを確認する
            var rules = new PeekingGuessCardRules();
            var agent = new MctsAgent<GuessCardState, int>(rules, new UniformEvaluator<GuessCardState, int>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(2000) });
            var r = agent.Search(new GuessCardState { Card = 1 }, 1, 3);
            Assert.Equal(1, r.BestAction);
        }

        [Fact]
        public void TerminalRootThrows()
        {
            var agent = TicTacToeAgent(10);
            Assert.Throws<InvalidOperationException>(() => agent.Search(TicTacToeState.Parse("XXXOO...."), 1, 0));
        }

        private sealed class PeekingGuessCardRules : IGameRules<GuessCardState, int>
        {
            private readonly GuessCardRules inner = new GuessCardRules();
            public int PlayerCount => 2;
            public GuessCardState Clone(GuessCardState s) => inner.Clone(s);
            public void GetActivePlayers(GuessCardState s, ActionBuffer<int> r) => inner.GetActivePlayers(s, r);
            public void GetLegalActions(GuessCardState s, int p, ActionBuffer<int> r) => inner.GetLegalActions(s, p, r);
            public void Step(GuessCardState s, ReadOnlySpan<int> a, IRng rng) => inner.Step(s, a, rng);
            public bool IsTerminal(GuessCardState s) => inner.IsTerminal(s);
            public void GetReturns(GuessCardState s, Span<float> r) => inner.GetReturns(s, r);
            public GuessCardState Determinize(GuessCardState s, int observer, IRng rng) => inner.Clone(s);
        }
    }
}
