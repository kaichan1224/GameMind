using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using GameMind.Explainability;
using GameMind.Neural;
using GameMind.Training;

namespace GameMind.Cli
{
    // ------------------------------------------------------------------
    // export
    // ------------------------------------------------------------------

    /// <summary>
    /// 学習済みのモデル（.gmm か学習のチェックポイント）を、配布用の .gmm に書き出す。精度（fp32 / fp16 / int8）・スキーマの版・
    /// 検証用サンプル（ゲームを指定すれば実際の局面から作る）を指定できる。
    /// </summary>
    internal sealed class ExportCommand : ICommand
    {
        public string Name => "export";

        public string Summary => "量子化・検証データ付きで配布用の .gmm を書き出す";

        public string Usage => @"gamemind export <model.gmm | checkpoint.ckpt> --out <file.gmm> [options]
  --precision fp32|fp16|int8   重みの保存精度（既定 fp16）
  --schema <text>              互換性の指紋に入れるスキーマの版（既定は元のモデルの値）
  --rules <game> [--settings <json>]
                               ゲームを指定すると、互換性を検査し、検証用サンプルをランダム対局の局面から作る（.ckpt では必須）
  --samples <n>                検証用サンプルの数（既定 32）
  --seed <n>                   サンプル局面を作る乱数のシード（既定 1）
  --tolerance <x>              書き出し後に読み直して、元のモデル（fp32）との出力の差がこれを超えたら失敗（既定: fp32 1e-5, fp16 0.02, int8 0.1）
  --meta key=value[,key=value] メタデータの追加";

        public int Run(CliArgs args)
        {
            if (args.Positional.Count != 1) throw new CliException("usage: " + Usage.Split('\n')[0]);
            string input = args.Positional[0];
            if (!File.Exists(input)) throw new CliException("input not found: " + input);
            if (args.Has("rules"))
            {
                var game = GameLoader.Load(args);
                return game.Accept(new Visitor(args, input));
            }
            if (input.EndsWith(".ckpt", StringComparison.OrdinalIgnoreCase)) throw new CliException("exporting a checkpoint needs --rules (the game it was trained on)");
            var model = ModelIo.Load(input);
            return ModelIo.Export(args, input, model.Network, model.Fingerprint.SchemaVersion, model.Metadata, null);
        }

        private sealed class Visitor : IGameDefinitionVisitor<int>
        {
            private readonly CliArgs args;
            private readonly string input;

            public Visitor(CliArgs args, string input)
            {
                this.args = args;
                this.input = input;
            }

            public int Visit<TState, TAction>(GameDefinition<TState, TAction> game)
            {
                Network network;
                IReadOnlyDictionary<string, string> metadata = null;
                string schema = game.SchemaVersion;
                if (input.EndsWith(".ckpt", StringComparison.OrdinalIgnoreCase))
                {
                    var pipeline = AlphaZeroPipeline<TState, TAction>.Resume(game, input);
                    network = pipeline.PlayNetwork;
                    metadata = new Dictionary<string, string> { ["iteration"] = pipeline.Iteration.ToString(CultureInfo.InvariantCulture) };
                }
                else
                {
                    var model = Models.LoadModel(game, input);
                    network = model.Network;
                    metadata = model.Metadata;
                    schema = model.Fingerprint.SchemaVersion;
                }
                var inputs = new List<float[]>();
                var tokens = new List<int>();
                int count = args.GetInt("samples", 32);
                ulong seed = (ulong)args.GetInt("seed", 1);
                ModelIo.SamplePositions(game, count, seed, inputs, tokens);
                var meta = new Dictionary<string, string>();
                if (metadata != null) foreach (var kv in metadata) meta[kv.Key] = kv.Value;
                meta["game"] = game.Name;
                return ModelIo.Export(args, input, network, schema, meta, new SampleSet(inputs, tokens));
            }
        }
    }

    /// <summary>検証用サンプルの入力。</summary>
    internal sealed class SampleSet
    {
        public SampleSet(List<float[]> inputs, List<int> tokenCounts)
        {
            Inputs = inputs;
            TokenCounts = tokenCounts;
        }

        public List<float[]> Inputs { get; }

        public List<int> TokenCounts { get; }
    }

    /// <summary>export / verify の共通処理。</summary>
    internal static class ModelIo
    {
        public static GameMindModel Load(string path)
        {
            if (!File.Exists(path)) throw new CliException("model not found: " + path);
            try
            {
                return GmmFormat.Load(File.ReadAllBytes(path));
            }
            catch (ModelFormatException e)
            {
                throw new CliException(path + ": " + e.Message);
            }
        }

