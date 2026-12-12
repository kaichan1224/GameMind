using System;
using System.Linq;
using System.Threading.Tasks;
using GameMind.Llm;
using GameMind.Samples.TestGames;
using Xunit;

namespace GameMind.Tests.Search
{
    /// <summary>コード点検（M1・M2・L1〜L5・L8）で直した探索の不具合の回帰テスト。</summary>
    public class SearchRobustnessTests
    {
        // ---------------- テスト用のルール ----------------

        /// <summary>毎手コインを投げ、表なら終わる 1 人ゲーム（手は 1 つだけ。同じ手順でも終わるかどうかが乱数で変わる）。</summary>
        private sealed class CoinState
        {
            public int Steps;
            public bool Done;
        }

        private sealed class CoinRules : IGameRules<CoinState, int>
        {
            public int PlayerCount => 1;
            public CoinState Clone(CoinState s) => new CoinState { Steps = s.Steps, Done = s.Done };
            public void GetActivePlayers(CoinState s, ActionBuffer<int> r) => r.Add(0);
            public void GetLegalActions(CoinState s, int p, ActionBuffer<int> r) => r.Add(0);
            public void Step(CoinState s, ReadOnlySpan<int> a, IRng rng)
            {
                s.Steps++;
                if (rng.NextInt(2) == 0 || s.Steps >= 6) s.Done = true;
            }
            public bool IsTerminal(CoinState s) => s.Done;
            public void GetReturns(CoinState s, Span<float> r) => r[0] = s.Done ? 0.5f : 0f;
            public CoinState Determinize(CoinState s, int observer, IRng rng) => Clone(s);
        }

        /// <summary>三目並べだが、合法手を 1 つも返さない（ルールの誤りの例）。</summary>
        private sealed class NoMovesRules : IGameRules<TicTacToeState, int>
        {
            private readonly TicTacToeRules inner = new TicTacToeRules();
            public int PlayerCount => 2;
            public TicTacToeState Clone(TicTacToeState s) => inner.Clone(s);
            public void GetActivePlayers(TicTacToeState s, ActionBuffer<int> r) => inner.GetActivePlayers(s, r);
            public void GetLegalActions(TicTacToeState s, int p, ActionBuffer<int> r) { }
            public void Step(TicTacToeState s, ReadOnlySpan<int> a, IRng rng) => inner.Step(s, a, rng);
            public bool IsTerminal(TicTacToeState s) => inner.IsTerminal(s);
            public void GetReturns(TicTacToeState s, Span<float> r) => inner.GetReturns(s, r);
            public TicTacToeState Determinize(TicTacToeState s, int observer, IRng rng) => inner.Determinize(s, observer, rng);
        }

