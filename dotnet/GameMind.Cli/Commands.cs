using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using GameMind.Neural;
using GameMind.Training;

namespace GameMind.Cli
{
    // ------------------------------------------------------------------
    // train
    // ------------------------------------------------------------------

    internal sealed class TrainCommand : ICommand
    {
        public string Name => "train";

        public string Summary => "自己対戦で学習する（チェックポイントから自動で再開）";

        public string Usage => @"gamemind train --rules <game> --out <dir> [options]
  --config <train.json>     パイプラインの設定（PipelineConfig の JSON。""network"" にネットの構成も書ける。ゲームの既定に重なる）
  " + NetworkSpec.Help + @"
  --settings <json>         ゲームの設定（例: {""boardSize"": 9}）
  --iterations <n>          反復数（既定 10。再開時は合計の反復数）
  --minutes <m>             この時間を超えたら反復の区切りで止める
  --games <n> --threads <n> --seed <n> --sims <n> --fast-sims <n>   設定の上書き
  --gumbel true|false       Gumbel 探索（false なら PUCT ＋ Forced Playouts）
  --init <model.gmm>        初期の重み（オフライン学習の結果を引き継ぐ）
  --fresh                   既存のチェックポイントを無視して最初から
  --eval-every <n>          n 反復ごとに純 MCTS（同じ探索回数）と対戦して記録（0 で無効）
  --eval-games <n> --eval-sims <n>
  --snapshot-every <n>      n 反復ごとにモデルを <dir>/models/iter-NNNN.gmm に残し、成績を iter-NNNN.json に書く（0 で無効）
  --validation <logs.gmr>   検証用の対局。評価・スナップショットの反復で、手の一致率と勝率予測の較正を測る
  " + ProgressLine.Help + @"
出力: <dir>/checkpoint.ckpt, model.gmm（自己対戦用のネット）, train.log, metrics.jsonl, config.json, models/
進捗とモデルの一覧は gamemind dashboard --run <dir> で HTML にできる";

        public int Run(CliArgs args)
        {
            var game = GameLoader.Load(args);
            return game.Accept(new Visitor(args));
        }

        private sealed class Visitor : IGameDefinitionVisitor<int>
        {
            private readonly CliArgs args;

            public Visitor(CliArgs args)
            {
                this.args = args;
            }