        public static WeightPrecision ParsePrecision(string s)
        {
            switch ((s ?? "fp16").ToLowerInvariant())
            {
                case "fp32": case "float32": return WeightPrecision.Fp32;
                case "fp16": case "half": return WeightPrecision.Fp16;
                case "int8": return WeightPrecision.Int8;
                default: throw new CliException("--precision must be fp32, fp16 or int8");
            }
        }

        /// <summary>書き出し後の読み直しで許す、元のモデルとの出力の差の既定値。</summary>
        public static float DefaultTolerance(WeightPrecision p) => p == WeightPrecision.Fp32 ? 1e-5f : p == WeightPrecision.Fp16 ? 0.02f : 0.1f;

        /// <summary>ランダム対局の局面を count 個集め、各手番から見た観測をサンプル入力にする。</summary>
        public static void SamplePositions<TState, TAction>(GameDefinition<TState, TAction> game, int count, ulong seed, List<float[]> inputs, List<int> tokens)
        {
            var rng = new Xoshiro256(seed);
            var rules = game.Rules;
            var active = new ActionBuffer<int>();
            var legal = new ActionBuffer<TAction>();
            int size = game.Encoder.Shape.Size;
            int guard = 0;
            while (inputs.Count < count && guard++ < count * 50)
            {
                var state = game.VariantCount > 0 ? game.CreateInitialState(rng.NextInt(game.VariantCount), rng) : game.CreateInitialState(rng);
                int stop = rng.NextInt(Math.Max(1, Math.Min(game.MaxMoves, 60)));
                for (int ply = 0; ply <= stop && !rules.IsTerminal(state); ply++)
                {
                    active.Clear();
                    rules.GetActivePlayers(state, active);
                    if (ply == stop || inputs.Count == 0 && ply == 0)
                    {
                        int p = active.Count > 0 ? active[0] : 0;
                        var x = new float[size];
                        tokens.Add(game.Encoder.Encode(state, p, x));
                        inputs.Add(x);
                        if (inputs.Count >= count) break;
                    }
                    var joint = new TAction[active.Count];
                    for (int k = 0; k < active.Count; k++)
                    {
                        legal.Clear();
                        rules.GetLegalActions(state, active[k], legal);
                        joint[k] = legal[rng.NextInt(legal.Count)];
                    }
                    rules.Step(state, joint, rng);
                }
            }
        }

