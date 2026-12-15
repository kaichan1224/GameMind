using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using GameMind.Gpu;
using GameMind.Neural;
using GameMind.Samples.Training;
using GameMind.Training;

namespace GameMind.Cli
{
    /// <summary>CLI のサブコマンド。</summary>
    internal interface ICommand
    {
        string Name { get; }

        string Summary { get; }

        string Usage { get; }

        int Run(CliArgs args);
    }

    internal static class Program
    {
        /// <summary>サブコマンドの一覧。</summary>
        private static readonly ICommand[] Commands =
        {
            new TrainCommand(),
            new OfflineCommand(),
            new DistillCommand(),
            new NetworkCommand(),
            new ArenaCommand(),
            new LanesCommand(),
            new AccuracyCommand(),
            new ModelsCommand(),
            new DashboardCommand(),
            new ProgressCommand(),
            new RecordCommand(),
            new ExportCommand(),
            new VerifyCommand(),
            new ExplainCommand(),
            new DeviceCommand(),
            new BalanceCommand(),
            new OptimizeCommand(),
        };

        private static int Main(string[] argv) => Run(argv);

        /// <summary>コマンドを実行する（テストからも呼ぶ）。</summary>
        internal static int Run(string[] argv)
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            if (argv.Length == 0 || argv[0] == "-h" || argv[0] == "--help" || argv[0] == "help")
            {
                PrintHelp();
                return argv.Length == 0 ? 1 : 0;
            }
            var cmd = Commands.FirstOrDefault(c => c.Name == argv[0]);
            if (cmd == null)
            {
                Console.Error.WriteLine("unknown command: " + argv[0]);
                PrintHelp();
                return 1;
            }
            CliArgs args;
            try
            {
                args = CliArgs.Parse(argv.Skip(1).ToArray());
            }
            catch (ArgumentException e)
            {
                Console.Error.WriteLine(e.Message);
                return 1;
            }
            if (args.Has("help"))
            {
                Console.WriteLine(cmd.Usage);
                return 0;
            }
            GpuScope gpu = null;
            try
            {
                // --device：このコマンドの大きな行列積を GPU で計算する（device コマンドは自分で読む）
                if (cmd.Name != "device" && args.Has("device"))
                {
                    try
                    {
                        gpu = GpuDevices.Use(args.Get("device"));
                    }
                    catch (InvalidOperationException e)
                    {
                        throw new CliException(e.Message);
                    }
                    if (gpu.Accelerator != null) Console.Error.WriteLine("device: " + gpu.Accelerator.Name);
                }
                return cmd.Run(args);
            }
            catch (CliException e)
            {
                Console.Error.WriteLine("error: " + e.Message);
                return 2;
            }
            finally
            {
                gpu?.Dispose();
            }
        }