            /// <summary>progress.json の "context"：反復全体の進み具合と、この実行の平均から見た残り時間。</summary>
            private static JsonValue RunContext(int iteration, int iterations, int startIteration, double elapsedSeconds, bool finished)
            {
                var c = JsonValue.NewObject();
                c.Set("iteration", iteration);
                c.Set("iterations", iterations);
                c.Set("runElapsedSeconds", Math.Round(elapsedSeconds, 1));
                c.Set("runFinished", finished);
                int doneThisRun = iteration - startIteration;
                if (!finished && doneThisRun > 0 && iteration < iterations)
                {
                    double left = elapsedSeconds / doneThisRun * (iterations - iteration);
                    c.Set("runRemainingSeconds", Math.Round(left, 1));
                    c.Set("runFinishesAt", DateTime.Now.AddSeconds(left).ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
                }
                return c;
            }

            public int Visit<TState, TAction>(GameDefinition<TState, TAction> game)
            {
                string outDir = args.Require("out");
                Directory.CreateDirectory(outDir);
                string ckpt = Path.Combine(outDir, "checkpoint.ckpt");
                var json = GameLoader.LoadJson(args.Get("config"));
                var config = PipelineConfig.FromJson(json);
                if (args.Has("seed")) config.Seed = (ulong)args.GetInt("seed", 1);
                int games = args.GetInt("games", -1), threads = args.GetInt("threads", -1), sims = args.GetInt("sims", -1), fastSims = args.GetInt("fast-sims", -1);
                bool? gumbel = args.Has("gumbel") ? args.GetBool("gumbel", true) : (bool?)null;
                void Override(PipelineConfig c)
                {
                    // 自己対戦の設定だけは再開時にも上書きできる（ネットや学習の形は変えない）
                    if (games > 0) c.GamesPerIteration = games;
                    if (threads > 0) c.SelfPlay.Threads = threads;
                    if (sims > 0) c.SelfPlay.FullSimulations = sims;
                    if (fastSims > 0) c.SelfPlay.FastSimulations = fastSims;
                    if (gumbel.HasValue) c.SelfPlay.UseGumbel = gumbel.Value;
                }
                Override(config);
                var sp = config.SelfPlay;
                int iterations = args.GetInt("iterations", 10);
                double minutes = args.GetDouble("minutes", 0);
                int evalEvery = args.GetInt("eval-every", 0);
                int evalGames = args.GetInt("eval-games", 40);
                int evalSims = args.GetInt("eval-sims", 0);
                int snapshotEvery = args.GetInt("snapshot-every", 0);
                string validationPath = args.Get("validation");
                string init = args.Get("init");
                string networkSpec = args.Get("network");
                bool fresh = args.GetBool("fresh", false);
                var progressOptions = ProgressOptions.From(args);
                args.Get("rules"); args.Get("settings"); args.Get("game");
                args.WarnUnused();

                using (var log = new Models.Logger(Path.Combine(outDir, "train.log")))
                using (var metrics = new StreamWriter(Path.Combine(outDir, "metrics.jsonl"), append: true) { AutoFlush = true })
                {
                    AlphaZeroPipeline<TState, TAction> pipeline;
                    if (!fresh && File.Exists(ckpt))
                    {
                        pipeline = AlphaZeroPipeline<TState, TAction>.Resume(game, ckpt);
                        Override(pipeline.Config);
                        if (networkSpec != null) log.Line("--network is ignored when resuming (the checkpoint keeps its network; use --fresh to start over)");
                        log.Line($"resumed from {ckpt} at iteration {pipeline.Iteration}");
                    }
                    else
                    {
                        Network initial = null;
                        if (init != null)
                        {
                            initial = Models.LoadModel(game, init).Network;
                            log.Line($"initial weights from {init}");
                        }
                        // ネットの構成：ゲームの既定（--init があればその構成）に、設定ファイルの "network" と --network を重ねる
                        NetworkConfig netConfig = NetworkSpec.Resolve(initial?.Config ?? game.CreateNetworkConfig(), json?.Get("network"), networkSpec);
                        pipeline = new AlphaZeroPipeline<TState, TAction>(game, config, netConfig, initial);
                    }
                    sp = pipeline.Config.SelfPlay;
                    if (evalSims <= 0) evalSims = sp.FullSimulations;
                    File.WriteAllText(Path.Combine(outDir, "config.json"), pipeline.Config.ToJson().ToString());
                    var net = pipeline.TrainingNetwork;
                    log.Line($"game {game.Name} ({game.SchemaVersion}), network {net.Config.Kind} {net.Config.Width}x{net.Config.Blocks}, {net.ParameterCount:N0} parameters, " +
                        $"self-play {(sp.UseGumbel ? "Gumbel" : "PUCT")} {sp.FullSimulations}/{sp.FastSimulations} sims (p_full {sp.FullSearchProbability}), {pipeline.Config.GamesPerIteration} games/iter, {sp.Threads} threads");
                    pipeline.Log = log.Line;
                    // 途中経過：標準エラーと <out>/progress.json（--progress-file で別の場所に）
                    var progress = ProgressLine.FromArgs("self-play", "games", progressOptions, Path.Combine(outDir, "progress.json"));
                    pipeline.SelfPlayProgress = progress.Callback;
                    var stepProgress = progress.Callback;
                    if (stepProgress != null)
                    {
                        pipeline.TrainProgress = (done, steps) =>
                        {
                            if (done == 0) progress.Restart($"iteration {pipeline.Iteration + 1}/{iterations} training", "steps");
                            stepProgress(done, steps);
                        };
                    }
                    int startIteration = pipeline.Iteration;
                    var total = Stopwatch.StartNew();
                    var arena = new Arena<TState, TAction>(game, sp);
                    GmrHeader valHeader = null;
                    List<GmrGame> valGames = null;
                    if (validationPath != null)
                    {
                        valGames = GmrFormat.ReadAll(validationPath, out valHeader, ProgressLine.FromArgs("reading " + Path.GetFileName(validationPath), "MB", progressOptions).Callback);
                        var diff = GmrFormat.FindDifferences(valHeader, game.Encoder.Shape, game.ActionSpace.Size, game.Rules.PlayerCount, game.SchemaVersion);
                        if (diff.Count > 0) throw new CliException("validation logs do not match the game: " + string.Join("; ", diff));
                        log.Line($"validation: {valGames.Count} games from {validationPath}");
                    }
                    while (pipeline.Iteration < iterations)
                    {
                        progress.Restart($"iteration {pipeline.Iteration + 1}/{iterations} self-play", "games");
                        var rep = pipeline.RunIteration();
                        pipeline.SaveCheckpoint(ckpt);
                        pipeline.SaveModel(Path.Combine(outDir, "model.gmm"));
                        var m = JsonValue.NewObject();
                        m.Set("iteration", rep.Iteration);
                        m.Set("elapsedSeconds", Math.Round(total.Elapsed.TotalSeconds, 1));
                        m.Set("games", rep.Games);
                        m.Set("averageMoves", Math.Round(rep.AverageMoves, 2));
                        m.Set("samples", rep.ReplaySize);
                        m.Set("policyLoss", rep.PolicyLoss);
                        m.Set("valueLoss", rep.ValueLoss);
                        m.Set("selfPlaySeconds", Math.Round(rep.SelfPlaySeconds, 2));
                        m.Set("trainSeconds", Math.Round(rep.TrainSeconds, 2));
                        m.Set("averageBatch", Math.Round(rep.AverageBatch, 2));
                        if (rep.Gate != null)
                        {
                            m.Set("gateScore", rep.Gate.Score);
                            m.Set("promoted", rep.Promoted);
                        }
                        if (evalEvery > 0 && rep.Iteration % evalEvery == 0)
                        {
                            var sw = Stopwatch.StartNew();
                            var a = PlayerModel<TState, TAction>.FromNetwork("net", pipeline.PlayNetwork, game, Search(game, evalSims), sp.Threads);
                            var b = Models.FromSpec(game, "mcts", evalSims, sp.Threads);
                            var res = arena.Play(a, b, evalGames, 0xE7A1 + (ulong)rep.Iteration);
                            log.Line($"eval iter {rep.Iteration}: net vs pure MCTS ({evalSims} sims each): {res} [{sw.Elapsed.TotalSeconds:F1}s]");
                            m.Set("evalScore", res.Score);
                            m.Set("evalElo", Math.Round(res.EloDifference, 1));
                            m.Set("evalWins", res.Wins);
                            m.Set("evalDraws", res.Draws);
                            m.Set("evalLosses", res.Losses);
                        }
                        bool snapshot = snapshotEvery > 0 && rep.Iteration % snapshotEvery == 0;
                        bool evaluated = evalEvery > 0 && rep.Iteration % evalEvery == 0;
                        if (valGames != null && (snapshot || evaluated))
                        {
                            var acc = ModelAccuracy.Evaluate(pipeline.PlayNetwork, valHeader, valGames);
                            log.Line($"accuracy iter {rep.Iteration}: {acc}");
                            m.Set("policyTop1", Math.Round(acc.PolicyTop1, 4));
                            m.Set("policyTop3", Math.Round(acc.PolicyTop3, 4));
                            m.Set("winnerAccuracy", Math.Round(acc.WinnerAccuracy, 4));
                            m.Set("brier", Math.Round(acc.Brier, 4));
                            m.Set("calibrationError", Math.Round(acc.CalibrationError, 4));
                            m.Set("accuracy", acc.ToJson());
                        }
                        if (snapshot)
                        {
                            string models = Path.Combine(outDir, "models");
                            Directory.CreateDirectory(models);
                            string name = $"iter-{rep.Iteration:D4}";
                            pipeline.SaveModel(Path.Combine(models, name + ".gmm"));
                            File.WriteAllText(Path.Combine(models, name + ".json"), m.ToString());
                            m.Set("snapshot", "models/" + name + ".gmm");
                        }
                        metrics.WriteLine(m.ToString());
                        // 反復全体の残り時間の見込み（この実行で終えた反復の平均から）
                        progress.Context = RunContext(pipeline.Iteration, iterations, startIteration, total.Elapsed.TotalSeconds, false);
                        progress.Flush();
                        if (progressOptions.Interval > 0 && pipeline.Iteration < iterations)
                            log.Line(ProgressLine.Format("train", "iterations", pipeline.Iteration - startIteration, iterations - startIteration, total.Elapsed.TotalSeconds, DateTime.Now));
                        if (minutes > 0 && total.Elapsed.TotalMinutes >= minutes)
                        {
                            log.Line($"time budget of {minutes} minutes reached");
                            break;
                        }
                    }
                    progress.Context = RunContext(pipeline.Iteration, iterations, startIteration, total.Elapsed.TotalSeconds, true);
                    progress.Flush();
                    log.Line($"done: {pipeline.Iteration} iterations, {total.Elapsed.TotalMinutes:F1} min this run; model → {Path.Combine(outDir, "model.gmm")}");
                }
                return 0;
            }
        }

