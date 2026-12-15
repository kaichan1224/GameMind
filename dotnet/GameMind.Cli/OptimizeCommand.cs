using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using GameMind.Balance;
using GameMind.Neural;
using GameMind.Samples.Training;
using GameMind.Optimization;
using GameMind.Samples.CommandBattle;
using GameMind.Samples.Optimization;

namespace GameMind.Cli
{
    // ------------------------------------------------------------------
    // optimize：組み合わせ（編成など）を、アルゴリズムを選んで探す
    // ------------------------------------------------------------------

    internal sealed class OptimizeCommand : ICommand
    {
        public string Name => "optimize";

        public string Summary => "組み合わせ（コマンドバトルの編成・技構成）を、アルゴリズム（beam / sa / ga / random）を選んで探す。比較・総当たりの答え合わせも";

        public string Usage => @"gamemind optimize team [options]
  コマンドバトルで、無作為な相手チームに最もよく勝つ編成を探す。既定は種類・先頭・各体の技 4 つまで決める（約 40 万通り）
  --species-only            種類 3 体だけを探す（技構成は対局ごとに無作為。既定の表なら 20 通りで、--exhaustive で総当たりできる）
  --algorithm <name>        beam | sa | ga | random | all（all は同じ設定で全部を比べる。既定 beam）
  --rounds <n>              回数（既定 6）
  --population <n>          1 回に評価する候補の数の目安（既定 8）
  --candidate-games <n>     候補 1 つの対局数（既定 60）
  --confirm-games <n>       各回の最良と出発点を確かめ直す対局数（既定 200）
  --sims <n>                AI の 1 手あたりの探索回数（既定 32）
  --threads <n>             並列の対局数（既定 4）
  --seed <n>                乱数の種（既定 1）
  --strength <x>            近傍の強さ（変える箇所の割合、既定 0.34 = 1 箇所）
  --width <n> --expand <n>  beam の幅と、1 候補から作る近傍の数（既定 Population から決める）
  --temperature <x>         sa の最初の温度（既定 0 = 最初の回から決める）
  --start <a,b,c>           出発点の種類（名前。先頭から。既定は表の先頭 3 体、技は選ばれやすい 4 つ）
  --exhaustive              --species-only の全通りを --confirm-games 局ずつ測り、順位表を出す（答え合わせ）
  --data <json>             数値の表（gamemind balance data の形）
  --json <path>             結果を JSON で書く
ほかのゲーム・空間は、ライブラリの GameMind.Optimization（NoisyOptimizer・CombinationSpace など）で同じように組める。
数値の調整は gamemind balance tune --algorithm <name>";

