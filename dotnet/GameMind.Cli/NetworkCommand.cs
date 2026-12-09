using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using GameMind.Neural;
using GameMind.Training;

namespace GameMind.Cli
{
    /// <summary>ネットの構成の指定（--network と設定ファイルの "network"）をゲームの既定に重ねる。</summary>
    internal static class NetworkSpec
    {
        public const string Help = @"--network <spec>          ネットの構成。ゲームの既定に重ねる。大きさの名前（tiny | small | medium | large）、
                            JSON（例: {""size"":""medium"",""blocks"":8}）、または JSON ファイルのパス。gamemind network で確認できる";

        /// <summary>
        /// 構成を決める：ゲームの既定 → 設定ファイルの "network" → --network の順に重ねる。どちらもなければ null（呼び出し側の既定）。
        /// </summary>
        public static NetworkConfig Resolve(NetworkConfig defaults, JsonValue fromConfig, string spec)
        {
            var overrides = Parse(spec);
            if (fromConfig == null && overrides == null) return null;
            try
            {
                var c = NetworkConfig.FromJson(fromConfig, defaults);
                return overrides == null ? c : NetworkConfig.FromJson(overrides, c);
            }
            catch (Exception e) when (e is FormatException || e is ArgumentException)
            {
                throw new CliException("invalid network config: " + e.Message + (e.Message.Contains(" requires a ") ? Hint(defaults) : ""));
            }
        }

        /// <summary>--network の値を JSON にする（大きさの名前は {"size": 名前}）。</summary>
        public static JsonValue Parse(string spec)
        {
            if (string.IsNullOrWhiteSpace(spec)) return null;
            if (Array.IndexOf(NetworkConfig.SizeNames, spec.Trim().ToLowerInvariant()) >= 0)
                return JsonValue.NewObject().Set("size", spec.Trim().ToLowerInvariant());
            var o = GameLoader.LoadJson(spec);
            if (o.Kind != JsonKind.Object) throw new CliException("--network must be a size name or a JSON object");
            return o;
        }

        private static string Hint(NetworkConfig defaults) =>
            defaults == null ? "" : $" (this game's encoder gives a {defaults.Input} input, which the default {defaults.Kind} body uses; " +
            "a body for another input kind needs another encoder, e.g. gomoku --settings {\"network\":\"resmlp\"})";
    }

    // ------------------------------------------------------------------
    // network：ネットの構成を確かめる
    // ------------------------------------------------------------------

    internal sealed class NetworkCommand : ICommand
    {
        public string Name => "network";

        public string Summary => "ネットの構成を確かめる（ゲームの既定に --network を重ねた結果・パラメータ数・推論時間、大きさの比較）";

        public string Usage => @"gamemind network --rules <game> [options]
  " + NetworkSpec.Help + @"
  --config <train.json>     学習の設定ファイルの ""network"" も重ねる（train と同じ結果になる）
  --compare                 tiny〜large の大きさを並べて比べる（同じ種類の胴体で）
  --bench <n>               推論時間の計測の回数（既定 200、0 で計らない）
  --json <path>             決まった構成を JSON で書く（train の --network や設定ファイルの ""network"" にそのまま使える）";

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
                var configJson = GameLoader.LoadJson(args.Get("config"));
                string spec = args.Get("network");
                bool compare = args.Has("compare");
                if (compare) args.Get("compare");
                int bench = args.GetInt("bench", 200);
                string jsonPath = args.Get("json");
                args.Get("rules"); args.Get("settings"); args.Get("game");
                args.WarnUnused();

                var defaults = game.CreateNetworkConfig();
                var c = NetworkSpec.Resolve(defaults, configJson?.Get("network"), spec) ?? defaults.Clone();
                var withHeads = c.Clone();
                TrainingHeads.AddTo(withHeads, game.AuxiliaryTargets);
                var net = Network.Create(withHeads, 1);

