using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using GameMind.Neural;

namespace GameMind.Cli
{
    // ------------------------------------------------------------------
    // progress：動いている処理の途中経過を読む
    // ------------------------------------------------------------------

    internal sealed class ProgressCommand : ICommand
    {
        public string Name => "progress";

        public string Summary => "動いている学習・記録の途中経過（終わった数・残り時間・終わる時刻）を表示する";

        public string Usage => @"gamemind progress <progress.json | train の --out のディレクトリ> [options]
  --watch <seconds>   その間隔で表示し直し続ける（Ctrl+C で止める）
train は <out>/progress.json に、ほかのコマンドは --progress-file <path> を付けたときにそこへ書く";

        public int Run(CliArgs args)
        {
            if (args.Positional.Count != 1) throw new CliException("usage: " + Usage.Split('\n')[0]);
            string path = args.Positional[0];
            if (Directory.Exists(path)) path = Path.Combine(path, "progress.json");
            int watch = args.GetInt("watch", 0);
            args.WarnUnused();
            while (true)
            {
                var status = ReadStatus(path);
                if (status == null) throw new CliException("no progress file: " + path + "（train は <out>/progress.json に書く。ほかのコマンドは --progress-file を付ける）");
                Console.WriteLine(Describe(status, DateTime.Now));
                if (watch <= 0) return 0;
                Thread.Sleep(watch * 1000);
            }
        }

        /// <summary>状態ファイルを読む（なければ null。書き換え中に読んだときは少し待って読み直す）。</summary>
        internal static JsonValue ReadStatus(string path)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (!File.Exists(path)) return null;
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(fs)) return JsonValue.Parse(reader.ReadToEnd());
                }
                catch (IOException) { Thread.Sleep(50); }
                catch (FormatException) { Thread.Sleep(50); }
            }
            return null;
        }

        /// <summary>状態の説明（反復全体の行と、いまの段階の行）。</summary>
        internal static string Describe(JsonValue s, DateTime current)
        {
            var sb = new StringBuilder();
            var c = s.Get("context");
            if (c != null)
            {
                int it = (int)c.GetNumber("iteration", 0), its = (int)c.GetNumber("iterations", 0);
                sb.Append($"run: {it}/{its} iterations, elapsed {ProgressLine.Duration(c.GetNumber("runElapsedSeconds", 0))}");
                if (c.GetBool("runFinished", false)) sb.Append(", finished");
                else if (c.Get("runRemainingSeconds") != null)
                    sb.Append($", about {ProgressLine.Duration(c.GetNumber("runRemainingSeconds", 0))} left (finishes around {Clock(c.GetString("runFinishesAt", ""))})");
                sb.AppendLine();
                if (c.GetBool("runFinished", false)) return sb.ToString().TrimEnd();
            }
            long done = (long)s.GetNumber("done", 0), total = (long)s.GetNumber("total", 0);
            string unit = s.GetString("unit", "");
            sb.Append($"[{s.GetString("label", "")}] {Count(done, unit)}/{Count(total, unit)} {unit} ({s.GetNumber("percent", 0).ToString("F1", CultureInfo.InvariantCulture)}%), elapsed {ProgressLine.Duration(s.GetNumber("elapsedSeconds", 0))}");
            if (s.GetBool("finished", false)) sb.Append(", done");
            else if (s.Get("remainingSeconds") != null)
                sb.Append($", about {ProgressLine.Duration(s.GetNumber("remainingSeconds", 0))} left (finishes around {Clock(s.GetString("finishesAt", ""))})");
            else if (done == 0) sb.Append(", starting");
            // 更新が止まっていたら知らせる（処理が落ちた・止まった可能性）
            if (DateTime.TryParseExact(s.GetString("updatedAt", ""), "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var updated))
            {
                double age = (current - updated).TotalSeconds;
                if (age > 600) sb.Append($" — last updated {ProgressLine.Duration(age)} ago");
            }
            return sb.ToString();
        }

        private static string Clock(string iso) => iso.Length >= 16 ? iso.Substring(11, 5) : iso;

        private static string Count(long n, string unit) =>
            unit == "MB" ? (n / 1048576.0).ToString("N0", CultureInfo.InvariantCulture) : n.ToString("N0", CultureInfo.InvariantCulture);
    }
}