        public int Run(CliArgs args)
        {
            if (args.Positional.Count == 0 || args.Positional[0] != "team") throw new CliException("choose a problem: team");
            BattleTable table = BattleTable.Default;
            string data = args.Get("data");
            if (data != null)
            {
                try
                {
                    table = BattleTableJson.Read(GameLoader.LoadJson(data), table);
                }
                catch (Exception e) when (e is FormatException || e is ArgumentException)
                {
                    throw new CliException("--data: " + e.Message);
                }
            }
            args.Get("rules");
            int sims = args.GetInt("sims", 32), threads = args.GetInt("threads", 4);
            var problem = new BattleTeamProblem(table, sims, threads);
            bool speciesOnly = args.GetBool("species-only", false);
            ISearchSpace<int[]> space;
            IObjective<int[]> objective;
            CombinationSpace speciesSpace = problem.SpeciesSpace;
            string start = args.Get("start");
            if (speciesOnly)
            {
                if (start != null) speciesSpace = new CombinationSpace(speciesSpace.ItemCount, speciesSpace.Size, 1, Names(speciesSpace), speciesSpace.FromItems(ParseTeam(speciesSpace, start)));
                space = speciesSpace;
                objective = problem.SpeciesObjective;
            }
            else
            {
                space = start != null ? new BattleBuildSpace(table, ParseTeam(speciesSpace, start)) : problem.BuildSpace;
                objective = problem.BuildObjective;
            }
            var options = new OptimizationOptions
            {
                Rounds = args.GetInt("rounds", 6),
                Budget = args.GetInt("candidate-games", 60),
                ConfirmBudget = args.GetInt("confirm-games", 200),
                Seed = (ulong)args.GetInt("seed", 1),
            };
            var settings = new OptimizerSettings
            {
                Population = args.GetInt("population", 8),
                Strength = args.GetDouble("strength", 0.34),
                BeamWidth = args.GetInt("width", 0),
                Expansions = args.GetInt("expand", 0),
                Temperature = args.GetDouble("temperature", 0),
            };
            string algorithm = args.Get("algorithm", "beam");
            bool exhaustive = args.GetBool("exhaustive", false);
            string json = args.Get("json");
            args.WarnUnused();
            if (options.Budget <= 0 || options.ConfirmBudget <= 0) throw new CliException("--candidate-games and --confirm-games must be positive");

            var root = JsonValue.NewObject().Set("problem", speciesOnly ? "team-species" : "team-build").Set("sims", sims);
            if (exhaustive)
            {
                if (!speciesOnly) throw new CliException("--exhaustive needs --species-only (the full build space is too large)");
                Console.Error.WriteLine($"総当たり：{speciesSpace.EnumerateAll().Count} 通り × {options.ConfirmBudget} 局");
                var sw = Stopwatch.StartNew();
                var all = NoisyOptimizer.Exhaustive(space, speciesSpace.EnumerateAll(), objective, options.ConfirmBudget, SeedMix.Mix(options.Seed, 0x40D0));
                Console.WriteLine($"■ 総当たり（{all.Count} 通り、{problem.GamesPlayed} 局、{sw.Elapsed.TotalSeconds:F0} 秒。探索の測り直しと同じ種）");
                var arr = JsonValue.NewArray();
                for (int i = 0; i < all.Count; i++)
                {
                    if (i < 10 || i >= all.Count - 3) Console.WriteLine($"  {i + 1,3} 位  得点率 {(1 - all[i].Loss) * 100,5:F1}%  {space.Describe(all[i].Candidate)}");
                    else if (i == 10) Console.WriteLine("  …");
                    arr.Add(JsonValue.NewObject().Set("rank", i + 1).Set("team", space.Describe(all[i].Candidate)).Set("score", 1 - all[i].Loss));
                }
                root.Set("exhaustive", arr);
                if (json != null) File.WriteAllText(json, BalanceJson.Pretty(root));
                return 0;
            }

            var names = algorithm == "all" ? new[] { "beam", "sa", "ga", "random" } : new[] { algorithm };
            foreach (var n in names)
                if (!Optimizers.Supports(n, space)) throw new CliException("unknown or unsupported algorithm for this problem: " + n + " (beam, sa, ga, random, all)");
            var results = JsonValue.NewArray();
            var rows = new List<string>();
            foreach (var n in names)
            {
                long games0 = problem.GamesPlayed;
                var sw = Stopwatch.StartNew();
                var optimizer = Optimizers.Create(n, space, settings);
                Console.Error.WriteLine($"{n}：{Optimizers.Describe(n)}、{options.Rounds} 回 × 約 {settings.Population} 候補 × {options.Budget} 局（確かめ直し {options.ConfirmBudget} 局）");
                var o = options;
                o.Progress = p => Console.Error.WriteLine($"  回 {p.Round}/{p.Rounds}  この回の最良 {(1 - p.RoundBest) * 100:F1}%  これまでの最良 {(1 - p.BestLoss) * 100:F1}%  評価 {p.Evaluations}  対局 {p.BudgetUsed}");
                var r = NoisyOptimizer.Run(space, optimizer, objective, o);
                long games = problem.GamesPlayed - games0;
                Console.WriteLine(Format(space, r, games, sw.Elapsed.TotalSeconds));
                rows.Add($"  {n,-7} {(1 - r.BaselineHoldout.Loss) * 100,6:F1}% → {(1 - r.BestHoldout.Loss) * 100,5:F1}%  評価 {r.Evaluations,3}  対局 {games,6}  {space.Describe(r.Best.Candidate)}");
                results.Add(JsonValue.NewObject()
                    .Set("algorithm", n)
                    .Set("best", space.Describe(r.Best.Candidate))
                    .Set("improved", r.Improved)
                    .Set("confirmedOnHoldout", r.ConfirmedOnHoldout)
                    .Set("baselineScore", 1 - r.BaselineHoldout.Loss)
                    .Set("bestScore", 1 - r.BestHoldout.Loss)
                    .Set("evaluations", r.Evaluations)
                    .Set("games", games));
            }
            if (names.Length > 1)
            {
                Console.WriteLine("■ 比較（得点率は探索に使わなかった種での測り直し）");
                foreach (var row in rows) Console.WriteLine(row);
            }
            root.Set("runs", results);
            if (json != null) File.WriteAllText(json, BalanceJson.Pretty(root));
            return 0;
        }

        internal static string Format(ISearchSpace<int[]> space, OptimizationResult<int[]> r, long games, double seconds)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"■ {r.Algorithm}（{r.RoundsCompleted} 回、評価 {r.Evaluations} 回、対局 {games} 局、{seconds:F0} 秒）");
            sb.AppendLine($"  出発点  {space.Describe(r.Baseline.Candidate)}  得点率 {(1 - r.Baseline.Loss) * 100:F1}%");
            if (r.Improved)
            {
                sb.AppendLine($"  最良    {space.Describe(r.Best.Candidate)}  得点率 {(1 - r.Best.Loss) * 100:F1}%（確かめ直し）");
                sb.Append($"  検証    {(1 - r.BaselineHoldout.Loss) * 100:F1}% → {(1 - r.BestHoldout.Loss) * 100:F1}%（別の種で測り直し）");
                if (!r.ConfirmedOnHoldout) sb.Append("：別の種では改善を確認できませんでした（対局数を増やしてください）");
            }
            else sb.Append("  出発点より良い編成は見つかりませんでした");
            return sb.ToString();
        }

        private static string[] Names(CombinationSpace space)
        {
            var n = new string[space.ItemCount];
            for (int i = 0; i < n.Length; i++) n[i] = space.Name(i);
            return n;
        }

        private static int[] ParseTeam(CombinationSpace space, string text)
        {
            var items = new List<int>();
            foreach (var raw in text.Split(','))
            {
                string name = raw.Trim();
                int found = -1;
                for (int i = 0; i < space.ItemCount; i++)
                    if (string.Equals(space.Name(i), name, StringComparison.OrdinalIgnoreCase)) found = i;
                if (found < 0) throw new CliException("--start: unknown species '" + name + "' (" + string.Join(", ", Names(space)) + ")");
                items.Add(found);
            }
            if (items.Count != space.Size || new HashSet<int>(items).Count != items.Count) throw new CliException("--start must name " + space.Size + " different species");
            return items.ToArray();
        }

    }
}
