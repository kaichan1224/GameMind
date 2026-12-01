using System;
using System.IO;
using GameMind.Neural;
using GameMind.Training;

namespace GameMind.Cli
{
    /// <summary>モデルの指定（.gmm のパス・"mcts"・"random"・"policy:&lt;.gmm&gt;"）から対局用のモデルを作る。</summary>
    internal static class Models
    {
        public const string SpecHelp = "モデルの指定: <model.gmm>（ネット＋探索）, policy:<model.gmm>（ネットの方策だけ、1 回探索）, mcts（純 MCTS：ゲームの比較用評価器、既定はランダム・ロールアウト）, random（一様ランダム）";

        public static GameMindModel LoadModel<TState, TAction>(GameDefinition<TState, TAction> game, string path)
        {
            if (!File.Exists(path)) throw new CliException("model not found: " + path);
            GameMindModel model;
            try
            {
                model = GmmFormat.Load(File.ReadAllBytes(path));
            }
            catch (ModelFormatException e)
            {
                throw new CliException(path + ": " + e.Message);
            }
            var diff = model.FindDifferences(game.Encoder.Shape, game.ActionSpace.Size, game.Rules.PlayerCount, game.SchemaVersion);
            if (diff.Count > 0) throw new CliException(path + " is not compatible with game '" + game.Name + "': " + string.Join("; ", diff));
            return model;
        }

        public static PlayerModel<TState, TAction> FromSpec<TState, TAction>(GameDefinition<TState, TAction> game, string spec, int simulations, int threads, string label = null)
        {
            var search = game.CreateSearchConfig();
            search.Budget = SearchBudget.Simulations(Math.Max(1, simulations));
            if (spec == "mcts")
                return PlayerModel<TState, TAction>.FromFactory(label ?? "mcts" + simulations, game.CreateBaselineEvaluator, search);
            if (spec == "random")
            {
                search.Budget = SearchBudget.Simulations(1);
                search.UseSolver = false;
                return PlayerModel<TState, TAction>.FromFactory(label ?? "random", () => new RandomPriorEvaluator<TState, TAction>(game.Rules), search);
            }
            bool policyOnly = spec.StartsWith("policy:");
            string path = policyOnly ? spec.Substring(7) : spec;
            var model = LoadModel(game, path);
            if (policyOnly) search.Budget = SearchBudget.Simulations(1);
            return PlayerModel<TState, TAction>.FromNetwork(label ?? Path.GetFileNameWithoutExtension(path) + (policyOnly ? "-policy" : "-" + simulations), model.Network, game, search, Math.Max(1, threads));
        }

        public static void Save<TState, TAction>(GameDefinition<TState, TAction> game, Network net, string path, string kind, System.Collections.Generic.IDictionary<string, string> extra = null)
        {
            var meta = new System.Collections.Generic.Dictionary<string, string> { ["game"] = game.Name, ["kind"] = kind, ["created"] = DateTime.UtcNow.ToString("o") };
            if (extra != null) foreach (var kv in extra) meta[kv.Key] = kv.Value;
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(path, GmmFormat.Save(net, new GmmSaveOptions { SchemaVersion = game.SchemaVersion, Metadata = meta }));
        }

        /// <summary>ログを画面とファイルの両方に書く。</summary>
        public sealed class Logger : IDisposable
        {
            private readonly StreamWriter file;

            public Logger(string path)
            {
                if (path != null)
                {
                    string dir = Path.GetDirectoryName(Path.GetFullPath(path));
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    file = new StreamWriter(path, append: true) { AutoFlush = true };
                }
            }

            public void Line(string s)
            {
                string line = DateTime.Now.ToString("HH:mm:ss") + " " + s;
                Console.WriteLine(line);
                file?.WriteLine(line);
            }

            public void Dispose() => file?.Dispose();
        }
    }

    /// <summary>事前確率を乱数にする評価器。1 回の探索で使うと一様ランダムな手になる（比較用の random）。</summary>
    internal sealed class RandomPriorEvaluator<TState, TAction> : IEvaluator<TState, TAction>
    {
        private readonly IGameRules<TState, TAction> rules;

        public RandomPriorEvaluator(IGameRules<TState, TAction> rules)
        {
            this.rules = rules;
        }

        public void Evaluate(TState state, EvaluationContext<TAction> context, IRng rng)
        {
            rules.GetReturns(state, context.Values);
            for (int k = 0; k < context.ActivePlayerCount; k++)
            {
                var p = context.Priors(k);
                for (int i = 0; i < p.Length; i++) p[i] = 0.01f + rng.NextFloat();
            }
            context.PriorsWritten = context.ActivePlayerCount > 0;
        }
    }
}