        public static int Export(CliArgs args, string input, Network network, string schema, IReadOnlyDictionary<string, string> metadata, SampleSet samples)
        {
            string output = args.Require("out");
            var precision = ParsePrecision(args.Get("precision"));
            schema = args.Get("schema", schema) ?? "";
            float tolerance = (float)args.GetDouble("tolerance", DefaultTolerance(precision));
            var meta = new Dictionary<string, string>();
            if (metadata != null) foreach (var kv in metadata) meta[kv.Key] = kv.Value;
            string extra = args.Get("meta");
            if (!string.IsNullOrEmpty(extra))
            {
                foreach (var pair in extra.Split(','))
                {
                    int eq = pair.IndexOf('=');
                    if (eq <= 0) throw new CliException("--meta expects key=value pairs: " + pair);
                    meta[pair.Substring(0, eq).Trim()] = pair.Substring(eq + 1).Trim();
                }
            }
            meta["exportedFrom"] = Path.GetFileName(input);
            meta["exported"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            args.Get("rules"); args.Get("settings"); args.Get("game"); args.Get("samples"); args.Get("seed");
            args.WarnUnused();

            var options = new GmmSaveOptions { Precision = precision, SchemaVersion = schema, Metadata = meta };
            if (samples != null && samples.Inputs.Count > 0)
            {
                options.SampleInputs = samples.Inputs;
                options.SampleTokenCounts = samples.TokenCounts;
            }
            byte[] bytes = GmmFormat.Save(network, options);
            string dir = Path.GetDirectoryName(Path.GetFullPath(output));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(output, bytes);

            // 読み直して検証：同梱サンプルの照合（保存精度での自己一致）と、元の fp32 ネットとの差（量子化の誤差）
            var loaded = GmmFormat.Load(bytes);
            float self = loaded.VerifySamples(1e-4f);
            float drift = MaxOutputDifference(network, loaded.Network, loaded.Samples);
            long fp32Size = GmmFormat.Save(network, new GmmSaveOptions
            {
                Precision = WeightPrecision.Fp32, SchemaVersion = schema, Metadata = meta,
                SampleInputs = options.SampleInputs, SampleTokenCounts = options.SampleTokenCounts, RandomSampleCount = options.RandomSampleCount,
            }).Length;
            Console.WriteLine($"wrote {output}: {bytes.Length:N0} bytes ({100.0 * bytes.Length / fp32Size:F0}% of fp32), precision {precision}, schema \"{schema}\"");
            Console.WriteLine($"  network {network.Config.Kind} {network.Config.Width}x{network.Config.Blocks}, {network.ParameterCount:N0} parameters, {loaded.Samples.Count} validation samples");
            Console.WriteLine($"  reload check: max diff {self:G3} (bundled samples), {drift:G3} vs fp32 source (tolerance {tolerance:G3})");
            if (drift > tolerance)
            {
                Console.Error.WriteLine($"error: quantization error {drift:G3} exceeds tolerance {tolerance:G3}; use a higher precision or raise --tolerance");
                return 4;
            }
            return 0;
        }

        /// <summary>2 つのネットのサンプルでの出力（方策・価値・補助）の最大の差。</summary>
        public static float MaxOutputDifference(Network a, Network b, IReadOnlyList<ValidationSample> samples)
        {
            // 出力はテープ上の領域を指すことがあるので、ネットごとに別のテープを使う
            var tapeA = new Tape(false);
            var tapeB = new Tape(false);
            var oa = a.CreateOutput();
            var ob = b.CreateOutput();
            var x = new Tensor(1, a.InputSize);
            var counts = new int[1];
            bool tokens = a.Config.Kind == NetworkKind.Transformer;
            float worst = 0f;
            foreach (var s in samples)
            {
                Array.Copy(s.Input, x.Data, x.Length);
                counts[0] = s.TokenCount;
                tapeA.Reset();
                a.Forward(tapeA, x, tokens ? counts : null, oa);
                tapeB.Reset();
                b.Forward(tapeB, x, tokens ? counts : null, ob);
                worst = Math.Max(worst, Diff(oa.Policy, ob.Policy));
                worst = Math.Max(worst, Diff(oa.Value, ob.Value));
                for (int i = 0; i < oa.Aux.Length; i++) worst = Math.Max(worst, Diff(oa.Aux[i], ob.Aux[i]));
            }
            return worst;
        }

        private static float Diff(Tensor a, Tensor b)
        {
            float m = 0f;
            for (int i = 0; i < a.Length; i++)
            {
                float d = Math.Abs(a.Data[i] - b.Data[i]);
                if (!(d <= m)) m = d;
            }
            return m;
        }
    }

    // ------------------------------------------------------------------
    // verify
    // ------------------------------------------------------------------

    /// <summary>.gmm を読み、形式・CRC・同梱サンプルでの推論照合・（ゲームを指定すれば）互換性の指紋を検査する。</summary>
    internal sealed class VerifyCommand : ICommand
    {
        public string Name => "verify";

        public string Summary => ".gmm の形式・推論照合・互換性を検査する";

        public string Usage => @"gamemind verify <model.gmm> [options]
  --tolerance <x>             同梱サンプルとの出力の差の許容値（既定 1e-3）
  --rules <game> [--settings <json>]   ゲームとの互換性（エンコーダの形・行動空間・プレイヤー数・スキーマの版）も検査する
  --schema <text>             ゲームのスキーマの版の代わりにこの値と比べる
終了コード: 0 合格 / 2 読み込みエラー / 4 照合または互換性の不一致";

