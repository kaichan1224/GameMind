using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using GameMind.Neural;
using GameMind.Training;

namespace GameMind.Cli
{
    // ------------------------------------------------------------------
    // accuracy：検証用の対局でモデルの精度を測る
    // ------------------------------------------------------------------

    internal sealed class AccuracyCommand : ICommand
    {
        public string Name => "accuracy";

        public string Summary => "検証用の対局（.gmr）でモデルの精度を測る（手の一致率・勝敗の的中率・勝率予測の較正）";

        public string Usage => @"gamemind accuracy --rules <game> --model <model.gmm> --data <logs.gmr> [options]
  --json <path>   結果を JSON で書く（ダッシュボードに載る）
検証用の対局は gamemind record で作れる（例：強い探索どうしの対局）";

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
                string modelPath = args.Require("model"), data = args.Require("data"), json = args.Get("json");
                args.Get("rules"); args.Get("settings"); args.Get("game");
                args.WarnUnused();
                var net = Models.LoadModel(game, modelPath).Network;
                var games = GmrFormat.ReadAll(data, out var header);
                var diff = GmrFormat.FindDifferences(header, game.Encoder.Shape, game.ActionSpace.Size, game.Rules.PlayerCount, game.SchemaVersion);
                if (diff.Count > 0) throw new CliException("logs do not match the game: " + string.Join("; ", diff));
                var r = ModelAccuracy.Evaluate(net, header, games);
                Console.WriteLine(Format(r));
                if (json != null)
                {
                    var o = r.ToJson();
                    o.Set("model", Path.GetFileName(modelPath));
                    o.Set("data", Path.GetFileName(data));
                    File.WriteAllText(json, o.ToString());
                }
                return 0;
            }
        }

        /// <summary>精度の報告を表にする。</summary>
        internal static string Format(ModelAccuracyReport r)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"検証データ：{r.Games} 局、{r.Samples} 局面");
            sb.AppendLine($"方策  手の一致率 {r.PolicyTop1:P1}（上位 3 手 {r.PolicyTop3:P1}）、交差エントロピー {r.PolicyCrossEntropy:F3}");
            sb.AppendLine($"価値  勝敗の的中率 {r.WinnerAccuracy:P1}、Brier {r.Brier:F3}（常に 50% なら 0.250）、較正誤差 ECE {r.CalibrationError:F3}");
            sb.AppendLine();
            sb.AppendLine("  予測した勝率      局面数   予測の平均   実際の勝率");
            foreach (var b in r.Calibration)
            {
                if (b.Count == 0) continue;
                sb.AppendLine($"  {b.Low * 100,3:F0}%〜{b.High * 100,3:F0}%   {b.Count,8}   {b.Predicted,9:P1}   {b.Actual,9:P1}");
            }
            sb.AppendLine();
            sb.AppendLine("  区間     局面数   手の一致率   勝敗の的中率   Brier");
            foreach (var p in r.Phases)
                sb.AppendLine($"  {PhaseName(p.Phase),-6} {p.Count,8}   {p.PolicyTop1,9:P1}   {p.WinnerAccuracy,11:P1}   {p.Brier:F3}");
            return sb.ToString();
        }

        internal static string PhaseName(string phase) => phase == "opening" ? "序盤" : phase == "middle" ? "中盤" : "終盤";
    }

    // ------------------------------------------------------------------
    // models：学習の実行のスナップショットを一覧・選定する
    // ------------------------------------------------------------------

    internal sealed class ModelsCommand : ICommand
    {
        public string Name => "models";

        public string Summary => "学習の実行（train --out の場所）のモデルを一覧し、最良のものを選んで best.gmm にする";

        public string Usage => @"gamemind models --run <dir> [options]
  --promote <best | 反復番号>   そのスナップショットを <dir>/best.gmm にコピーし、best.json に成績を書く
最良の基準：純 MCTS との対戦成績（evalScore）、同じなら勝率予測の誤差（Brier）が小さい方";

        public int Run(CliArgs args)
        {
            string run = args.Require("run");
            string promote = args.Get("promote");
            args.WarnUnused();
            var snaps = RunData.Snapshots(run);
            if (snaps.Count == 0)
            {
                Console.WriteLine("スナップショットがありません（train に --snapshot-every を付けて学習してください）");
                return promote == null ? 0 : 1;
            }
            var best = RunData.Best(snaps);
            Console.WriteLine("  反復   経過       対 MCTS    Elo    手の一致   勝敗的中   Brier    ECE    ファイル");
            foreach (var s in snaps)
            {
                var m = s.Metrics;
                Console.WriteLine($"{(s == best ? "* " : "  ")}{s.Iteration,4}   {Hours(m.GetNumber("elapsedSeconds", 0)),7}   {Pct(m, "evalScore"),7}   {Num(m, "evalElo", "F0"),5}   {Pct(m, "policyTop1"),7}   {Pct(m, "winnerAccuracy"),7}   {Num(m, "brier", "F3"),5}   {Num(m, "calibrationError", "F3"),5}   {s.ModelFile}");
            }
            Console.WriteLine("* が最良");
            if (promote != null)
            {
                var chosen = promote == "best" ? best : snaps.FirstOrDefault(x => x.Iteration.ToString(CultureInfo.InvariantCulture) == promote);
                if (chosen == null) throw new CliException("no snapshot for iteration " + promote);
                File.Copy(Path.Combine(run, "models", chosen.ModelFile), Path.Combine(run, "best.gmm"), true);
                var meta = JsonValue.Parse(chosen.Metrics.ToString());
                meta.Set("model", "models/" + chosen.ModelFile);
                File.WriteAllText(Path.Combine(run, "best.json"), meta.ToString());
                Console.WriteLine($"promoted iteration {chosen.Iteration} → {Path.Combine(run, "best.gmm")}");
            }
            return 0;
        }

        private static string Hours(double sec) => sec >= 3600 ? $"{sec / 3600:F1} h" : $"{sec / 60:F0} min";

        private static string Pct(JsonValue m, string key) => m.Get(key) == null ? "—" : (m.GetNumber(key, 0) * 100).ToString("F1", CultureInfo.InvariantCulture) + "%";

        private static string Num(JsonValue m, string key, string fmt) => m.Get(key) == null ? "—" : m.GetNumber(key, 0).ToString(fmt, CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------------
    // dashboard：学習の進捗とモデルの精度を HTML にする
    // ------------------------------------------------------------------

    internal sealed class DashboardCommand : ICommand
    {
        public string Name => "dashboard";

        public string Summary => "学習の進捗・モデルの一覧・精度（較正表）を 1 枚の HTML にする（--watch で学習中に更新し続ける）";

        public string Usage => @"gamemind dashboard --run <dir> [options]
  --out <path>        出力先（既定 <dir>/dashboard.html）
  --watch <seconds>   その間隔で作り直し続ける（ページも同じ間隔で再読み込みする）。Ctrl+C で止める
  --accuracy <json>   gamemind accuracy --json の結果を追加で載せる（複数はカンマ区切り）";

        public int Run(CliArgs args)
        {
            string run = args.Require("run");
            string outPath = args.Get("out") ?? Path.Combine(run, "dashboard.html");
            int watch = args.GetInt("watch", 0);
            string extra = args.Get("accuracy");
            args.WarnUnused();
            if (!Directory.Exists(run)) throw new CliException("run directory not found: " + run);
            while (true)
            {
                string html = Build(run, extra, watch);
                string tmp = outPath + ".tmp";
                File.WriteAllText(tmp, html);
                File.Copy(tmp, outPath, true);
                File.Delete(tmp);
                Console.WriteLine($"dashboard → {outPath}");
                if (watch <= 0) return 0;
                Thread.Sleep(watch * 1000);
            }
        }

        /// <summary>ダッシュボードの HTML を作る。</summary>
        internal static string Build(string run, string extraAccuracy, int refreshSeconds)
        {
            var data = JsonValue.NewObject();
            data.Set("run", Path.GetFileName(Path.GetFullPath(run).TrimEnd(Path.DirectorySeparatorChar)));
            data.Set("generated", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            data.Set("refresh", refreshSeconds);
            string cfg = Path.Combine(run, "config.json");
            if (File.Exists(cfg)) data.Set("config", JsonValue.Parse(File.ReadAllText(cfg)));
            var metrics = JsonValue.NewArray();
            foreach (var m in RunData.Metrics(run)) metrics.Add(m);
            data.Set("metrics", metrics);
            var snaps = RunData.Snapshots(run);
            var best = RunData.Best(snaps);
            var arr = JsonValue.NewArray();
            foreach (var s in snaps)
            {
                var o = JsonValue.Parse(s.Metrics.ToString());
                o.Set("file", "models/" + s.ModelFile);
                o.Set("sizeBytes", s.SizeBytes);
                o.Set("best", s == best);
                arr.Add(o);
            }
            data.Set("snapshots", arr);
            string bestJson = Path.Combine(run, "best.json");
            if (File.Exists(bestJson)) data.Set("promoted", JsonValue.Parse(File.ReadAllText(bestJson)));
            var extras = JsonValue.NewArray();
            if (!string.IsNullOrEmpty(extraAccuracy))
                foreach (var p in extraAccuracy.Split(','))
                    if (File.Exists(p.Trim())) extras.Add(JsonValue.Parse(File.ReadAllText(p.Trim())));
            data.Set("extraAccuracy", extras);
            var logLines = JsonValue.NewArray();
            string logPath = Path.Combine(run, "train.log");
            if (File.Exists(logPath))
            {
                string header = null;
                var lines = File.ReadAllLines(logPath);
                foreach (var l in lines) if (l.Contains(" network ")) header = l;
                if (header != null) data.Set("header", header);
                foreach (var l in lines.Skip(Math.Max(0, lines.Length - 40))) logLines.Add(JsonValue.From(l));
            }
            data.Set("log", logLines);
            string json = data.ToString().Replace("</", "<\\/");
            return LoadTemplate().Replace("/*DATA*/null", json);
        }

        private static string LoadTemplate()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("dashboard.html"))
            {
                if (stream == null) throw new CliException("dashboard template is missing");
                using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
            }
        }
    }

    /// <summary>学習の実行の場所から記録を読む。</summary>
    internal static class RunData
    {
        internal sealed class Snapshot
        {
            public int Iteration;
            public string ModelFile;
            public long SizeBytes;
            public JsonValue Metrics;
        }

        public static List<JsonValue> Metrics(string run)
        {
            var list = new List<JsonValue>();
            string path = Path.Combine(run, "metrics.jsonl");
            if (!File.Exists(path)) return list;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fs))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try { list.Add(JsonValue.Parse(line)); } catch (FormatException) { } // 書きかけの行
                }
            }
            return list;
        }

        public static List<Snapshot> Snapshots(string run)
        {
            var list = new List<Snapshot>();
            string dir = Path.Combine(run, "models");
            if (!Directory.Exists(dir)) return list;
            foreach (var gmm in Directory.GetFiles(dir, "iter-*.gmm"))
            {
                string name = Path.GetFileNameWithoutExtension(gmm);
                if (!int.TryParse(name.Substring(5), NumberStyles.Integer, CultureInfo.InvariantCulture, out int iter)) continue;
                string js = Path.Combine(dir, name + ".json");
                JsonValue m;
                try { m = File.Exists(js) ? JsonValue.Parse(File.ReadAllText(js)) : JsonValue.NewObject(); }
                catch (FormatException) { m = JsonValue.NewObject(); }
                if (m.Get("iteration") == null) m.Set("iteration", iter);
                list.Add(new Snapshot { Iteration = iter, ModelFile = name + ".gmm", SizeBytes = new FileInfo(gmm).Length, Metrics = m });
            }
            list.Sort((a, b) => a.Iteration.CompareTo(b.Iteration));
            return list;
        }

        /// <summary>最良：対 MCTS の成績が最も高いもの、同じなら Brier が小さいもの、どちらもなければ最新。</summary>
        public static Snapshot Best(List<Snapshot> snaps)
        {
            Snapshot best = null;
            foreach (var s in snaps)
            {
                if (best == null) { best = s; continue; }
                double a = s.Metrics.GetNumber("evalScore", -1), b = best.Metrics.GetNumber("evalScore", -1);
                double ba = s.Metrics.GetNumber("brier", 1), bb = best.Metrics.GetNumber("brier", 1);
                if (a > b + 1e-9 || (Math.Abs(a - b) <= 1e-9 && (ba < bb - 1e-9 || (Math.Abs(ba - bb) <= 1e-9 && s.Iteration > best.Iteration)))) best = s;
            }
            return best;
        }
    }
}
