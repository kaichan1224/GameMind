using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using GameMind.Balance;
using GameMind.Llm;
using GameMind.Neural;
using GameMind.Samples.CommandBattle;
using GameMind.Samples.Training;
using GameMind.Training;

namespace GameMind.Cli
{
    // ------------------------------------------------------------------
    // balance：AI どうしの対局でバランスと面白さを測り、数値を調整する
    // ------------------------------------------------------------------

    internal sealed class BalanceCommand : ICommand
    {
        public string Name => "balance";

        public string Summary => "AI どうしの対局でバランスと面白さを測り、数値を調整する（data / report / tune / sensitivity / boundary / explore / advise）";

        public string Usage => @"gamemind balance <action> --rules <game> [options]
  data          数値の表を JSON に書き出す（--out）。編集して --data で読ませる（battle）
  report        対局させて、公平さ・面白さの指標と問題点を出す
  tune          目的関数（公平さ＋面白さ＋変更の小ささ）を小さくする数値を探す。--out に調整後の表
  sensitivity   数値を 1 つずつ ±--fraction 動かしたときの指標の変化
  boundary      --param を動かして、--metric が --threshold をまたぐ値を探す
  explore       MAP-Elites：--x と --y の指標の格子ごとに良い案を集める
  advise        Claude 用の要求を書く（--prompt-out）、応答（--answer）の案を対局で検証する

共通
  --data <json>         数値の表（gamemind balance data で書き出した形、または {""overrides"": {...}}）
  --games <n>           1 回の測定の対局数（既定 400）
  --sims <n>            AI の 1 手あたりのシミュレーション回数（既定 200）
  --skill <n>           腕前の差を測る対局数（弱い AI と、既定 0 = 測らない）
  --target <p>          測定の AI を「接戦を狙う AI」にする（勝ちすぎそうなら推定勝率 p に近い手を選ぶ。例 0.6）
  --threads <n>         並列の対局数（既定 4）
  --seed <n>            乱数の種（同じ種なら同じ結果）
  --params <patterns>   対象の数値（カンマ区切り、* は任意、例 species.*.speed,move.HeavyBlow.*）
  --range <fraction>    対象の数値の範囲を今の値 ±割合に狭める（例 0.3）
  --objective <json>    目的関数（ファイルか JSON 文字列。既定は公平さ＋面白さ＋変更の小ささ）
  --dead-actions        ほとんど使われない行動を問題点に挙げる（技・カードのような行動のゲーム向け。battle は既定で有効）
  --ignore-actions <s>  この文字列で始まる行動を「使われない行動」の判定から外す（battle の既定は 交代）
  --json <path>         結果を JSON で書く
tune         --generations 8 --population 8 --candidate-games 400 --confirm-games <--games> --step 0.15 --out <data.json>
             --algorithm es|beam|sa|ga|random（既定 es：進化戦略。beam は --width / --expand、sa は --temperature も）
sensitivity  --fraction 0.1
boundary     --param <name> --metric <name> --threshold <v> [--steps 6]
explore      --x leadChanges:0:3 --y meanLength:5:40 [--bins 4 --iterations 40] [--out-dir <dir>]
advise       --prompt-out <request.json> | --answer <response.json> [--out <data.json>]
指標の名前：" + string.Join(", ", BalanceMetrics.Names) + ", seat:N, option:名前, action:名前";

        public int Run(CliArgs args)
        {
            if (args.Positional.Count == 0) throw new CliException("choose an action: data, report, tune, sensitivity, boundary, explore, advise");
            return GameLoader.Load(args).Accept(new Visitor(args, args.Positional[0]));
        }

        private sealed class Visitor : IGameDefinitionVisitor<int>
        {
            private readonly CliArgs args;
            private readonly string action;

            public Visitor(CliArgs args, string action)
            {
                this.args = args;
                this.action = action;
            }

            public int Visit<TState, TAction>(GameDefinition<TState, TAction> game)
            {
                args.Get("rules"); args.Get("settings"); args.Get("game");
                var subject = CreateSubject(game, args.Get("data"));
                switch (action)
                {
                    case "data": return Data(subject);
                    case "report": return Report(subject);
                    case "tune": return Tune(subject);
                    case "sensitivity": return Sensitivity(subject);
                    case "boundary": return Boundary(subject);
                    case "explore": return Explore(subject);
                    case "advise": return Advise(subject);
                    default: throw new CliException("unknown action: " + action + " (data, report, tune, sensitivity, boundary, explore, advise)");
                }
            }