        public int Run(CliArgs args)
        {
            if (args.Positional.Count != 1) throw new CliException("usage: " + Usage.Split('\n')[0]);
            string path = args.Positional[0];
            var model = ModelIo.Load(path);
            float tolerance = (float)args.GetDouble("tolerance", 1e-3);
            var net = model.Network;
            Console.WriteLine($"{path}: format v{model.FormatVersion}, precision {model.Precision}");
            Console.WriteLine($"  network {net.Config.Kind} {net.Config.Width}x{net.Config.Blocks}, {net.ParameterCount:N0} parameters");
            Console.WriteLine($"  fingerprint {model.Fingerprint}");
            foreach (var kv in model.Metadata.OrderBy(k => k.Key, StringComparer.Ordinal)) Console.WriteLine($"  meta {kv.Key} = {kv.Value}");
            int status = 0;
            try
            {
                float worst = model.VerifySamples(tolerance);
                Console.WriteLine($"  inference check: {model.Samples.Count} samples, max diff {worst:G3} (tolerance {tolerance:G3}) OK");
            }
            catch (ModelFormatException e)
            {
                Console.WriteLine("  inference check FAILED: " + e.Message);
                status = 4;
            }
            if (args.Has("rules"))
            {
                var game = GameLoader.Load(args);
                string schemaOverride = args.Get("schema");
                var diffs = game.Accept(new CompatibilityVisitor(model, schemaOverride));
                if (diffs.Count == 0) Console.WriteLine("  compatibility with game '" + game.Name + "': OK");
                else
                {
                    Console.WriteLine("  compatibility with game '" + game.Name + "' FAILED:");
                    foreach (var d in diffs) Console.WriteLine("    - " + d);
                    status = 4;
                }
            }
            args.WarnUnused();
            Console.WriteLine(status == 0 ? "PASS" : "FAIL");
            return status;
        }

        private sealed class CompatibilityVisitor : IGameDefinitionVisitor<List<string>>
        {
            private readonly GameMindModel model;
            private readonly string schema;

            public CompatibilityVisitor(GameMindModel model, string schema)
            {
                this.model = model;
                this.schema = schema;
            }

            public List<string> Visit<TState, TAction>(GameDefinition<TState, TAction> game) =>
                model.FindDifferences(game.Encoder.Shape, game.ActionSpace.Size, game.Rules.PlayerCount, schema ?? game.SchemaVersion);
        }
    }

    // ------------------------------------------------------------------
    // explain
    // ------------------------------------------------------------------

    /// <summary>局面を探索して、選んだ手の理由（形勢・次点との差・相手の予測・想定進行）と反実仮想を文章で出力する。</summary>
    internal sealed class ExplainCommand : ICommand
    {
        public string Name => "explain";

        public string Summary => "局面を探索して理由を文章で出力する（反実仮想つき）";

        public string Usage => @"gamemind explain --rules <game> [options]
  --model <spec>              " + Models.SpecHelp + @"（既定 mcts）
  --scenario <name | n>       ゲームの場面集から局面を選ぶ（--list-scenarios で一覧）
  --moves <i,j,...>           初期局面から行動の番号（行動空間の位置）を順に指す（同時手番は 1 手番の行動を i/j と書く）
  --variant <n>               初期局面の種類（チーム構成など）
  --player <n>                説明するプレイヤー（既定は局面で手番のプレイヤー）
  --sims <n>                  探索回数（既定 2000）
  --seed <n>                  探索の乱数（既定 1）
  --lang ja|en                出力の言語（既定 ja）
  --counterfactual true|false ゲームが用意した仮定（例：HP が半分）で再探索して決め手を探す（既定 true）
  --json                      構造化データ（JSON）で出力する
  --audit                     場面集のすべての局面で説明の質を確かめる（定型文の照合・別シードでの安定・期待する手・反実仮想の再現）
  --attribution ig|shapley    学習済みモデル（--model <model.gmm>）の価値の出力への入力の寄与を、マス・トークンごとに出す（健全性チェックつき）
  --baseline zero|uniform     寄与の基準点（既定 zero。uniform は各マス・トークンのチャンネルを等確率にする）
  --versus <i>                「なぜ行動 i（行動空間の位置）ではないのか」：i を指したあとを読み直して、選んだ手と比べる";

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

