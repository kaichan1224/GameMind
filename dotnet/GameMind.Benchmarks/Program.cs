using System;
using System.Diagnostics;
using System.Linq;
using BenchmarkDotNet.Running;
using GameMind.Samples.CommandBattle;
using GameMind.Samples.Gomoku;
using GameMind.Samples.Poker;
using GameMind.Samples.TestGames;

namespace GameMind.Benchmarks
{
    /// <summary>
    /// 使い方：
    /// <list type="bullet">
    /// <item><c>dotnet run -c Release -- --quick</c>：Stopwatch による簡易計測（数十秒）。シミュレーション/秒と並列のスケーリングを表で出す。</item>
    /// <item><c>dotnet run -c Release -- --filter *</c>：BenchmarkDotNet による本計測（統計・割り当て量つき）。</item>
    /// </list>
    /// </summary>
    public static class Program
    {
        public static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--quick")
            {
                Quick();
                return;
            }
            BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
        }

        private static double Best(int repeats, Func<double> run)
        {
            run(); // ウォームアップ（JIT・プールの拡張）
            double best = double.MaxValue;
            for (int i = 0; i < repeats; i++) best = Math.Min(best, run());
            return best;
        }

        private static double Time(Action a)
        {
            var sw = Stopwatch.StartNew();
            a();
            return sw.Elapsed.TotalMilliseconds;
        }

        private static void Quick()
        {
            Console.WriteLine($"# GameMind quick benchmark ({Environment.ProcessorCount} logical cores, .NET {Environment.Version}, {System.Runtime.InteropServices.RuntimeInformation.OSDescription})");
            Console.WriteLine();
            Console.WriteLine("| scenario | time (ms) | throughput |");
            Console.WriteLine("| --- | ---: | ---: |");

            var m = new MctsBenchmarks();
            m.Setup();
            Row("TicTacToe rollout, interface (MctsAgent)", Best(5, () => Time(() => m.TicTacToeAgent())), MctsBenchmarks.TttSims, "sims/s");
            Row("TicTacToe rollout, struct rules", Best(5, () => Time(() => m.TicTacToeStruct())), MctsBenchmarks.TttSims, "sims/s");
            Row("Gomoku heuristic, interface", Best(5, () => Time(() => m.GomokuAgent())), MctsBenchmarks.GomokuSims, "sims/s");
            Row("Gomoku heuristic, struct rules", Best(5, () => Time(() => m.GomokuStruct())), MctsBenchmarks.GomokuSims, "sims/s");

            double baseTree = 0;
            foreach (int t in new[] { 1, 2, 4, 8 })
            {
                if (t > Environment.ProcessorCount) break;
                var p = new TreeParallelBenchmarks { Threads = t };
                p.Setup();
                double ms = Best(3, () => Time(() => p.Search()));
                if (t == 1) baseTree = ms;
                Row($"Gomoku tree-parallel, {t} thread(s) (speedup {baseTree / ms:F2}x)", ms, TreeParallelBenchmarks.Sims, "sims/s");
            }
            double baseRoot = 0;
            foreach (int t in new[] { 1, 4, 8 })
            {
                if (t > Environment.ProcessorCount) break;
                var p = new RootParallelBenchmarks { Threads = t };
                p.Setup();
                double ms = Best(3, () => Time(() => p.Search()));
                if (t == 1) baseRoot = ms;
                Row($"Command battle root-parallel, {t} thread(s) (speedup {baseRoot / ms:F2}x)", ms, RootParallelBenchmarks.Sims, "sims/s");
            }

            var c = new MccfrBenchmarks();
            Row("Leduc MCCFR", Best(3, () => Time(() => c.Leduc())), MccfrBenchmarks.LeducIterations, "iter/s");
            Row("Limit hold'em MCCFR (abstraction)", Best(3, () => Time(() => c.Holdem())), MccfrBenchmarks.HoldemIterations, "iter/s");

            var h = new HandEvaluatorBenchmarks();
            h.Setup();
            Row("7-card hand evaluation", Best(10, () => Time(() => h.Evaluate7())), HandEvaluatorBenchmarks.Hands, "evals/s");

            Console.WriteLine();
            Console.WriteLine($"allocations per simulation (Gomoku struct, after warm-up): {AllocationsPerSimulation():F1} bytes (includes the game's own Clone)");
        }

        private static void Row(string name, double ms, int count, string unit)
        {
            Console.WriteLine($"| {name} | {ms:F1} | {count / (ms / 1000.0):N0} {unit} |");
        }

        private static double AllocationsPerSimulation()
        {
            var g = new GomokuRules();
            var mcts = new Mcts<GomokuState, int, GomokuRulesStruct, GomokuEvaluator>(new GomokuRulesStruct(g), new GomokuEvaluator(), Scenarios.GomokuConfig(5000));
            var root = Scenarios.GomokuOpening();
            mcts.Search(root, root.Turn, 1);
            var session = mcts.BeginSearch(root, root.Turn, 1);
            long before = GC.GetAllocatedBytesForCurrentThread();
            int n = session.Run(5000);
            return (GC.GetAllocatedBytesForCurrentThread() - before) / (double)n;
        }
    }
}
