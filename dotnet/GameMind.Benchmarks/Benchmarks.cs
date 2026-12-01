using System;
using System.Linq;
using BenchmarkDotNet.Attributes;
using GameMind.Samples.CommandBattle;
using GameMind.Samples.Gomoku;
using GameMind.Samples.Poker;
using GameMind.Samples.TestGames;

namespace GameMind.Benchmarks
{
    /// <summary>
    /// 型引数に渡すための struct 版ルール。sealed クラスのルールをフィールドに持つだけだが、struct なので
    /// Mcts のジェネリックコードが型ごとに特殊化され、ルールの呼び出しが直接呼び出し（インライン化可）になる。
    /// </summary>
    public struct GomokuRulesStruct : IGameRules<GomokuState, int>, IStateHasher<GomokuState>, ISolverHints<GomokuState, int>
    {
        private readonly GomokuRules r;
        public GomokuRulesStruct(GomokuRules r) { this.r = r; }
        public int PlayerCount => 2;
        public GomokuState Clone(GomokuState s) => s.Copy();
        public void GetActivePlayers(GomokuState s, ActionBuffer<int> result) => r.GetActivePlayers(s, result);
        public void GetLegalActions(GomokuState s, int p, ActionBuffer<int> result) => r.GetLegalActions(s, p, result);
        public void Step(GomokuState s, ReadOnlySpan<int> a, IRng rng) => r.Step(s, a, rng);
        public bool IsTerminal(GomokuState s) => s.Winner >= 0;
        public void GetReturns(GomokuState s, Span<float> result) => r.GetReturns(s, result);
        public GomokuState Determinize(GomokuState s, int observer, IRng rng) => s.Copy();
        public ulong Hash(GomokuState s) => s.Hash;
        public bool TryGetProvenReturns(GomokuState s, Span<float> returns) => r.TryGetProvenReturns(s, returns);
        public bool TryGetForcedActions(GomokuState s, int p, ActionBuffer<int> result) => r.TryGetForcedActions(s, p, result);
    }

    public struct TicTacToeRulesStruct : IGameRules<TicTacToeState, int>
    {
        private readonly TicTacToeRules r;
        public TicTacToeRulesStruct(TicTacToeRules r) { this.r = r; }
        public int PlayerCount => 2;
        public TicTacToeState Clone(TicTacToeState s) => s.Copy();
        public void GetActivePlayers(TicTacToeState s, ActionBuffer<int> result) => r.GetActivePlayers(s, result);
        public void GetLegalActions(TicTacToeState s, int p, ActionBuffer<int> result) => r.GetLegalActions(s, p, result);
        public void Step(TicTacToeState s, ReadOnlySpan<int> a, IRng rng) => r.Step(s, a, rng);
        public bool IsTerminal(TicTacToeState s) => s.Outcome >= 0;
        public void GetReturns(TicTacToeState s, Span<float> result) => r.GetReturns(s, result);
        public TicTacToeState Determinize(TicTacToeState s, int observer, IRng rng) => s.Copy();
    }

    /// <summary>共通の局面と設定。</summary>
    public static class Scenarios
    {
        public static GomokuState GomokuOpening()
        {
            var rules = new GomokuRules();
            var s = new GomokuState();
            foreach (int m in new[] { 112, 113, 97, 128, 98 }) rules.Step(s, new[] { m }, null);
            return s;
        }

        public static SearchConfig GomokuConfig(int sims) => new SearchConfig
        {
            Budget = SearchBudget.Simulations(sims),
            StableLegalActions = true,
            ProgressiveWidening = true,
            UseGraph = true,
            UseSolver = true,
            StopWhenProven = false,
            MaxNodes = 1 << 15,
            MaxEdges = 1 << 23,
            InitialNodeCapacity = 1 << 15,
        };
    }

    /// <summary>逐次 MCTS：1 回の探索（シミュレーション数は固定）にかかる時間。シミュレーション/秒 = Sims / 時間。</summary>
    [MemoryDiagnoser]
    public class MctsBenchmarks
    {
        public const int TttSims = 20000;
        public const int GomokuSims = 5000;

        private MctsAgent<TicTacToeState, int> tttAgent;
        private Mcts<TicTacToeState, int, TicTacToeRulesStruct, RolloutEvaluator<TicTacToeState, int>> tttStruct;
        private MctsAgent<GomokuState, int> gomokuAgent;
        private Mcts<GomokuState, int, GomokuRulesStruct, GomokuEvaluator> gomokuStruct;
        private GomokuState gomokuRoot;

        [GlobalSetup]
        public void Setup()
        {
            var ttt = new TicTacToeRules();
            var tttConfig = new SearchConfig { Budget = SearchBudget.Simulations(TttSims) };
            tttAgent = new MctsAgent<TicTacToeState, int>(ttt, new RolloutEvaluator<TicTacToeState, int>(ttt), tttConfig);
            var tttS = new TicTacToeRulesStruct(ttt);
            tttStruct = new Mcts<TicTacToeState, int, TicTacToeRulesStruct, RolloutEvaluator<TicTacToeState, int>>(
                tttS, new RolloutEvaluator<TicTacToeState, int>(ttt), tttConfig.Clone());
            var g = new GomokuRules();
            gomokuAgent = new MctsAgent<GomokuState, int>(g, new GomokuEvaluator(), Scenarios.GomokuConfig(GomokuSims));
            gomokuStruct = new Mcts<GomokuState, int, GomokuRulesStruct, GomokuEvaluator>(new GomokuRulesStruct(g), new GomokuEvaluator(), Scenarios.GomokuConfig(GomokuSims));
            gomokuRoot = Scenarios.GomokuOpening();
        }

