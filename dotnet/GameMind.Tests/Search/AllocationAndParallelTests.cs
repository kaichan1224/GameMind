using System;
using System.Linq;
using GameMind.Samples.Gomoku;
using GameMind.Samples.TestGames;
using Xunit;
using Xunit.Abstractions;

namespace GameMind.Tests.Search
{
    /// <summary>
    /// 利用者の Clone を割り当てなしにするためのテスト用ルール：状態を固定個のリングから貸し出す。
    /// 探索はシミュレーションごとに 1 つ（決定化）しか生きた複製を持たないので、リングを使い回してよい。
    /// BeginSearch がルートを保持するための複製は、<see cref="Arm"/> の前なので通常どおり新しく作る。
    /// </summary>
    public struct PooledTicTacToeRules : IGameRules<TicTacToeState, int>, IStateHasher<TicTacToeState>
    {
        private readonly TicTacToeState[] pool;
        private readonly int[] next;
        private readonly TicTacToeRules inner;

        public PooledTicTacToeRules(int size)
        {
            pool = new TicTacToeState[size];
            for (int i = 0; i < size; i++) pool[i] = new TicTacToeState();
            next = new int[2];
            inner = new TicTacToeRules();
        }

        public int PlayerCount => 2;

        /// <summary>これ以降の Clone をリングから貸し出す（それまでは新しく作る）。</summary>
        public void Arm() => next[1] = 1;

        /// <summary>貸し出しをやめる（BeginSearch のルートの複製を通常どおり新しく作るため）。</summary>
        public void Disarm() => next[1] = 0;

        public TicTacToeState Clone(TicTacToeState s)
        {
            if (next[1] == 0) return s.Copy();
            var c = pool[next[0]];
            next[0] = (next[0] + 1) % pool.Length;
            Buffer.BlockCopy(s.Cells, 0, c.Cells, 0, 9);
            c.Turn = s.Turn;
            c.Outcome = s.Outcome;
            return c;
        }

        public void GetActivePlayers(TicTacToeState s, ActionBuffer<int> r) => inner.GetActivePlayers(s, r);
        public void GetLegalActions(TicTacToeState s, int p, ActionBuffer<int> r) => inner.GetLegalActions(s, p, r);
        public void Step(TicTacToeState s, ReadOnlySpan<int> a, IRng rng) => inner.Step(s, a, rng);
        public bool IsTerminal(TicTacToeState s) => inner.IsTerminal(s);
        public void GetReturns(TicTacToeState s, Span<float> r) => inner.GetReturns(s, r);
        public TicTacToeState Determinize(TicTacToeState s, int observer, IRng rng) => Clone(s);
        public ulong Hash(TicTacToeState s) => inner.Hash(s);
    }

    /// <summary>同時手番（Regret Matching）用の、割り当てなしの行列ゲーム。</summary>
    public struct PooledMatrixRules : IGameRules<MatrixGameState, int>
    {
        private readonly MatrixGameState[] pool;
        private readonly int[] next;
        private readonly MatrixGameRules inner;

        public PooledMatrixRules(MatrixGameRules inner, int size)
        {
            this.inner = inner;
            pool = new MatrixGameState[size];
            for (int i = 0; i < size; i++) pool[i] = new MatrixGameState();
            next = new int[2];
        }

        public int PlayerCount => 2;

        public void Arm() => next[1] = 1;

        /// <summary>貸し出しをやめる（BeginSearch のルートの複製を通常どおり新しく作るため）。</summary>
        public void Disarm() => next[1] = 0;

        public MatrixGameState Clone(MatrixGameState s)
        {
            if (next[1] == 0) return new MatrixGameState { Action0 = s.Action0, Action1 = s.Action1 };
            var c = pool[next[0]];
            next[0] = (next[0] + 1) % pool.Length;
            c.Action0 = s.Action0;
            c.Action1 = s.Action1;
            return c;
        }

        public void GetActivePlayers(MatrixGameState s, ActionBuffer<int> r) => inner.GetActivePlayers(s, r);
        public void GetLegalActions(MatrixGameState s, int p, ActionBuffer<int> r) => inner.GetLegalActions(s, p, r);
        public void Step(MatrixGameState s, ReadOnlySpan<int> a, IRng rng) => inner.Step(s, a, rng);
        public bool IsTerminal(MatrixGameState s) => inner.IsTerminal(s);
        public void GetReturns(MatrixGameState s, Span<float> r) => inner.GetReturns(s, r);
        public MatrixGameState Determinize(MatrixGameState s, int observer, IRng rng) => Clone(s);
    }

    [Collection(TimingCollection.Name)]
    public class AllocationAndParallelTests
    {
        private readonly ITestOutputHelper output;