        private static MctsAgent<TicTacToeState, int> TicTacToeAgent(SearchConfig config)
        {
            var rules = new TicTacToeRules();
            return new MctsAgent<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules), config);
        }

        // ---------------- M1：デコレータが拡張インターフェースを隠さない ----------------

        [Fact]
        public void AdvisedRulesExposeTheInnerRuleExtensions()
        {
            var ttt = new AdvisedRules<TicTacToeState, int>(new TicTacToeRules(), new LlmAdviceStore<TicTacToeState, int>(s => 0UL));
            Assert.NotNull(RuleExtensions.Find<IStateHasher<TicTacToeState>>(ttt));
            Assert.Same(ttt, RuleExtensions.Find<IActionSampler<TicTacToeState, int>>(ttt)); // 自分で実装した拡張が優先

            var dice = new AdvisedRules<DiceGambleState, int>(new DiceGambleRules(), new LlmAdviceStore<DiceGambleState, int>(s => 0UL));
            Assert.NotNull(RuleExtensions.Find<IChanceOutcomes<DiceGambleState, int>>(dice));
            Assert.Null(RuleExtensions.Find<IStateHasher<DiceGambleState>>(dice));
        }

        [Fact]
        public void GraphSearchWorksThroughAdvisedRules()
        {
            var inner = new TicTacToeRules();
            var advised = new AdvisedRules<TicTacToeState, int>(inner, new LlmAdviceStore<TicTacToeState, int>(inner.Hash));
            var config = new SearchConfig { Budget = SearchBudget.Simulations(3000), UseGraph = true };
            var plain = new MctsAgent<TicTacToeState, int>(inner, new RolloutEvaluator<TicTacToeState, int>(inner), config.Clone());
            var wrapped = new MctsAgent<TicTacToeState, int>(advised, new RolloutEvaluator<TicTacToeState, int>(advised), config.Clone());
            // 置換表が効けば、包んでも包まなくても同じ探索になる（以前は包むとグラフ探索が黙って無効になり、ノード数が増えた）
            Assert.Equal(plain.Search(new TicTacToeState(), 0, 5).NodeCount, wrapped.Search(new TicTacToeState(), 0, 5).NodeCount);
        }

        // ---------------- M2：ルート並列の統合 ----------------

        [Fact]
        public void RootParallelKeepsProofs()
        {
            var rules = new TicTacToeRules();
            var root = ParallelMcts.Root<TicTacToeState, int>(rules, _ => new RolloutEvaluator<TicTacToeState, int>(rules), 4,
                new SearchConfig { Budget = SearchBudget.Simulations(4000), UseSolver = true });
            var r = root.Search(TicTacToeState.Parse("XX.OO...."), 0, 3);
            Assert.True(r.IsProven);
            Assert.Equal(2, r.BestAction);
            Assert.Equal(ProofStatus.Win, r.Actions.First(a => a.Action == 2).Proof);
        }

        [Fact]
        public void RootParallelAppliesMistakeRate()
        {
            var rules = new TicTacToeRules();
            var root = ParallelMcts.Root<TicTacToeState, int>(rules, _ => new RolloutEvaluator<TicTacToeState, int>(rules), 4,
                new SearchConfig { Budget = SearchBudget.Simulations(4000), MistakeRate = 1f });
            var r = root.Search(new TicTacToeState(), 0, 3);
            // 意図的なミスが必ず起きる設定なので、最多訪問の手以外を選ぶ（以前は統合で最多訪問に選び直されていた）
            Assert.NotEqual(r.Actions[0].Action, r.BestAction);
        }

        // ---------------- L1：小さな温度 ----------------

        [Fact]
        public void TinyFinalTemperaturePicksTheMostVisitedMove()
        {
            var agent = TicTacToeAgent(new SearchConfig { Budget = SearchBudget.Simulations(20000), FinalTemperature = 0.01f });
            var r = agent.Search(new TicTacToeState(), 0, 11);
            Assert.True(r.Actions[0].Visits > 1200);
            Assert.Equal(r.Actions[0].Action, r.BestAction);
        }

        // ---------------- L2：木の再利用とルートの雑音 ----------------

        [Fact]
        public void ReusedRootGetsDirichletNoise()
        {
            var rules = new TicTacToeRules();
            var agent = new MctsAgent<TicTacToeState, int>(rules, new UniformEvaluator<TicTacToeState, int>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(2000), ReuseTree = true, DirichletFraction = 0.25f });
            var s = new TicTacToeState();
            var first = agent.Search(s, 0, 1);
            Assert.True(agent.AdvanceRoot(0, first.BestAction));
            rules.Step(s, new[] { first.BestAction }, null);
            var second = agent.Search(s, 1, 2);
            Assert.True(second.ReusedVisits > 0);
            // 一様な事前確率に雑音が混ざっていれば値がばらつく（以前は再利用したルートに雑音が入らず、すべて同じだった）
            Assert.True(second.Actions.Max(a => a.Prior) - second.Actions.Min(a => a.Prior) > 1e-3f);
        }

        // ---------------- L3：Solver の前提の検査 ----------------

        [Fact]
        public void SolverRejectsGamesWhereChanceDecidesTermination()
        {
            // 検査はベストエフォート：証明の伝播で根が先に確定すると、食い違う局面に出会う前に探索が止まる。
            // 乱数の順番はシードで決まるので、いくつかのシードのうち出会うものでは必ず止まることを確かめる
            var rules = new CoinRules();
            int detected = 0;
            for (ulong seed = 1; seed <= 10; seed++)
            {
                var agent = new MctsAgent<CoinState, int>(rules, new UniformEvaluator<CoinState, int>(rules),
                    new SearchConfig { Budget = SearchBudget.Simulations(2000), UseSolver = true, StopWhenProven = false });
                try
                {
                    agent.Search(new CoinState(), 0, seed);
                }
                catch (InvalidOperationException e)
                {
                    Assert.Contains("deterministic", e.Message);
                    detected++;
                }
            }
            Assert.True(detected > 0, "the solver never noticed that chance decides termination");
        }

        [Fact]
        public void SearchWithoutSolverStillHandlesChanceTermination()
        {
            var rules = new CoinRules();
            var agent = new MctsAgent<CoinState, int>(rules, new UniformEvaluator<CoinState, int>(rules), new SearchConfig { Budget = SearchBudget.Simulations(2000) });
            Assert.Equal(2000, agent.Search(new CoinState(), 0, 1).Simulations);
        }

        // ---------------- L4：ツリー並列で効かない設定 ----------------

        [Fact]
        public void TreeParallelReportsIgnoredSettings()
        {
            var rules = new TicTacToeRules();
            var plain = ParallelMcts.Tree<TicTacToeState, int>(rules, _ => new UniformEvaluator<TicTacToeState, int>(rules), 2, new SearchConfig());
            Assert.Empty(plain.IgnoredSettings);
            var fancy = ParallelMcts.Tree<TicTacToeState, int>(rules, _ => new UniformEvaluator<TicTacToeState, int>(rules), 2,
                new SearchConfig { UseGumbel = true, DirichletFraction = 0.25f, MistakeRate = 0.1f });
            Assert.Equal(new[] { "UseGumbel", "DirichletFraction", "MistakeRate" }, fancy.IgnoredSettings);
        }

        // ---------------- L5：合法手のないプレイヤー ----------------

        [Fact]
        public void ActivePlayerWithoutLegalActionsGivesAClearError()
        {
            var rules = new NoMovesRules();
            var agent = new MctsAgent<TicTacToeState, int>(rules, new UniformEvaluator<TicTacToeState, int>(rules), new SearchConfig { Budget = SearchBudget.Simulations(10) });
            var e = Assert.Throws<InvalidOperationException>(() => agent.Search(new TicTacToeState(), 0, 1));
            Assert.Contains("no legal actions", e.Message);
        }

        // ---------------- L8：探索の打ち切り ----------------

        [Fact]
        public void RequestStopEndsALongSearchEarly()
        {
            var agent = TicTacToeAgent(new SearchConfig { Budget = SearchBudget.Simulations(50_000_000) });
            var task = Task.Run(() => agent.Search(new TicTacToeState(), 0, 1));
            Task.Delay(100).Wait();
            agent.RequestStop();
            Assert.True(task.Wait(TimeSpan.FromSeconds(20)), "search did not stop");
            Assert.InRange(task.Result.Simulations, 1, 49_999_999);
            // 次の探索は打ち切りの指示を引き継がない
            var next = TicTacToeAgent(new SearchConfig { Budget = SearchBudget.Simulations(100) });
            next.RequestStop();
            Assert.Equal(100, next.Search(new TicTacToeState(), 0, 2).Simulations);
        }
    }
}