            public int Visit<TState, TAction>(GameDefinition<TState, TAction> game)
            {
                var scenarios = game.CreateScenarios();
                if (args.Has("list-scenarios"))
                {
                    args.Get("list-scenarios"); args.Get("rules"); args.Get("settings"); args.Get("game");
                    for (int i = 0; i < scenarios.Count; i++) Console.WriteLine($"{i,3}  {scenarios[i].Name}  {scenarios[i].Description}");
                    return 0;
                }
                string spec = args.Get("model", "mcts");
                int sims = args.GetInt("sims", 2000);
                ulong seed = (ulong)args.GetInt("seed", 1);
                bool english = args.Get("lang", "ja") == "en";
                bool counterfactual = args.GetBool("counterfactual", true);
                bool json = args.GetBool("json", false);
                bool audit = args.GetBool("audit", false);
                string attribution = args.Get("attribution");
                string baselineKind = args.Get("baseline", "zero");
                int versus = args.GetInt("versus", -1);
                if (attribution != null && !(spec.StartsWith("policy:") ? spec.Substring(7) : spec).EndsWith(".gmm", StringComparison.OrdinalIgnoreCase))
                    throw new CliException("--attribution needs --model <model.gmm>");

                TState state;
                int player;
                var rng = new Xoshiro256(seed ^ 0x5EED);
                string scenario = args.Get("scenario");
                if (scenario != null)
                {
                    Scenario<TState> sc = int.TryParse(scenario, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) && idx >= 0 && idx < scenarios.Count
                        ? scenarios[idx]
                        : scenarios.FirstOrDefault(s => string.Equals(s.Name, scenario, StringComparison.OrdinalIgnoreCase));
                    if (sc == null) throw new CliException("no scenario '" + scenario + "' (use --list-scenarios)");
                    state = game.Rules.Clone(sc.State);
                    player = sc.Player;
                }
                else
                {
                    int variant = args.GetInt("variant", -1);
                    state = variant >= 0 && game.VariantCount > 0 ? game.CreateInitialState(variant % game.VariantCount, rng) : game.CreateInitialState(rng);
                    player = -1;
                }
                string moves = args.Get("moves");
                if (!string.IsNullOrEmpty(moves)) ApplyMoves(game, state, moves, rng);
                if (game.Rules.IsTerminal(state)) throw new CliException("the position is terminal");
                var active = new ActionBuffer<int>();
                game.Rules.GetActivePlayers(state, active);
                int requested = args.GetInt("player", -1);
                if (requested >= 0) player = requested;
                else if (player < 0) player = active.Count > 0 ? active[0] : 0;
                args.Get("rules"); args.Get("settings"); args.Get("game");
                args.WarnUnused();

                var model = Models.FromSpec(game, spec, sims, 1);
                IEvaluator<TState, TAction> evaluator = model.Batched ?? model.Factory();
                var config = model.Search.Clone();
                var agent = new MctsAgent<TState, TAction>(game.Rules, evaluator, config);
                var snapshot = game.Rules.Clone(state);
                var namer = ActionNamer.From<TAction>((a, p) => game.DescribeAction(snapshot, p, a));
                var players = english ? PlayerNamer.From("Player 0", "Player 1", "Player 2", "Player 3") : PlayerNamer.From("プレイヤー0", "プレイヤー1", "プレイヤー2", "プレイヤー3");
                ExplanationFormatterBase<TAction> formatter = english
                    ? (ExplanationFormatterBase<TAction>)new EnglishExplanationFormatter<TAction>(namer, players)
                    : new JapaneseExplanationFormatter<TAction>(namer, players);

                if (audit) return ExplainAudit.Run(game, evaluator, config, seed, english, counterfactual);

                var result = agent.Search(state, player, seed);
                var explanation = SearchExplainer.Explain(result);
                CounterfactualReport<TAction> report = null;
                var edits = counterfactual ? game.CreateCounterfactualEdits(state, player) : Array.Empty<StateEdit<TState>>();
                if (edits.Count > 0)
                {
                    var cf = new Counterfactual<TState, TAction>(game.Rules, (s, p, sd) => new MctsAgent<TState, TAction>(game.Rules, evaluator, config).Search(s, p, sd));
                    var hyps = edits.Select(e => new Hypothesis<TState>(e.Label, e.Edit)).ToList();
                    report = cf.RunMany(state, player, hyps, seed);
                }

                if (json)
                {
                    Console.WriteLine(ToJson(game, snapshot, explanation, result, report).ToString());
                    return 0;
                }
                Console.WriteLine(game.Describe(state));
                Console.WriteLine();
                Console.WriteLine(formatter.Format(explanation));
                Console.WriteLine();
                Console.WriteLine((english ? "Candidates" : "候補") + $" ({result.Simulations} sims, {result.ElapsedMilliseconds:F0} ms):");
                // 選ばれた手は（証明で早く決まって訪問が少なくても）必ず先頭に出す
                var cmp = EqualityComparer<TAction>.Default;
                var shown = result.Actions.Where(a => result.HasAction && cmp.Equals(a.Action, result.BestAction))
                    .Concat(result.Actions.Where(a => a.Visits > 0 && !(result.HasAction && cmp.Equals(a.Action, result.BestAction)))).Take(8);
                foreach (var a in shown)
                {
                    Console.WriteLine($"  {game.DescribeAction(snapshot, player, a.Action),-16} visits {a.Visits,6}  win {SearchExplainer.WinRateOf(a) * 100,5:F1}%  prior {a.Prior * 100,5:F1}%" + (a.Proof != ProofStatus.Unknown ? "  " + a.Proof : ""));
                }
                if (report != null)
                {
                    Console.WriteLine();
                    Console.WriteLine(formatter.Format(report));
                }

                if (versus >= 0)
                {
                    TAction foil;
                    try
                    {
                        foil = game.ActionFromIndex(snapshot, player, versus, new ActionBuffer<TAction>());
                    }
                    catch (InvalidOperationException e)
                    {
                        throw new CliException(e.Message);
                    }
                    var why = new Counterfactual<TState, TAction>(game.Rules, (s, p, sd) => new MctsAgent<TState, TAction>(game.Rules, evaluator, config).Search(s, p, sd));
                    Console.WriteLine();
                    Console.WriteLine(formatter.Format(why.WhyNot(snapshot, player, foil, seed)));
                }

                if (attribution != null)
                {
                    string path = spec.StartsWith("policy:") ? spec.Substring(7) : spec;
                    ExplainAttribution.Print(game, Models.LoadModel(game, path).Network, snapshot, player, attribution, baselineKind, seed, english);
                }
                return 0;
            }

