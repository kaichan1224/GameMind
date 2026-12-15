using System;
using GameMind.Samples.TestGames;
using Xunit;

namespace GameMind.Tests.Search
{
    public class BeamSearchTests
    {
        /// <summary>
        /// 1 人用の 3 段の二択。評価器は目先の点数が高い方へ誘う（0 を選ぶと最初は 0.8 だが、行き着く先は 0.2 まで）。
        /// 最適は 1 → 1 → 1（1.0）。貪欲法（幅 1）は 0 を選び、幅 2 のビームサーチは 1 を選ぶ。
        /// </summary>
        private sealed class TrapState
        {
            public int Depth;
            public int Code;
        }

        private sealed class TrapRules : IGameRules<TrapState, int>
        {
            // 葉（3 ビット）の結果
            private static readonly float[] Leaf = { 0.1f, 0.0f, 0.2f, 0.1f, 0.0f, 0.0f, 0.0f, 1.0f };

            public int PlayerCount => 1;

            public TrapState Clone(TrapState s) => new TrapState { Depth = s.Depth, Code = s.Code };

            public void GetActivePlayers(TrapState s, ActionBuffer<int> result)
            {
                if (!IsTerminal(s)) result.Add(0);
            }

            public void GetLegalActions(TrapState s, int player, ActionBuffer<int> result)
            {
                result.Add(0);
                result.Add(1);
            }

            public void Step(TrapState s, ReadOnlySpan<int> joint, IRng rng)
            {
                s.Code = s.Code * 2 + joint[0];
                s.Depth++;
            }

            public bool IsTerminal(TrapState s) => s.Depth >= 3;

            public void GetReturns(TrapState s, Span<float> result) => result[0] = IsTerminal(s) ? Leaf[s.Code] : 0f;

            public TrapState Determinize(TrapState s, int observer, IRng rng) => Clone(s);
        }

        private sealed class TrapEvaluator : IEvaluator<TrapState, int>
        {
            public void Evaluate(TrapState s, EvaluationContext<int> context, IRng rng)
            {
                float v = 0f;
                if (s.Depth == 1) v = s.Code == 0 ? 0.8f : 0.1f;
                else if (s.Depth == 2) v = s.Code == 0 ? 0.6f : s.Code == 1 ? 0.7f : s.Code == 2 ? 0.3f : 0.75f;
                context.Values[0] = v;
            }
        }

        /// <summary>価値はいつも 0（終局の結果だけで判断させる）。</summary>
        private sealed class ZeroEvaluator<TState> : IEvaluator<TState, int>
        {
            public void Evaluate(TState state, EvaluationContext<int> context, IRng rng)
            {
            }
        }

        [Fact]
        public void BeamEscapesATrapThatGreedyFallsInto()
        {
            var rules = new TrapRules();
            var greedy = new BeamSearchAgent<TrapState, int>(rules, new TrapEvaluator(), new BeamSearchConfig { Width = 1, Depth = 3 });
            var beam = new BeamSearchAgent<TrapState, int>(rules, new TrapEvaluator(), new BeamSearchConfig { Width = 2, Depth = 3 });
            var g = greedy.Search(new TrapState(), 0, 1);
            var b = beam.Search(new TrapState(), 0, 1);
            Assert.Equal(0, g.BestAction);
            Assert.Equal(1, b.BestAction);
            Assert.Equal(3, b.PrincipalVariation.Count);
            foreach (var step in b.PrincipalVariation) Assert.Equal(1, step.Action);
            Assert.Equal(1.0f, b.Actions[0].MeanValue);
            Assert.Equal(1, b.Actions[0].Action);
            Assert.True(b.Simulations > 0);
        }

        [Fact]
        public void FindsImmediateWinAndBlocksWithGreedyOpponent()
        {
            var rules = new TicTacToeRules();
            ISearchAgent<TicTacToeState, int> agent = new BeamSearchAgent<TicTacToeState, int>(rules, new ZeroEvaluator<TicTacToeState>(),
                new BeamSearchConfig { Width = 9, Depth = 2, Opponents = BeamOpponentModel.Greedy });
            Assert.Equal(2, agent.Search(TicTacToeState.Parse("XX.OO...."), 0, 1).BestAction);
            // O の手番：2 を塞がないと、貪欲な相手（X）が次に勝つ
            Assert.Equal(2, agent.Search(TicTacToeState.Parse("XX..O...."), 1, 1).BestAction);
        }

        [Fact]
        public void IsDeterministicAndLeavesTheRootUnchanged()
        {
            var rules = new TicTacToeRules();
            var agent = new BeamSearchAgent<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules), new BeamSearchConfig { Width = 4, Depth = 3 });
            var root = TicTacToeState.Parse("X...O....");
            string before = root.ToString();
            var a = agent.Search(root, 0, 42);
            var b = agent.Search(root, 0, 42);
            Assert.Equal(before, root.ToString());
            Assert.Equal(a.BestAction, b.BestAction);
            Assert.Equal(a.Simulations, b.Simulations);
            Assert.Equal(7, a.Actions.Count);
        }

        [Fact]
        public void ReportsNoActionWhenNotOnTurn()
        {
            var rules = new TicTacToeRules();
            var agent = new BeamSearchAgent<TicTacToeState, int>(rules, new ZeroEvaluator<TicTacToeState>());
            var r = agent.Search(TicTacToeState.Parse("X........"), 0, 1);
            Assert.False(r.HasAction);
            Assert.Empty(r.Actions);
        }

        [Fact]
        public void MctsAgentIsASearchAgent()
        {
            var rules = new TicTacToeRules();
            ISearchAgent<TicTacToeState, int> mcts = new MctsAgent<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(200) });
            Assert.Equal(2, mcts.Search(TicTacToeState.Parse("XX.OO...."), 0, 1).BestAction);
        }
    }
}