        internal static SearchConfig Search<TState, TAction>(GameDefinition<TState, TAction> game, int sims)
        {
            var c = game.CreateSearchConfig();
            c.Budget = SearchBudget.Simulations(Math.Max(1, sims));
            return c;
        }
    }

    // ------------------------------------------------------------------
    // arena
    // ------------------------------------------------------------------

    internal sealed class ArenaCommand : ICommand
    {
        public string Name => "arena";

        public string Summary => "2 つのモデルを対戦させて成績・Elo 差を出す（SPRT・場面集も）";

        public string Usage => @"gamemind arena --rules <game> --a <model> --b <model> [options]
  " + Models.SpecHelp + @"
  --games <n>               対局数（既定 100。席は交互）
  --sims <n>                両者の探索回数（既定 200）。--sims-a / --sims-b で個別に
  --threads <n>             並列の対局数（既定 4）
  --sprt <elo0,elo1>        SPRT で判定がつくまで（最大 --games 局）
  --seed <n>
  --scenarios               --a のモデルで、ゲーム定義の場面集（意図のある行動）を試す
  " + ProgressLine.Help;

        public int Run(CliArgs args) => GameLoader.Load(args).Accept(new Visitor(args));

        private sealed class Visitor : IGameDefinitionVisitor<int>
        {
            private readonly CliArgs args;