            private static IBalanceSubject<TState, TAction> CreateSubject<TState, TAction>(GameDefinition<TState, TAction> game, string data)
            {
                if (game is BattleGame bg)
                {
                    var table = bg.Table;
                    if (data != null)
                    {
                        try
                        {
                            table = BattleTableJson.Read(GameLoader.LoadJson(data), table);
                        }
                        catch (Exception e) when (e is FormatException || e is ArgumentException)
                        {
                            throw new CliException("invalid battle data: " + e.Message);
                        }
                    }
                    return (IBalanceSubject<TState, TAction>)(object)new BattleBalance(table);
                }
                if (data != null) throw new CliException("--data is supported only for games with editable data (battle)");
                return new PlainBalanceSubject<TState, TAction>(game);
            }

            private BalanceRunConfig RunConfig(string subjectName)
            {
                var c = new BalanceRunConfig
                {
                    Games = args.GetInt("games", 400),
                    Threads = args.GetInt("threads", 4),
                    Seed = (ulong)args.GetInt("seed", 1),
                    Player = BalancePlayer.Strong(args.GetInt("sims", 200)),
                };
                double target = args.GetDouble("target", double.NaN);
                if (!double.IsNaN(target))
                {
                    if (!(target > 0 && target < 1)) throw new CliException("--target must be between 0 and 1");
                    c.Player = new BalancePlayer("rival", new Difficulty { Simulations = args.GetInt("sims", 200), TargetWinRate = (float)target });
                }
                int skill = args.GetInt("skill", 0);
                if (skill > 0)
                {
                    c.Rival = BalancePlayer.Weak(Math.Max(1, args.GetInt("sims", 200) / 12));
                    c.SkillGames = skill;
                }
                string ignore = args.Get("ignore-actions", subjectName == "battle" ? "交代" : null);
                c.Thresholds = new BalanceThresholds
                {
                    IgnoreActionPrefix = ignore,
                    DetectDeadActions = args.GetBool("dead-actions", subjectName == "battle"),
                };
                if (c.Games <= 0) throw new CliException("--games must be positive");
                return c;
            }

            private ParameterSpace Space(ParameterSpace full, bool requireSmall)
            {
                var patterns = args.Get("params");
                ParameterSpace s;
                try
                {
                    s = full.Select(patterns);
                }
                catch (ArgumentException e)
                {
                    throw new CliException(e.Message);
                }
                double range = args.GetDouble("range", 0);
                if (range > 0) s = s.Around(range);
                if (requireSmall && s.Count > 24)
                    throw new CliException(s.Count + " parameters is too many to tune at once; choose some with --params (e.g. species.*.speed,move.HeavyBlow.*)");
                return s;
            }

            private BalanceObjective Objective()
            {
                try
                {
                    return BalanceObjective.FromJson(GameLoader.LoadJson(args.Get("objective")));
                }
                catch (Exception e) when (e is FormatException || e is ArgumentException)
                {
                    throw new CliException("invalid objective: " + e.Message);
                }
            }

            private int Data<TState, TAction>(IBalanceSubject<TState, TAction> subject)
            {
                string outPath = args.Get("out");
                args.WarnUnused();
                if (!(subject is IBalanceData data)) throw new CliException(subject.Name + " has no editable data (supported: battle)");
                var space = subject.CreateParameterSpace();
                string text = BalanceJson.Pretty(data.ExportData(space.Defaults()));
                if (outPath != null)
                {
                    File.WriteAllText(outPath, text);
                    Console.WriteLine("wrote " + outPath + "（" + space.Count + " 項目）");
                }
                else Console.Write(text);
                return 0;
            }

            private int Report<TState, TAction>(IBalanceSubject<TState, TAction> subject)
            {
                var config = RunConfig(subject.Name);
                string json = args.Get("json");
                args.WarnUnused();
                var sim = new BalanceSimulator<TState, TAction>(subject, config);
                var report = sim.Run();
                Console.Write(report.ToText());
                if (json != null) File.WriteAllText(json, BalanceJson.Pretty(report.ToJson(sim.Space)));
                return 0;
            }