        private static void PrintHelp()
        {
            Console.WriteLine("gamemind <command> [options]   (各コマンドの詳細は gamemind <command> --help)");
            Console.WriteLine();
            foreach (var c in Commands) Console.WriteLine($"  {c.Name,-9} {c.Summary}");
            Console.WriteLine();
            Console.WriteLine("ゲームの指定: --rules <サンプル名 | ロジック DLL のパス> [--game <定義の名前>] [--settings <JSON ファイル | JSON 文字列>]");
            Console.WriteLine("  サンプル名: " + string.Join(", ", SampleGames.Names));
            Console.WriteLine("GPU: --device <auto | metal | cuda>（どのコマンドにも付けられる。gamemind device で確かめる）");
        }
    }

    /// <summary>利用者に見せるエラー。</summary>
    internal sealed class CliException : Exception
    {
        public CliException(string message) : base(message) { }
    }

    /// <summary>「--key value」と「--flag」の引数。</summary>
    internal sealed class CliArgs
    {
        private readonly Dictionary<string, string> values = new Dictionary<string, string>();
        private readonly HashSet<string> used = new HashSet<string>();

        public List<string> Positional { get; } = new List<string>();

        public static CliArgs Parse(string[] argv)
        {
            var a = new CliArgs();
            for (int i = 0; i < argv.Length; i++)
            {
                string s = argv[i];
                if (s.StartsWith("--"))
                {
                    string key = s.Substring(2);
                    string val = "true";
                    int eq = key.IndexOf('=');
                    if (eq >= 0)
                    {
                        val = key.Substring(eq + 1);
                        key = key.Substring(0, eq);
                    }
                    else if (i + 1 < argv.Length && !argv[i + 1].StartsWith("--"))
                    {
                        val = argv[++i];
                    }
                    a.values[key] = val;
                }
                else a.Positional.Add(s);
            }
            return a;
        }

        public bool Has(string key) => values.ContainsKey(key);

        public string Get(string key, string def = null)
        {
            used.Add(key);
            return values.TryGetValue(key, out var v) ? v : def;
        }

        public string Require(string key)
        {
            var v = Get(key);
            if (v == null) throw new CliException("--" + key + " is required");
            return v;
        }

        public int GetInt(string key, int def)
        {
            var v = Get(key);
            if (v == null) return def;
            if (!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r)) throw new CliException("--" + key + " must be an integer");
            return r;
        }

        public double GetDouble(string key, double def)
        {
            var v = Get(key);
            if (v == null) return def;
            if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double r)) throw new CliException("--" + key + " must be a number");
            return r;
        }

        public bool GetBool(string key, bool def)
        {
            var v = Get(key);
            if (v == null) return def;
            return v == "true" || v == "1" || v == "yes";
        }

        /// <summary>使われなかった引数（打ち間違いの検出）。</summary>
        public IEnumerable<string> Unused() => values.Keys.Where(k => !used.Contains(k));

        public void WarnUnused()
        {
            foreach (var k in Unused()) Console.Error.WriteLine("warning: unknown option --" + k);
        }
    }

    /// <summary>ゲーム定義の読み込み（サンプル名、または利用者のロジック DLL）。</summary>
    internal static class GameLoader
    {
        public static IGameDefinition Load(CliArgs args)
        {
            string rules = args.Require("rules");
            IGameDefinition game = SampleGames.Create(rules);
            if (game == null)
            {
                if (!File.Exists(rules)) throw new CliException("unknown game '" + rules + "' (sample names: " + string.Join(", ", SampleGames.Names) + ", or a path to a logic DLL)");
                game = LoadFromAssembly(Path.GetFullPath(rules), args.Get("game"));
            }
            var settings = LoadJson(args.Get("settings"));
            game.Configure(settings);
            return game;
        }

        /// <summary>DLL から IGameDefinition を実装した型（引数なしのコンストラクタを持つもの）を探して作る。</summary>
        private static IGameDefinition LoadFromAssembly(string path, string name)
        {
            Assembly asm;
            try
            {
                asm = Assembly.LoadFrom(path);
            }
            catch (Exception e)
            {
                throw new CliException("cannot load " + path + ": " + e.Message);
            }
            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = e.Types.Where(t => t != null).ToArray();
            }
            var candidates = types.Where(t => typeof(IGameDefinition).IsAssignableFrom(t) && !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) != null).ToList();
            if (candidates.Count == 0) throw new CliException(path + " has no public IGameDefinition with a parameterless constructor");
            var games = candidates.Select(t => (IGameDefinition)Activator.CreateInstance(t)).ToList();
            if (name != null)
            {
                var g = games.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                if (g == null) throw new CliException("no game named '" + name + "' in " + path + " (found: " + string.Join(", ", games.Select(x => x.Name)) + ")");
                return g;
            }
            if (games.Count > 1) throw new CliException(path + " defines several games; choose one with --game (" + string.Join(", ", games.Select(x => x.Name)) + ")");
            return games[0];
        }

        /// <summary>JSON ファイルのパスか JSON 文字列を読む（null なら null）。</summary>
        public static JsonValue LoadJson(string spec)
        {
            if (string.IsNullOrEmpty(spec)) return null;
            string text = spec.TrimStart().StartsWith("{") ? spec : File.Exists(spec) ? File.ReadAllText(spec) : throw new CliException("settings file not found: " + spec);
            try
            {
                return JsonValue.Parse(text);
            }
            catch (Exception e)
            {
                throw new CliException("invalid JSON in " + spec + ": " + e.Message);
            }
        }
    }

    /// <summary>予約済み（未実装）のコマンド。</summary>
    internal sealed class ReservedCommand : ICommand
    {
        public ReservedCommand(string name, string summary)
        {
            Name = name;
            Summary = summary;
        }

        public string Name { get; }

        public string Summary { get; }

        public string Usage => "gamemind " + Name + ": " + Summary;

        public int Run(CliArgs args)
        {
            Console.Error.WriteLine("gamemind " + Name + " is not implemented yet (" + Summary + ").");
            return 3;
        }
    }
}