        public AllocationAndParallelTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        private static long MeasureRun<TAction>(Func<SearchSession<TAction>> begin, Action arm, Action disarm, int sims)
        {
            // 1 回目：プールや辞書を必要な大きさまで育て、JIT も済ませる
            var warm = begin();
            arm();
            while (!warm.IsComplete) warm.Run(sims);
            // 2 回目：同じ大きさの探索の Run だけを測る（BeginSearch と GetResult の割り当ては対象外）。
            // BeginSearch が保持するルートの複製はリングから借りない（借りると探索中に上書きされ、ルートの局面が変わってしまう）
            disarm();
            var session = begin();
            arm();
            long before = GC.GetAllocatedBytesForCurrentThread();
            session.Run(sims);
            long after = GC.GetAllocatedBytesForCurrentThread();
            return after - before;
        }

        public static TheoryData<string> Configs => new TheoryData<string> { "default", "gumbel", "solver+graph", "lcb+widening", "reuse-off" };

        [Theory]
        [MemberData(nameof(Configs))]
        public void SearchLoopDoesNotAllocate(string name)
        {
            var config = new SearchConfig { Budget = SearchBudget.Simulations(3000) };
            switch (name)
            {
                case "gumbel": config.UseGumbel = true; break;
                case "solver+graph": config.UseSolver = true; config.UseGraph = true; config.StableLegalActions = true; config.StopWhenProven = false; break;
                case "lcb+widening": config.FinalSelection = FinalActionSelection.Lcb; config.ProgressiveWidening = true; break;
            }
            var rules = new PooledTicTacToeRules(8);
            var eval = new RolloutEvaluator<TicTacToeState, int>(rules);
            var mcts = new Mcts<TicTacToeState, int, PooledTicTacToeRules, RolloutEvaluator<TicTacToeState, int>>(rules, eval, config);
            var root = new TicTacToeState();
            long bytes = MeasureRun(() => mcts.BeginSearch(root, 0, 1), rules.Arm, rules.Disarm, 3000);
            output.WriteLine($"{name}: {bytes} bytes allocated in 3000 simulations");
            Assert.Equal(0, bytes);
        }

        [Fact]
        public void SimultaneousRegretMatchingDoesNotAllocate()
        {
            var rules = new PooledMatrixRules(MatrixGameRules.RockPaperScissors(), 8);
            var eval = new UniformEvaluator<MatrixGameState, int>(rules);
            var mcts = new Mcts<MatrixGameState, int, PooledMatrixRules, UniformEvaluator<MatrixGameState, int>>(rules, eval,
                new SearchConfig { Budget = SearchBudget.Simulations(5000) });
            long bytes = MeasureRun(() => mcts.BeginSearch(new MatrixGameState(), 0, 1), rules.Arm, rules.Disarm, 5000);
            output.WriteLine($"regret matching: {bytes} bytes");
            Assert.Equal(0, bytes);
        }

        // ---------------- 並列探索 ----------------

        private static GomokuState Opening()
        {
            var rules = new GomokuRules();
            var s = new GomokuState();
            foreach (int m in new[] { 112, 113, 97, 128, 98 }) rules.Step(s, new[] { m }, null);
            return s;
        }

        private static SearchConfig GomokuConfig(SearchBudget budget) => new SearchConfig
        {
            Budget = budget,
            StableLegalActions = true,
            MaxNodes = 1 << 15,
            MaxEdges = 1 << 23, // 約 220 手 × 3 万ノード。プールが尽きると展開が止まり速度を正しく測れない
        };

        // 速度の判定は共有ランナーでぶれるので計測扱い（CI では除外、手元で dotnet test --filter Category=Perf）
        [Fact]
        [Trait("Category", "Perf")]
        public void TreeParallelScalesWithCores()
        {
            int cores = Environment.ProcessorCount;
            int threads = Math.Min(4, cores);
            var rules = new GomokuRules();
            var root = Opening();
            var budget = SearchBudget.Simulations(20000);
            var single = new TreeParallelMcts<GomokuState, int, GomokuRules, GomokuEvaluator>(rules, new[] { new GomokuEvaluator() }, GomokuConfig(budget));
            var multi = new TreeParallelMcts<GomokuState, int, GomokuRules, GomokuEvaluator>(rules,
                Enumerable.Range(0, threads).Select(_ => new GomokuEvaluator()).ToArray(), GomokuConfig(budget));
            single.Search(root, root.Turn, 1); // JIT
            multi.Search(root, root.Turn, 1);
            var r1 = single.Search(root, root.Turn, 2);
            var rn = multi.Search(root, root.Turn, 2);
            Assert.False(single.PoolExhausted);
            Assert.False(multi.PoolExhausted);
            double speedup = r1.ElapsedMilliseconds / rn.ElapsedMilliseconds;
            output.WriteLine($"cores={cores} threads={threads}: 1 thread {r1.ElapsedMilliseconds:F0} ms, {threads} threads {rn.ElapsedMilliseconds:F0} ms for 20000 sims, speedup {speedup:F2}x");
            if (threads >= 4) Assert.True(speedup >= 2.0, $"speedup {speedup:F2}x with {threads} threads");
            else if (threads >= 2) Assert.True(speedup >= 1.3, $"speedup {speedup:F2}x with {threads} threads");
        }