            private static void ApplyMoves<TState, TAction>(GameDefinition<TState, TAction> game, TState state, string moves, IRng rng)
            {
                var active = new ActionBuffer<int>();
                var scratch = new ActionBuffer<TAction>();
                foreach (var step in moves.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (game.Rules.IsTerminal(state)) throw new CliException("the game ended before move '" + step + "'");
                    active.Clear();
                    game.Rules.GetActivePlayers(state, active);
                    var parts = step.Split('/');
                    if (parts.Length != active.Count) throw new CliException($"move '{step}' gives {parts.Length} action(s) but {active.Count} player(s) act");
                    var joint = new TAction[active.Count];
                    for (int k = 0; k < active.Count; k++)
                    {
                        if (!int.TryParse(parts[k].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)) throw new CliException("move index must be an integer: " + parts[k]);
                        try
                        {
                            joint[k] = game.ActionFromIndex(state, active[k], index, scratch);
                        }
                        catch (InvalidOperationException e)
                        {
                            throw new CliException(e.Message);
                        }
                    }
                    game.Rules.Step(state, joint, rng);
                }
            }

            private static JsonValue ToJson<TState, TAction>(GameDefinition<TState, TAction> game, TState state, Explanation<TAction> e, SearchResult<TAction> r, CounterfactualReport<TAction> report)
            {
                var o = JsonValue.NewObject();
                o.Set("player", r.Player);
                o.Set("bestAction", game.DescribeAction(state, r.Player, r.BestAction));
                o.Set("bestActionIndex", game.ActionSpace.ToIndex(r.BestAction));
                o.Set("winRate", Math.Round(r.RootWinRate, 4));
                o.Set("assessment", e.Assessment.ToString());
                o.Set("simulations", r.Simulations);
                var cands = JsonValue.NewArray();
                foreach (var a in r.Actions)
                {
                    cands.Add(JsonValue.NewObject()
                        .Set("action", game.DescribeAction(state, r.Player, a.Action))
                        .Set("index", game.ActionSpace.ToIndex(a.Action))
                        .Set("visits", a.Visits)
                        .Set("winRate", Math.Round(SearchExplainer.WinRateOf(a), 4))
                        .Set("prior", Math.Round(a.Prior, 4))
                        .Set("proof", a.Proof.ToString()));
                }
                o.Set("candidates", cands);
                var pv = JsonValue.NewArray();
                foreach (var s in r.PrincipalVariation) pv.Add(JsonValue.NewObject().Set("player", s.Player).Set("action", game.DescribeAction(state, s.Player, s.Action)));
                o.Set("principalVariation", pv);
                if (report != null)
                {
                    var cf = JsonValue.NewArray();
                    foreach (var c in report.Results)
                    {
                        cf.Add(JsonValue.NewObject()
                            .Set("label", c.Label)
                            .Set("bestAction", game.DescribeAction(state, r.Player, c.ModifiedBestAction))
                            .Set("bestActionChanged", c.BestActionChanged)
                            .Set("winRate", Math.Round(c.ModifiedWinRate, 4)));
                    }
                    o.Set("counterfactuals", cf);
                }
                return o;
            }
        }
    }
}