        [Benchmark(Description = "TicTacToe rollout, interface (MctsAgent), 20k sims")]
        public int TicTacToeAgent() => tttAgent.Search(new TicTacToeState(), 0, 1).Simulations;

        [Benchmark(Description = "TicTacToe rollout, struct rules (specialized), 20k sims")]
        public int TicTacToeStruct() => tttStruct.Search(new TicTacToeState(), 0, 1).Simulations;

        [Benchmark(Description = "Gomoku heuristic, interface, 5k sims")]
        public int GomokuAgent() => gomokuAgent.Search(gomokuRoot, gomokuRoot.Turn, 1).Simulations;

        [Benchmark(Description = "Gomoku heuristic, struct rules, 5k sims")]
        public int GomokuStruct() => gomokuStruct.Search(gomokuRoot, gomokuRoot.Turn, 1).Simulations;
    }

    /// <summary>ツリー並列：スレッド数ごとの、固定シミュレーション数の探索時間（スケーリング）。</summary>
    public class TreeParallelBenchmarks
    {
        public const int Sims = 20000;

        [Params(1, 2, 4, 8)]
        public int Threads;

        private TreeParallelMcts<GomokuState, int, GomokuRulesStruct, GomokuEvaluator> search;
        private GomokuState root;

        [GlobalSetup]
        public void Setup()
        {
            var rules = new GomokuRulesStruct(new GomokuRules());
            var config = Scenarios.GomokuConfig(Sims);
            config.UseSolver = false; // ツリー並列は Solver・グラフ・Progressive Widening を持たない
            config.UseGraph = false;
            config.ProgressiveWidening = false;
            search = new TreeParallelMcts<GomokuState, int, GomokuRulesStruct, GomokuEvaluator>(rules,
                Enumerable.Range(0, Threads).Select(_ => new GomokuEvaluator()).ToArray(), config);
            root = Scenarios.GomokuOpening();
        }

        [Benchmark(Description = "Gomoku tree-parallel, 20k sims")]
        public int Search() => search.Search(root, root.Turn, 1).Simulations;
    }

    /// <summary>ルート並列：コマンドバトル（同時手番・隠し情報・チャンスノード）。</summary>
    public class RootParallelBenchmarks
    {
        public const int Sims = 8000;

        [Params(1, 4, 8)]
        public int Threads;

        private RootParallelMcts<BattleState, int, BattleRules, BattleEvaluator> search;
        private BattleState root;

        [GlobalSetup]
        public void Setup()
        {
            var config = new SearchConfig { Budget = SearchBudget.Simulations(Sims), UseChanceNodes = true, MaxDepth = 12 };
            search = new RootParallelMcts<BattleState, int, BattleRules, BattleEvaluator>(new BattleRules(),
                Enumerable.Range(0, Threads).Select(_ => new BattleEvaluator()).ToArray(), config);
            root = BattleRules.RandomBattle(new Xoshiro256(3));
        }

        [Benchmark(Description = "Command battle root-parallel, 8k sims")]
        public int Search() => search.Search(root, 0, 1).Simulations;
    }

    /// <summary>MCCFR の反復速度。</summary>
    [MemoryDiagnoser]
    public class MccfrBenchmarks
    {
        public const int LeducIterations = 10000;
        public const int HoldemIterations = 2000;

        [Benchmark(Description = "Leduc MCCFR, 10k iterations")]
        public int Leduc()
        {
            var cfr = new Mccfr<LeducState, int, LeducRules>(new LeducRules());
            cfr.Train(LeducRules.Deal, LeducIterations, 1);
            return cfr.InfoSetCount;
        }

        [Benchmark(Description = "Limit hold'em MCCFR (abstraction), 2k iterations")]
        public int Holdem()
        {
            var cfr = new Mccfr<HoldemState, int, HoldemRules>(new HoldemRules());
            cfr.Train(HoldemRules.Deal, HoldemIterations, 1);
            return cfr.InfoSetCount;
        }
    }

    /// <summary>役判定（ルックアップテーブル）の速度。</summary>
    public class HandEvaluatorBenchmarks
    {
        public const int Hands = 1 << 16;
        private ulong[] hands;

        [GlobalSetup]
        public void Setup()
        {
            var rng = new Xoshiro256(1);
            hands = new ulong[Hands];
            for (int i = 0; i < Hands; i++)
            {
                ulong m = 0;
                int k = 0;
                while (k < 7)
                {
                    ulong bit = HandEvaluator.CardBit(rng.NextInt(52));
                    if ((m & bit) != 0) continue;
                    m |= bit;
                    k++;
                }
                hands[i] = m;
            }
        }

        [Benchmark(Description = "7-card evaluation x 65536", OperationsPerInvoke = Hands)]
        public int Evaluate7()
        {
            int acc = 0;
            var h = hands;
            for (int i = 0; i < h.Length; i++) acc ^= HandEvaluator.Evaluate(h[i]);
            return acc;
        }
    }
}