            public Visitor(CliArgs args)
            {
                this.args = args;
            }

            public int Visit<TState, TAction>(GameDefinition<TState, TAction> game)
            {
                int sims = args.GetInt("sims", 200);
                int simsA = args.GetInt("sims-a", sims), simsB = args.GetInt("sims-b", sims);
                int threads = args.GetInt("threads", 4);
                int games = args.GetInt("games", 100);
                ulong seed = (ulong)args.GetInt("seed", 1);
                string specA = args.Require("a");
                string specB = args.Get("b");
                string sprtSpec = args.Get("sprt");
                bool scenarios = args.GetBool("scenarios", false);
                var progressOptions = ProgressOptions.From(args);
                args.Get("rules"); args.Get("settings"); args.Get("game");
                args.WarnUnused();

                var a = Models.FromSpec(game, specA, simsA, threads);
                if (scenarios) RunScenarios(game, a);
                if (specB == null) return 0;
                var b = Models.FromSpec(game, specB, simsB, threads);
                var arena = new Arena<TState, TAction>(game, new SelfPlayConfig { Threads = threads });
                var sw = Stopwatch.StartNew();
                MatchResult res;
                if (sprtSpec != null)
                {
                    var parts = sprtSpec.Split(',');
                    var sprt = new Sprt(double.Parse(parts[0]), double.Parse(parts[1]));
                    res = arena.PlayUntilDecided(a, b, sprt, games, Math.Max(2, threads * 2), seed, out var decision);
                    Console.WriteLine($"{a.Name} vs {b.Name}: {res}  SPRT[{sprt.Elo0},{sprt.Elo1}] LLR {sprt.LogLikelihoodRatio(res):F2} ({sprt.LowerBound:F2}, {sprt.UpperBound:F2}) → {decision}");
                }
                else
                {
                    arena.Progress = ProgressLine.FromArgs("arena", "games", progressOptions).Callback;
                    res = arena.Play(a, b, games, seed);
                    Console.WriteLine($"{a.Name} vs {b.Name}: {res}");
                }
                Console.WriteLine($"{res.Games} games in {sw.Elapsed.TotalSeconds:F1}s");
                return 0;
            }