            private int Tune<TState, TAction>(IBalanceSubject<TState, TAction> subject)
            {
                var config = RunConfig(subject.Name);
                var sim = new BalanceSimulator<TState, TAction>(subject, config);
                if (sim.Space.Count == 0) throw new CliException(subject.Name + " has no tunable parameters");
                var space = Space(sim.Space, true);
                var objective = Objective();
                var options = new TunerOptions
                {
                    Generations = args.GetInt("generations", 8),
                    Population = args.GetInt("population", 8),
                    GamesPerCandidate = args.GetInt("candidate-games", 400),
                    ConfirmGames = args.GetInt("confirm-games", config.Games),
                    InitialStep = args.GetDouble("step", 0.15),
                    Seed = config.Seed,
                    Algorithm = args.Get("algorithm", "es"),
                    Settings = new GameMind.Optimization.OptimizerSettings
                    {
                        BeamWidth = args.GetInt("width", 0),
                        Expansions = args.GetInt("expand", 0),
                        Temperature = args.GetDouble("temperature", 0),
                    },
                    Progress = p => Console.Error.WriteLine($"  世代 {p.Generation}/{p.Generations}  この世代の最良 {p.GenerationBest:F4}  これまでの最良 {p.BestLoss:F4}  幅 {p.Step:F3}  対局 {p.GamesPlayed}"),
                };
                string outPath = args.Get("out"), json = args.Get("json");
                args.WarnUnused();
                if (Array.IndexOf(GameMind.Optimization.Optimizers.Names, options.Algorithm) < 0)
                    throw new CliException("unknown --algorithm: " + options.Algorithm + " (" + string.Join(", ", GameMind.Optimization.Optimizers.Names) + ")");
                Console.Error.WriteLine($"アルゴリズム {options.Algorithm}（{GameMind.Optimization.Optimizers.Describe(options.Algorithm)}）");
                Console.Error.WriteLine($"調整する数値 {space.Count} 個、{options.Generations} 世代 × {options.Population} 候補 × {options.GamesPerCandidate} 局（確かめ直し {options.ConfirmGames} 局）");
                var tuner = new BalanceTuner<TState, TAction>(sim, space, objective, options);
                var result = tuner.Run();
                Console.WriteLine(FormatTune(result));
                if (result.Improved)
                {
                    var surrogateText = ExplainText(result);
                    if (surrogateText.Length > 0) Console.WriteLine(surrogateText);
                }
                if (outPath != null && subject is IBalanceData data)
                {
                    File.WriteAllText(outPath, BalanceJson.Pretty(data.ExportData(result.FullValues)));
                    Console.WriteLine("wrote " + outPath);
                }
                if (json != null)
                {
                    var o = JsonValue.NewObject()
                        .Set("algorithm", result.Algorithm)
                        .Set("improved", result.Improved)
                        .Set("gamesPlayed", result.GamesPlayed)
                        .Set("baselineLoss", result.Baseline.Loss)
                        .Set("bestLoss", result.Best.Loss)
                        .Set("changes", Changes(result.Changes))
                        .Set("confirmedOnHoldout", result.ConfirmedOnHoldout)
                        .Set("holdoutBaselineLoss", result.BaselineHoldout.Loss)
                        .Set("holdoutBestLoss", result.BestHoldout.Loss)
                        .Set("baseline", result.BaselineHoldout.Report.ToJson(sim.Space))
                        .Set("best", result.BestHoldout.Report.ToJson(sim.Space));
                    File.WriteAllText(json, BalanceJson.Pretty(o));
                }
                return 0;
            }

            private static JsonValue Changes(List<ParameterChange> changes)
            {
                var arr = JsonValue.NewArray();
                foreach (var c in changes) arr.Add(JsonValue.NewObject().Set("parameter", c.Name).Set("from", c.From).Set("to", c.To));
                return arr;
            }