                Console.WriteLine($"game {game.Name} ({game.SchemaVersion}): input {c.Input}, {c.PolicySize} actions, {c.PlayerCount} players");
                Console.WriteLine($"default  {Describe(defaults)}");
                Console.WriteLine($"resolved {Describe(c)}");
                Console.WriteLine($"parameters {net.ParameterCount:N0} (including training heads: {AuxNames(withHeads)})");
                if (bench > 0)
                {
                    double b1 = Micros(net, 1, bench), b32 = Micros(net, 32, Math.Max(10, bench / 8));
                    Console.WriteLine($"inference batch 1: {b1:F0} us, batch 32: {b32:F0} us ({32 / b32 * 1e6:F0} positions/s)");
                }
                if (compare)
                {
                    Console.WriteLine();
                    Console.WriteLine("  size      幅 × ブロック   パラメータ     batch 1      batch 32");
                    foreach (var size in NetworkConfig.SizeNames)
                    {
                        var s = c.Clone();
                        s.ApplySize(size);
                        TrainingHeads.AddTo(s, game.AuxiliaryTargets);
                        var n = Network.Create(s, 1);
                        string t1 = "—", t32 = "—";
                        if (bench > 0)
                        {
                            t1 = Micros(n, 1, Math.Max(10, bench / 2)).ToString("F0") + " us";
                            t32 = Micros(n, 32, Math.Max(5, bench / 16)).ToString("F0") + " us";
                        }
                        Console.WriteLine($"  {size,-8}  {s.Width,4} × {s.Blocks,-3}      {n.ParameterCount,11:N0}   {t1,10}   {t32,10}");
                    }
                }
                Console.WriteLine();
                Console.WriteLine("network JSON (train --network / config \"network\"):");
                string text = Overrides(c).ToString();
                Console.WriteLine(text);
                if (jsonPath != null) File.WriteAllText(jsonPath, text);
                return 0;
            }
        }

        /// <summary>構成の 1 行の説明。</summary>
        internal static string Describe(NetworkConfig c)
        {
            var sb = new StringBuilder();
            sb.Append(c.Kind).Append(' ').Append(c.Width).Append(c.Kind == NetworkKind.ResNet ? "ch" : "").Append(" × ").Append(c.Blocks).Append(" blocks");
            sb.Append(", hidden ").Append(c.EffectiveHidden);
            switch (c.Kind)
            {
                case NetworkKind.ResNet:
                    sb.Append(", kernel ").Append(c.KernelSize).Append(", global pooling every ").Append(c.GlobalPoolingInterval)
                      .Append(c.PolicyHead == PolicyHeadKind.Spatial ? ", spatial policy head" : ", policy channels " + c.PolicyChannels);
                    break;
                case NetworkKind.Transformer:
                    sb.Append(", heads ").Append(c.Heads).Append(c.QkNorm ? ", QK-Norm" : "");
                    break;
            }
            sb.Append(", value head ").Append(c.ValueHead).Append(' ').Append(c.ValueHidden > 0 ? c.ValueHidden : c.Width);
            return sb.ToString();
        }

        /// <summary>ゲームで決まる項目（入力・方策の大きさ・プレイヤー数・補助ヘッド）を除いた、重ねる用の JSON。</summary>
        internal static JsonValue Overrides(NetworkConfig c)
        {
            var full = c.ToJson();
            var o = JsonValue.NewObject();
            foreach (var key in full.Keys)
            {
                if (key == "input" || key == "policySize" || key == "playerCount" || key == "auxHeads") continue;
                o.Set(key, full[key]);
            }
            return o;
        }

        private static string AuxNames(NetworkConfig c)
        {
            if (c.AuxHeads.Count == 0) return "none";
            var sb = new StringBuilder();
            foreach (var a in c.AuxHeads)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(a.Name).Append(" (").Append(a.Size).Append(')');
            }
            return sb.ToString();
        }

        /// <summary>推論 1 回の時間の中央値（マイクロ秒）。</summary>
        internal static double Micros(Network net, int batch, int iterations)
        {
            var rng = new Xoshiro256(1);
            var x = new Tensor(batch, net.InputSize);
            for (int i = 0; i < x.Length; i++) x.Data[i] = rng.NextGaussian() * 0.5f;
            int[] counts = null;
            if (net.Config.Kind == NetworkKind.Transformer)
            {
                counts = new int[batch];
                for (int i = 0; i < batch; i++) counts[i] = net.Config.Input.MaxTokens;
            }
            var tape = new Tape(false);
            var o = net.CreateOutput();
            for (int i = 0; i < Math.Min(20, iterations); i++)
            {
                tape.Reset();
                net.Forward(tape, x, counts, o);
            }
            var times = new double[iterations];
            var sw = new Stopwatch();
            for (int i = 0; i < iterations; i++)
            {
                sw.Restart();
                tape.Reset();
                net.Forward(tape, x, counts, o);
                times[i] = sw.Elapsed.TotalMilliseconds * 1000.0;
            }
            Array.Sort(times);
            return times[iterations / 2];
        }
    }
}