            private static void RunScenarios<TState, TAction>(GameDefinition<TState, TAction> game, PlayerModel<TState, TAction> model)
            {
                var list = game.CreateScenarios();
                if (list.Count == 0)
                {
                    Console.WriteLine("this game defines no scenarios");
                    return;
                }
                var ev = model.Batched ?? model.Factory();
                var agent = new MctsAgent<TState, TAction>(game.Rules, ev, model.Search.Clone());
                int okSearch = 0, okPolicy = 0;
                var ctx = new EvaluationContext<TAction>(game.Rules.PlayerCount);
                foreach (var sc in list)
                {
                    // ネットの方策だけ（探索なし）：その場面のプレイヤーの合法手の事前確率
                    string policyText = "";
                    if (model.Batched != null)
                    {
                        ctx.Reset();
                        var legal = ctx.AddActivePlayer(sc.Player);
                        game.Rules.GetLegalActions(sc.State, sc.Player, legal);
                        ctx.PrepareSlot(0);
                        ev.Evaluate(game.Rules.Clone(sc.State), ctx, new Xoshiro256(1));
                        var pri = ctx.Priors(0);
                        int best = 0;
                        for (int i = 1; i < legal.Count; i++) if (pri[i] > pri[best]) best = i;
                        int pIdx = game.ActionSpace.ToIndex(legal[best]);
                        bool pOk = Array.IndexOf(sc.ExpectedActions, pIdx) >= 0;
                        if (pOk) okPolicy++;
                        var parts = new List<string>();
                        for (int i = 0; i < legal.Count; i++) parts.Add($"{game.ActionSpace.ToIndex(legal[i])}:{pri[i]:0.00}");
                        policyText = $"      policy {(pOk ? "ok" : "NG")} → {pIdx}  [{string.Join(", ", parts)}]";
                    }
                    var r = agent.Search(game.Rules.Clone(sc.State), sc.Player, 12345);
                    int chosen = game.ActionSpace.ToIndex(r.BestAction);
                    bool pass = Array.IndexOf(sc.ExpectedActions, chosen) >= 0;
                    if (pass) okSearch++;
                    var dist = string.Join(", ", r.Actions.OrderByDescending(x => x.Visits).Select(x => $"{game.ActionSpace.ToIndex(x.Action)}:{x.Visits}/{x.ImprovedPolicy:0.00}({x.MeanValue:+0.00;-0.00})"));
                    Console.WriteLine($"[{(pass ? "ok" : "NG")}] {sc.Name}: search chose {chosen}, expected {{{string.Join(",", sc.ExpectedActions)}}} — {sc.Description}");
                    Console.WriteLine($"      search action:visits/policy(value) {dist}");
                    if (policyText.Length > 0) Console.WriteLine(policyText);
                }
                Console.WriteLine($"scenarios ({model.Name}): search {okSearch}/{list.Count}" + (model.Batched != null ? $", network policy alone {okPolicy}/{list.Count}" : ""));
            }
        }
    }

    // ------------------------------------------------------------------
    // distill
    // ------------------------------------------------------------------

    internal sealed class DistillCommand : ICommand
    {
        public string Name => "distill";

        public string Summary => "教師モデルから小さな生徒モデルを学習する";

        public string Usage => @"gamemind distill --rules <game> --teacher <model.gmm> --out <student.gmm> [options]
  --kind resmlp|resnet|transformer   生徒の種類（既定は教師と同じ）
  --width <n> --blocks <n>           生徒の幅とブロック数（既定 教師の半分の幅、ブロック数 2）
  --network <spec>                   生徒の構成をさらに重ねる（大きさの名前か JSON。--kind・--width・--blocks の後に効く）
  --games <n>                        局面を集める自己対戦の対局数（既定 200）
  --sims <n>                         局面を集める探索回数（既定 32）
  --steps <n> --batch <n> --lr <x> --temperature <x>
  --threads <n> --seed <n>
  --eval-games <n>                   生徒（探索あり）と教師を対戦させる（0 で無効）
  " + ProgressLine.Help;

        public int Run(CliArgs args) => GameLoader.Load(args).Accept(new Visitor(args));

        private sealed class Visitor : IGameDefinitionVisitor<int>
        {
            private readonly CliArgs args;

            public Visitor(CliArgs args)
            {
                this.args = args;
            }