            internal static string FormatTune(TuneResult r)
            {
                var sb = new StringBuilder();
                sb.AppendLine($"■ 調整の結果（{r.Algorithm}、対局 {r.GamesPlayed} 局）");
                sb.AppendLine($"  目的関数  {r.Baseline.Loss:F4} → {r.Best.Loss:F4}（調整に使った種）" + (r.Improved ? "" : "：今の値より良い案は見つかりませんでした"));
                if (r.Improved)
                    sb.AppendLine($"  検証      {r.BaselineHoldout.Loss:F4} → {r.BestHoldout.Loss:F4}（別の種で測り直し）" + (r.ConfirmedOnHoldout ? "" : "：別の種では改善を確認できませんでした（対局数を増やしてください）"));
                if (r.Improved)
                {
                    sb.AppendLine("  変更：");
                    foreach (var c in r.Changes) sb.AppendLine("    " + c);
                }
                sb.AppendLine();
                var before = r.BaselineHoldout.Report;
                var after0 = r.BestHoldout.Report;
                sb.AppendLine("  指標（別の種で測り直し）  調整前          調整後");
                Row(sb, "席 0 の得点", before.Seats[0].Mean, after0.Seats[0].Mean, true);
                Row(sb, "選択肢の得点の最大のずれ", BalanceMetrics.Get(before, "imbalance"), BalanceMetrics.Get(after0, "imbalance"), true);
                Row(sb, "逆転の回数", before.Fun.LeadChanges, after0.Fun.LeadChanges, false);
                Row(sb, "勝負が決まる位置", before.Fun.DecidedAt, after0.Fun.DecidedAt, true);
                Row(sb, "劣勢からの勝ち", before.Fun.ComebackRate, after0.Fun.ComebackRate, true);
                Row(sb, "勝敗がついた割合", before.DecisiveRate, after0.DecisiveRate, true);
                Row(sb, "手数", before.Fun.MeanLength, after0.Fun.MeanLength, false);
                sb.AppendLine();
                sb.AppendLine("  選択肢の得点（調整前 → 調整後）");
                foreach (var o in before.Options)
                {
                    var after = after0.Option(o.Label);
                    sb.AppendLine($"    {o.Label,-12} {o.Score.Mean * 100,5:F1}% → {(after == null ? double.NaN : after.Score.Mean * 100),5:F1}%");
                }
                var issues = after0.Issues;
                sb.AppendLine();
                sb.AppendLine("  調整後の問題点：" + (issues.Count == 0 ? "なし" : issues.Count + " 件"));
                foreach (var i in issues) sb.AppendLine("    - " + i.Message);
                return sb.ToString();
            }