        [Fact]
        public void TreeParallelIsAsStrongAsSequential()
        {
            var rules = new TicTacToeRules();
            var tree = new TreeParallelMcts<TicTacToeState, int, TicTacToeRules, RolloutEvaluator<TicTacToeState, int>>(rules,
                Enumerable.Range(0, 4).Select(_ => new RolloutEvaluator<TicTacToeState, int>(rules)).ToArray(),
                new SearchConfig { Budget = SearchBudget.Simulations(2000), MaxNodes = 1 << 16 });
            Assert.Equal(2, tree.Search(TicTacToeState.Parse("XX.OO...."), 0, 1).BestAction);
            Assert.Equal(2, tree.Search(TicTacToeState.Parse("XX..O...."), 1, 1).BestAction);
            // 自己対戦は引き分け。ツリー並列はスレッドの順序で読みが変わるので、逐次版の自己対戦テスト（3,000 回）より多めに読ませる
            // （2,000 回では 8 回に 1 回ほど悪手が出て、CI で不安定だった）
            tree.Config.Budget = SearchBudget.Simulations(6000);
            for (int g = 0; g < 3; g++)
            {
                var s = new TicTacToeState();
                while (!rules.IsTerminal(s)) rules.Step(s, new[] { tree.Search(s, s.Turn, (ulong)(g * 10 + s.Turn)).BestAction }, null);
                Assert.Equal(2, s.Outcome);
            }
        }

        [Fact]
        public void TreeParallelSurvivesPoolExhaustion()
        {
            var rules = new TicTacToeRules();
            var tree = new TreeParallelMcts<TicTacToeState, int, TicTacToeRules, RolloutEvaluator<TicTacToeState, int>>(rules,
                Enumerable.Range(0, 4).Select(_ => new RolloutEvaluator<TicTacToeState, int>(rules)).ToArray(),
                new SearchConfig { Budget = SearchBudget.Simulations(5000), MaxNodes = 16, MaxEdges = 24 });
            var r = tree.Search(TicTacToeState.Parse("XX.OO...."), 0, 1);
            Assert.Equal(5000, r.Simulations);
            Assert.Equal(2, r.BestAction);
            Assert.True(tree.PoolExhausted);
        }

        /// <summary>価値に NaN を返す評価器（発散したネットの代わり）。</summary>
        private sealed class NanEvaluator : IEvaluator<TicTacToeState, int>
        {
            public void Evaluate(TicTacToeState state, EvaluationContext<int> context, IRng rng)
            {
                context.PriorsWritten = false;
                for (int i = 0; i < context.Values.Length; i++) context.Values[i] = float.NaN;
            }
        }

        [Fact]
        public void TreeParallelFinishesWhenValuesBecomeNaN()
        {
            // 以前は値の和が NaN になると、float の CAS ループ（NaN != NaN）が抜けられず探索が戻らなかった
            var rules = new TicTacToeRules();
            var tree = new TreeParallelMcts<TicTacToeState, int, TicTacToeRules, NanEvaluator>(rules,
                Enumerable.Range(0, 4).Select(_ => new NanEvaluator()).ToArray(),
                new SearchConfig { Budget = SearchBudget.Simulations(2000) });
            var task = System.Threading.Tasks.Task.Run(() => tree.Search(new TicTacToeState(), 0, 1));
            Assert.True(task.Wait(TimeSpan.FromSeconds(30)), "tree-parallel search did not finish with NaN values");
            Assert.Equal(2000, task.Result.Simulations);
        }

        [Fact]
        public void RootParallelMergesAndIsDeterministic()
        {
            var rules = new GuessCardRules();
            var root = ParallelMcts.Root<GuessCardState, int>(rules, _ => new UniformEvaluator<GuessCardState, int>(rules), 4,
                new SearchConfig { Budget = SearchBudget.Simulations(4000) });
            var a = root.Search(new GuessCardState { Card = 1 }, 1, 7);
            var b = root.Search(new GuessCardState { Card = 1 }, 1, 7);
            Assert.Equal(GuessCardRules.Fold, a.BestAction);
            Assert.Equal(4000, a.Simulations);
            Assert.Equal(a.Actions.Select(x => x.Visits), b.Actions.Select(x => x.Visits));
            Assert.Equal(4000 - 4, a.Actions.Sum(x => x.Visits)); // 各スレッドのルート展開の 1 回を除く
        }

        [Fact]
        public void RootParallelSupportsSimultaneousMoves()
        {
            var rules = MatrixGameRules.RockPaperScissors();
            var root = ParallelMcts.Root<MatrixGameState, int>(rules, _ => new UniformEvaluator<MatrixGameState, int>(rules), 4,
                new SearchConfig { Budget = SearchBudget.Simulations(20000) });
            var r = root.Search(new MatrixGameState(), 0, 1);
            Assert.Equal(2, r.RootPolicies.Count);
            Assert.All(r.Actions, x => Assert.InRange(x.ImprovedPolicy, 0.28f, 0.39f));
        }
    }
}