            public int Visit<TState, TAction>(GameDefinition<TState, TAction> game)
            {
                var teacher = Models.LoadModel(game, args.Require("teacher")).Network;
                string outPath = args.Require("out");
                var tc = teacher.Config;
                var kind = args.Has("kind") ? (NetworkKind)Enum.Parse(typeof(NetworkKind), args.Get("kind"), true) : tc.Kind;
                int width = args.GetInt("width", Math.Max(8, tc.Width / 2));
                int blocks = args.GetInt("blocks", 2);
                int games = args.GetInt("games", 200);
                int sims = args.GetInt("sims", 32);
                int threads = args.GetInt("threads", 4);
                ulong seed = (ulong)args.GetInt("seed", 1);
                int evalGames = args.GetInt("eval-games", 0);
                string networkSpec = args.Get("network");
                var progressOptions = ProgressOptions.From(args);
                var dc = new DistillConfig
                {
                    Steps = args.GetInt("steps", 3000),
                    BatchSize = args.GetInt("batch", 128),
                    LearningRate = (float)args.GetDouble("lr", 3e-3),
                    Temperature = (float)args.GetDouble("temperature", 1.0),
                };
                args.Get("rules"); args.Get("settings"); args.Get("game");
                args.WarnUnused();

                var sw = Stopwatch.StartNew();
                var sp = new SelfPlayConfig { FullSimulations = sims, FullSearchProbability = 1f, UseGumbel = false, Threads = threads };
                var model = PlayerModel<TState, TAction>.FromNetwork("teacher", teacher, game, TrainCommand.Search(game, sims), threads);
                var progress = ProgressLine.FromArgs("distill: teacher games", "games", progressOptions);
                var positions = Distiller.CollectPositions(game, model, sp, games, seed, TrainingHeads.From(tc), progress.Callback);
                Console.WriteLine($"collected {positions.Count} positions from {games} teacher games in {sw.Elapsed.TotalSeconds:F1}s");
                var studentConfig = Distiller.PrepareStudentConfig(tc, kind, width, blocks);
                studentConfig = NetworkSpec.Resolve(studentConfig, null, networkSpec) ?? studentConfig;
                sw.Restart();
                progress.Restart("distill: student training", "steps");
                var rep = Distiller.Distill(teacher, studentConfig, positions, dc, game.Symmetry, seed, Console.WriteLine, progress.Callback);
                Console.WriteLine($"teacher {rep.TeacherParameters:N0} params → student {rep.StudentParameters:N0} params ({kind} {width}x{blocks}); " +
                    $"top-1 agreement on held-out positions {rep.InitialAgreement:P1} → {rep.Agreement:P1} [{sw.Elapsed.TotalSeconds:F1}s]");
                Models.Save(game, rep.Student, outPath, "distilled", new Dictionary<string, string> { ["agreement"] = rep.Agreement.ToString("F4") });
                Console.WriteLine("student → " + outPath);
                if (evalGames > 0)
                {
                    var arena = new Arena<TState, TAction>(game, new SelfPlayConfig { Threads = threads }) { Progress = ProgressLine.FromArgs("distill: student vs teacher", "games", progressOptions).Callback };
                    var a = PlayerModel<TState, TAction>.FromNetwork("student", rep.Student, game, TrainCommand.Search(game, sims), threads);
                    var res = arena.Play(a, model, evalGames, seed + 7);
                    Console.WriteLine($"student vs teacher ({sims} sims each): {res}");
                }
                return 0;
            }
        }
    }

    // ------------------------------------------------------------------
    // offline
    // ------------------------------------------------------------------

    internal sealed class OfflineCommand : ICommand
    {
        public string Name => "offline";

        public string Summary => "プレイログ（.gmr）から模倣学習・オフライン強化学習する";

        public string Usage => @"gamemind offline --rules <game> --logs <a.gmr,b.gmr | dir> --out <model.gmm> [options]
  --mode bc|filtered|awr     模倣（既定 awr：advantage-weighted）
  --min-rating <x> --max-rating <x>   強さ（メタデータの players[i].rating）で手を選ぶ
  --filter-min-return <x>    filtered の結果の下限（既定 0：勝った側の手だけ）
  --awr-beta <x>             AWR の温度（既定 0.5）
  --epochs <n> --batch <n> --lr <x> --seed <n>
  --network <spec>           ネットの構成。ゲームの既定に重ねる（大きさの名前・JSON・JSON ファイル。gamemind network で確認）
  --init <model.gmm>         初期の重み
  --eval-games <n> --eval-sims <n>   学習後に純 MCTS と対戦（0 で無効）
  " + ProgressLine.Help + @"
できたモデルは gamemind train --init <model.gmm> で自己対戦学習に引き継げる";

        public int Run(CliArgs args) => GameLoader.Load(args).Accept(new Visitor(args));