            private static void Row(StringBuilder sb, string name, double a, double b, bool pct)
            {
                string f(double v) => pct ? (v * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%" : v.ToString("0.00", CultureInfo.InvariantCulture);
                int w = 0;
                foreach (char c in name) w += c > 0x2E7F ? 2 : 1;
                sb.Append("  ").Append(name).Append(new string(' ', Math.Max(1, 24 - w))).Append(f(a).PadRight(16)).AppendLine(f(b));
            }

            private static string ExplainText(TuneResult r)
            {
                if (r.Space.Count > 24 || r.History.Count < 6) return "";
                try
                {
                    var model = BalanceSurrogate.Fit(r.Space, r.History, "loss");
                    var contrib = model.Explain(r.Best.Values);
                    var sb = new StringBuilder();
                    sb.AppendLine($"  目的関数の改善の内訳（代理モデル R² {model.RSquared:F2} の Shapley 値。負が改善）");
                    int n = 0;
                    foreach (var c in contrib)
                    {
                        if (Math.Abs(c.Value) < 1e-4 || n++ >= 8) continue;
                        sb.AppendLine($"    {c.Parameter,-32} {c.Value:+0.0000;-0.0000}");
                    }
                    return sb.ToString();
                }
                catch (ArgumentException)
                {
                    return "";
                }
            }

            private int Sensitivity<TState, TAction>(IBalanceSubject<TState, TAction> subject)
            {
                var config = RunConfig(subject.Name);
                var sim = new BalanceSimulator<TState, TAction>(subject, config);
                if (sim.Space.Count == 0) throw new CliException(subject.Name + " has no tunable parameters");
                var space = Space(sim.Space, false);
                double fraction = args.GetDouble("fraction", 0.1);
                var objective = Objective();
                string json = args.Get("json");
                args.WarnUnused();
                Console.Error.WriteLine($"{space.Count} 個の数値を ±{fraction:P0} ずつ動かす（{2 * space.Count * config.Games} 局）");
                var entries = new BalanceExplorer<TState, TAction>(sim, space).Sensitivity(fraction, config.Games, config.Seed, objective);
                Console.WriteLine("■ 感度（上げた − 下げた。選択肢・席の得点の変化が大きい順）");
                foreach (var e in entries)
                {
                    var sb = new StringBuilder();
                    sb.Append($"  {e.Parameter} {BalanceParameter.Format(e.Low)}→{BalanceParameter.Format(e.High)}  目的関数 {e.LossDelta:+0.000;-0.000}  ");
                    for (int i = 0; i < e.Effects.Count && i < 4; i++)
                        sb.Append(i == 0 ? "" : "、").Append(e.Effects[i].Key).Append(' ').Append(e.Effects[i].Value.ToString("+0.000;-0.000", CultureInfo.InvariantCulture));
                    Console.WriteLine(sb.ToString());
                }
                if (json != null)
                {
                    var arr = JsonValue.NewArray();
                    foreach (var e in entries)
                    {
                        var eff = JsonValue.NewObject();
                        foreach (var kv in e.Effects) eff.Set(kv.Key, Math.Round(kv.Value, 4));
                        arr.Add(JsonValue.NewObject().Set("parameter", e.Parameter).Set("low", e.Low).Set("high", e.High).Set("lossDelta", Math.Round(e.LossDelta, 4)).Set("effects", eff));
                    }
                    File.WriteAllText(json, BalanceJson.Pretty(arr));
                }
                return 0;
            }

            private int Boundary<TState, TAction>(IBalanceSubject<TState, TAction> subject)
            {
                var config = RunConfig(subject.Name);
                var sim = new BalanceSimulator<TState, TAction>(subject, config);
                string param = args.Require("param"), metric = args.Require("metric");
                double threshold = args.GetDouble("threshold", double.NaN);
                if (double.IsNaN(threshold)) throw new CliException("--threshold is required");
                int steps = args.GetInt("steps", 6);
                args.Get("params"); args.Get("range");
                args.WarnUnused();
                var space = Space(sim.Space, false);
                BoundaryResult r;
                try
                {
                    r = new BalanceExplorer<TState, TAction>(sim, space).Boundary(param, metric, threshold, config.Games, config.Seed, steps);
                }
                catch (ArgumentException e)
                {
                    throw new CliException(e.Message);
                }
                Console.WriteLine($"■ 境界：{param} を動かしたときの {metric}（しきい値 {BalanceParameter.Format(threshold)}）");
                foreach (var p in r.Points) Console.WriteLine($"  {param} = {BalanceParameter.Format(p.Key),-8} → {metric} = {p.Value:0.000}");
                Console.WriteLine(r.Found ? $"  境界はおよそ {param} = {BalanceParameter.Format(r.Value)}" : "  範囲の中ではしきい値をまたぎませんでした");
                return 0;
            }

            private int Explore<TState, TAction>(IBalanceSubject<TState, TAction> subject)
            {
                var config = RunConfig(subject.Name);
                var sim = new BalanceSimulator<TState, TAction>(subject, config);
                if (sim.Space.Count == 0) throw new CliException(subject.Name + " has no tunable parameters");
                var space = Space(sim.Space, true);
                var objective = Objective();
                ParseAxis(args.Get("x", "leadChanges:0:3"), out string xn, out double x0, out double x1);
                ParseAxis(args.Get("y", "meanLength:5:40"), out string yn, out double y0, out double y1);
                int bins = args.GetInt("bins", 4), iterations = args.GetInt("iterations", 40);
                double step = args.GetDouble("step", 0.15);
                string outDir = args.Get("out-dir");
                args.WarnUnused();
                Console.Error.WriteLine($"MAP-Elites：{xn} × {yn}、{bins}×{bins} マス、{iterations} 案 × {config.Games} 局");
                var cells = new BalanceExplorer<TState, TAction>(sim, space).MapElites(objective, xn, x0, x1, yn, y0, y1, bins, iterations, config.Games, config.Seed, step);
                Console.WriteLine($"■ 性格の違う案（目的関数の小さい順、{cells.Count} マス）");
                int k = 0;
                foreach (var c in cells)
                {
                    k++;
                    Console.WriteLine($"  案 {k}：{xn} {c.DescriptorX:0.00}、{yn} {c.DescriptorY:0.00}、目的関数 {c.Candidate.Loss:F4}、最大の偏り {BalanceMetrics.Get(c.Candidate.Report, "imbalance") * 100:0.0}pt");
                    foreach (var ch in space.Changes(c.Candidate.Values)) Console.WriteLine("      " + ch);
                    if (outDir != null && subject is IBalanceData data)
                    {
                        Directory.CreateDirectory(outDir);
                        File.WriteAllText(Path.Combine(outDir, $"elite-{k}.json"), BalanceJson.Pretty(data.ExportData(space.Expand(c.Candidate.Values))));
                    }
                }
                return 0;
            }

            private static void ParseAxis(string spec, out string name, out double min, out double max)
            {
                var parts = spec.Split(':');
                if (parts.Length != 3 || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out min) ||
                    !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out max) || !(max > min))
                    throw new CliException("axis must be name:min:max (e.g. leadChanges:0:3): " + spec);
                name = parts[0];
            }

            private int Advise<TState, TAction>(IBalanceSubject<TState, TAction> subject)
            {
                var config = RunConfig(subject.Name);
                var sim = new BalanceSimulator<TState, TAction>(subject, config);
                if (sim.Space.Count == 0) throw new CliException(subject.Name + " has no tunable parameters");
                var space = Space(sim.Space, false);
                var objective = Objective();
                string promptOut = args.Get("prompt-out"), answer = args.Get("answer"), outPath = args.Get("out");
                args.WarnUnused();
                if ((promptOut == null) == (answer == null)) throw new CliException("use either --prompt-out <path> or --answer <path>");
                var advisor = new LlmBalanceAdvisor(new NoClient(), subject is BattleBalance ? BattleBalance.Description : "");
                if (promptOut != null)
                {
                    var report = sim.Run(space.Expand(space.Defaults()));
                    var request = advisor.BuildRequest(report, space, objective.Evaluate(report, space, space.Defaults()));
                    var o = JsonValue.NewObject().Set("system", request.System).Set("user", request.User).Set("jsonSchema", JsonValue.Parse(request.JsonSchema)).Set("maxTokens", request.MaxTokens);
                    File.WriteAllText(promptOut, BalanceJson.Pretty(o));
                    Console.Write(report.ToText());
                    Console.WriteLine("wrote " + promptOut + "（Claude に送り、応答を --answer で検証する）");
                    return 0;
                }
                var warnings = new List<string>();
                List<BalanceProposal> proposals;
                try
                {
                    proposals = advisor.Parse(File.ReadAllText(answer), space, warnings);
                }
                catch (LlmException e)
                {
                    throw new CliException("cannot read the answer: " + e.Message);
                }
                foreach (var w in warnings) Console.Error.WriteLine("warning: " + w);
                if (proposals.Count == 0) throw new CliException("the answer has no usable proposal");
                var candidates = new List<double[]> { space.Defaults() };
                foreach (var p in proposals) candidates.Add(p.Values);
                var results = new BalanceExplorer<TState, TAction>(sim, space).Compare(objective, candidates, config.Games, config.Seed);
                Console.WriteLine("■ 案の検証（同じ種で " + config.Games + " 局ずつ、目的関数の小さい順）");
                foreach (var r in results)
                {
                    string name = r.Generation == 0 ? "今の値" : proposals[r.Generation - 1].Name;
                    Console.WriteLine($"  {name}：目的関数 {r.Loss:F4}、最大の偏り {BalanceMetrics.Get(r.Report, "imbalance") * 100:0.0}pt、逆転 {r.Report.Fun.LeadChanges:0.00}、問題点 {r.Report.Issues.Count} 件");
                    if (r.Generation > 0)
                    {
                        var p = proposals[r.Generation - 1];
                        foreach (var c in p.Changes) Console.WriteLine("      " + c);
                        if (p.Rationale.Length > 0) Console.WriteLine("      理由：" + p.Rationale);
                        if (p.ExpectedEffect.Length > 0) Console.WriteLine("      期待：" + p.ExpectedEffect);
                    }
                }
                var best = results[0];
                if (outPath != null && best.Generation > 0 && subject is IBalanceData data)
                {
                    File.WriteAllText(outPath, BalanceJson.Pretty(data.ExportData(space.Expand(best.Values))));
                    Console.WriteLine("wrote " + outPath + "（" + proposals[best.Generation - 1].Name + "）");
                }
                else if (outPath != null) Console.WriteLine("今の値より良い案はありませんでした（" + outPath + " は書いていません）");
                return 0;
            }
        }

        /// <summary>CLI は API を呼ばない（要求の書き出しと応答の解析だけ）。</summary>
        private sealed class NoClient : ILlmClient
        {
            public System.Threading.Tasks.Task<LlmResponse> CompleteAsync(LlmRequest request, System.Threading.CancellationToken cancellationToken = default) =>
                throw new NotSupportedException("the CLI does not call the API");
        }
    }
}