        private sealed class Visitor : IGameDefinitionVisitor<int>
        {
            private readonly CliArgs args;

            public Visitor(CliArgs args)
            {
                this.args = args;
            }

            public int Visit<TState, TAction>(GameDefinition<TState, TAction> game)
            {
                var files = ExpandLogs(args.Require("logs"));
                string outPath = args.Require("out");
                string mode = args.Get("mode", "awr").ToLowerInvariant();
                var oc = new OfflineConfig
                {
                    Mode = mode == "bc" || mode == "imitation" ? OfflineMode.Imitation : mode == "filtered" ? OfflineMode.FilteredImitation : mode == "awr" ? OfflineMode.AdvantageWeighted : throw new CliException("unknown --mode " + mode),
                    MinRating = args.GetDouble("min-rating", double.NaN),
                    MaxRating = args.GetDouble("max-rating", double.NaN),
                    FilterMinReturn = (float)args.GetDouble("filter-min-return", 0),
                    AwrBeta = (float)args.GetDouble("awr-beta", 0.5),
                    Epochs = args.GetInt("epochs", 10),
                };
                oc.Trainer.BatchSize = args.GetInt("batch", 128);
                oc.Trainer.LearningRate = (float)args.GetDouble("lr", 2e-3);
                ulong seed = (ulong)args.GetInt("seed", 1);
                string networkSpec = args.Get("network");
                string init = args.Get("init");
                int evalGames = args.GetInt("eval-games", 0);
                int evalSims = args.GetInt("eval-sims", 100);
                var progressOptions = ProgressOptions.From(args);
                args.Get("rules"); args.Get("settings"); args.Get("game");
                args.WarnUnused();

                var games = new List<GmrGame>();
                GmrHeader header = null;
                foreach (var f in files)
                {
                    var list = GmrFormat.ReadAll(f, out var h, ProgressLine.FromArgs("offline: reading " + Path.GetFileName(f), "MB", progressOptions).Callback);
                    var diff = GmrFormat.FindDifferences(h, game.Encoder.Shape, game.ActionSpace.Size, game.Rules.PlayerCount, game.SchemaVersion);
                    if (diff.Count > 0) throw new CliException(f + " does not match game '" + game.Name + "': " + string.Join("; ", diff));
                    header = h;
                    games.AddRange(list);
                }
                if (header == null) throw new CliException("no .gmr files");
                var netConfig = NetworkSpec.Resolve(game.CreateNetworkConfig(), null, networkSpec) ?? game.CreateNetworkConfig();
                TrainingHeads.AddTo(netConfig, game.AuxiliaryTargets);
                var net = Network.Create(netConfig, seed);
                if (init != null) AlphaZeroPipeline<TState, TAction>.CopyMatching(Models.LoadModel(game, init).Network, net);
                var data = OfflineDataset.Build(header, games, oc, TrainingHeads.From(netConfig));
                Console.WriteLine($"{files.Count} file(s), {data.Games} games, {data.Decisions} decisions used ({data.Skipped} filtered out by rating); mode {oc.Mode}");
                var sw = Stopwatch.StartNew();
                var rep = OfflineTrainer.Train(net, data, oc, game.Symmetry, seed, Console.WriteLine, ProgressLine.FromArgs("offline " + oc.Mode, "steps", progressOptions).Callback);
                Console.WriteLine($"{rep.Steps} steps in {sw.Elapsed.TotalSeconds:F1}s; validation top-1 (matches the logged move) {rep.ValidationAccuracy:P1}; policy targets on {rep.PolicyFraction:P0} of decisions");
                Models.Save(game, net, outPath, "offline-" + oc.Mode);
                Console.WriteLine("model → " + outPath);
                if (evalGames > 0)
                {
                    var arena = new Arena<TState, TAction>(game, new SelfPlayConfig { Threads = 4 }) { Progress = ProgressLine.FromArgs("offline: eval", "games", progressOptions).Callback };
                    var a = PlayerModel<TState, TAction>.FromNetwork("offline", net, game, TrainCommand.Search(game, evalSims), 4);
                    var res = arena.Play(a, Models.FromSpec(game, "mcts", evalSims, 4), evalGames, seed + 3);
                    Console.WriteLine($"offline model vs pure MCTS ({evalSims} sims each): {res}");
                }
                return 0;
            }

            private static List<string> ExpandLogs(string spec)
            {
                var list = new List<string>();
                foreach (var part in spec.Split(','))
                {
                    if (Directory.Exists(part)) list.AddRange(Directory.GetFiles(part, "*.gmr").OrderBy(x => x, StringComparer.Ordinal));
                    else if (File.Exists(part)) list.Add(part);
                    else throw new CliException("log not found: " + part);
                }
                return list;
            }
        }
    }

    // ------------------------------------------------------------------
    // record
    // ------------------------------------------------------------------

    internal sealed class RecordCommand : ICommand
    {
        public string Name => "record";

        public string Summary => "2 つのモデルを対戦させてプレイログ（.gmr）を作る（オフライン学習の試験用）";

        public string Usage => @"gamemind record --rules <game> --a <model> --b <model> --out <logs.gmr> [options]
  " + Models.SpecHelp + @"
  --games <n> --sims <n> --sims-a <n> --sims-b <n> --threads <n> --seed <n>
  --rating-a <x> --rating-b <x>   ログに書く強さ（既定 1500）
  " + ProgressLine.Help;

        public int Run(CliArgs args) => GameLoader.Load(args).Accept(new Visitor(args));

        private sealed class Visitor : IGameDefinitionVisitor<int>
        {
            private readonly CliArgs args;

            public Visitor(CliArgs args)
            {
                this.args = args;
            }

            public int Visit<TState, TAction>(GameDefinition<TState, TAction> game)
            {
                int sims = args.GetInt("sims", 100);
                int threads = args.GetInt("threads", 4);
                int games = args.GetInt("games", 100);
                ulong seed = (ulong)args.GetInt("seed", 1);
                var a = Models.FromSpec(game, args.Require("a"), args.GetInt("sims-a", sims), threads);
                var b = Models.FromSpec(game, args.Require("b"), args.GetInt("sims-b", sims), threads);
                double ra = args.GetDouble("rating-a", 1500), rb = args.GetDouble("rating-b", 1500);
                string outPath = args.Require("out");
                var progressOptions = ProgressOptions.From(args);
                args.Get("rules"); args.Get("settings"); args.Get("game");
                args.WarnUnused();

                var arena = new Arena<TState, TAction>(game, new SelfPlayConfig { Threads = threads }) { Progress = ProgressLine.FromArgs("record", "games", progressOptions).Callback };
                var played = arena.PlayGames(a, b, games, seed);
                var rules = game.Rules;
                var players = new ActionBuffer<int>(4);
                var scratch = new ActionBuffer<TAction>(64);
                var joint = new TAction[rules.PlayerCount];
                var result = new MatchResult();
                using (var rec = GameRecorder<TState, TAction>.Create(outPath, game))
                {
                    for (int g = 0; g < played.Length; g++)
                    {
                        var log = played[g].Log;
                        int seatA = arena.ModelSeat(g);
                        var meta = JsonValue.NewObject();
                        var arr = JsonValue.NewArray();
                        for (int p = 0; p < rules.PlayerCount; p++)
                        {
                            var o = JsonValue.NewObject();
                            o.Set("name", p == seatA ? a.Name : b.Name);
                            o.Set("rating", p == seatA ? ra : rb);
                            arr.Add(o);
                        }
                        meta.Set("players", arr);
                        rec.BeginGame(meta);
                        var state = game.CreateInitialState(log.Variant, new Xoshiro256(GameLog.InitialSeed(log.Seed)));
                        var env = new Xoshiro256(GameLog.EnvironmentSeed(log.Seed));
                        int pos = 0;
                        for (int t = 0; t < log.StepSizes.Count; t++)
                        {
                            players.Clear();
                            rules.GetActivePlayers(state, players);
                            for (int k = 0; k < players.Count; k++)
                            {
                                joint[k] = game.ActionFromIndex(state, players[k], log.Actions[pos + k], scratch);
                                rec.RecordDecision(state, players[k], joint[k]);
                            }
                            pos += players.Count;
                            rules.Step(state, new ReadOnlySpan<TAction>(joint, 0, players.Count), env);
                            rec.NextStep();
                        }
                        rec.EndGame(state, played[g].Returns);
                        result.Add(Arena<TState, TAction>.ScoreOf(played[g], seatA));
                    }
                }
                Console.WriteLine($"recorded {played.Length} games → {outPath} ({a.Name} vs {b.Name}: {result})");
                return 0;
            }
        }
    }
}
