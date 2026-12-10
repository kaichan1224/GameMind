using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using GameMind.Neural;
using GameMind.Training;

namespace GameMind.Cli
{
    /// <summary>
    /// 長い処理の進み具合を、一定の間隔で 1 行ずつ標準エラーに書く（終わった数・割合・経過時間・残り時間の見込み・終わる時刻）。
    /// 状態ファイル（JSON）を指定すると、同じ内容をそこにも書き直す（標準エラーをどこに流していても、いつでも読める）。
    /// 標準出力の結果の行とは混ざらない。スレッド安全。
    /// </summary>
    internal sealed class ProgressLine
    {
        public const string Help = @"--progress <seconds>      途中経過（終わった数・経過時間・残り時間）を何秒ごとに標準エラーに書くか（既定 30、0 で書かない）
  --progress-file <path>    途中経過を JSON ファイルにも書き直す（gamemind progress <path> で読める）";

        private string label;
        private string unit;
        private readonly TextWriter output;
        private readonly double intervalSeconds;
        private readonly string statusPath;
        private readonly Func<DateTime> now;
        private readonly Stopwatch watch = Stopwatch.StartNew();
        private readonly object gate = new object();
        private double lastPrinted = double.NegativeInfinity;
        private long lastDone = -1;
        private long lastTotal;
        private double lastElapsed;

        /// <param name="label">何の処理か（例 "teacher games"）。</param>
        /// <param name="unit">数える単位（例 "games"、"steps"）。</param>
        /// <param name="intervalSeconds">書く間隔（秒）。0 以下なら標準エラーには書かない。</param>
        /// <param name="output">書き先（既定は標準エラー）。</param>
        /// <param name="now">終わる時刻の計算に使う今の時刻（テスト用。既定は DateTime.Now）。</param>
        /// <param name="statusPath">状態ファイルのパス（null なら書かない）。</param>
        public ProgressLine(string label, string unit, double intervalSeconds, TextWriter output = null, Func<DateTime> now = null, string statusPath = null)
        {
            this.label = label;
            this.unit = unit;
            this.intervalSeconds = intervalSeconds;
            this.output = output ?? Console.Error;
            this.now = now ?? (() => DateTime.Now);
            this.statusPath = statusPath;
        }

        /// <summary>コマンドの引数（--progress と --progress-file）から作る。</summary>
        public static ProgressLine FromArgs(string label, string unit, ProgressOptions options, string defaultStatusPath = null) =>
            new ProgressLine(label, unit, options.Interval, null, null, options.StatusPath ?? defaultStatusPath);

        /// <summary>状態ファイルに一緒に書く情報（例：train の反復全体の進み具合）。null なら書かない。</summary>
        public JsonValue Context { get; set; }

        /// <summary>数え直す（次の段階に入るとき）。経過時間も 0 から測り直す。</summary>
        /// <param name="newLabel">新しい処理の名前（null なら変えない）。</param>
        /// <param name="newUnit">新しい単位（null なら変えない）。</param>
        public void Restart(string newLabel = null, string newUnit = null)
        {
            lock (gate)
            {
                if (newLabel != null) label = newLabel;
                if (newUnit != null) unit = newUnit;
                watch.Restart();
                lastPrinted = double.NegativeInfinity;
                lastDone = -1;
            }
        }

        /// <summary>進み具合の通知の受け口（<see cref="ProgressCallback"/> として渡す）。何も書かない設定なら null。</summary>
        public ProgressCallback Callback => intervalSeconds > 0 || statusPath != null ? Report : (ProgressCallback)null;

        /// <summary>状態ファイルを、最後に受け取った数と今の <see cref="Context"/> で書き直す（Context を変えたあとに呼ぶ）。</summary>
        public void Flush()
        {
            lock (gate) WriteStatus(Math.Max(0, lastDone), lastTotal, lastElapsed);
        }

        /// <summary>
        /// 進み具合を受け取る。done が 0 なら新しい段階の始まりとして測り直す。
        /// 間隔が空いたときと、最後の 1 つが終わったときに書く。
        /// </summary>
        public void Report(long done, long total)
        {
            lock (gate)
            {
                lastTotal = total;
                if (done <= 0)
                {
                    watch.Restart();
                    lastPrinted = double.NegativeInfinity;
                    lastDone = 0;
                    lastElapsed = 0;
                    WriteStatus(0, total, 0);
                    return;
                }
                if (done <= lastDone) return;
                double t = watch.Elapsed.TotalSeconds;
                bool finished = done >= total;
                double interval = intervalSeconds > 0 ? intervalSeconds : 30;
                if (!finished && t - lastPrinted < interval) return;
                lastPrinted = t;
                lastDone = done;
                lastElapsed = t;
                if (intervalSeconds > 0)
                {
                    output.WriteLine(Format(label, unit, done, total, t, now()));
                    output.Flush();
                }
                WriteStatus(done, total, t);
            }
        }

        /// <summary>状態ファイルを書き直す（一時ファイルに書いてから置き換えるので、読む側が書きかけを見ない）。</summary>
        private void WriteStatus(long done, long total, double elapsed)
        {
            if (statusPath == null) return;
            var current = now();
            var o = JsonValue.NewObject();
            o.Set("label", label);
            o.Set("unit", unit);
            o.Set("done", done);
            o.Set("total", total);
            o.Set("percent", total > 0 ? Math.Round(100.0 * done / total, 2) : 0);
            o.Set("elapsedSeconds", Math.Round(elapsed, 1));
            bool finished = done >= total && total > 0;
            o.Set("finished", finished);
            if (done > 0 && !finished)
            {
                double left = elapsed / done * (total - done);
                o.Set("remainingSeconds", Math.Round(left, 1));
                o.Set("finishesAt", current.AddSeconds(left).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
            }
            o.Set("updatedAt", current.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
            if (Context != null) o.Set("context", Context);
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(statusPath));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = statusPath + ".tmp";
                File.WriteAllText(tmp, o.ToString());
                File.Move(tmp, statusPath, true);
            }
            catch (IOException)
            {
                // 状態ファイルは補助なので、書けなくても処理は止めない
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        /// <summary>1 行の文。残り時間は、ここまでの平均の速さが続くとした見込み。</summary>
        internal static string Format(string label, string unit, long done, long total, double elapsedSeconds, DateTime current)
        {
            string head = $"[{label}] {Count(done, unit)}/{Count(total, unit)} {unit} ({(total > 0 ? 100.0 * done / total : 0):F1}%), elapsed {Duration(elapsedSeconds)}";
            if (done >= total) return head + ", done";
            double left = elapsedSeconds / done * (total - done);
            return head + $", about {Duration(left)} left (finishes around {current.AddSeconds(left):HH:mm})";
        }

        /// <summary>数の表示。単位が MB のときは、バイト数を MB にする。</summary>
        private static string Count(long n, string unit) =>
            unit == "MB" ? (n / 1048576.0).ToString("N0", CultureInfo.InvariantCulture) : n.ToString("N0", CultureInfo.InvariantCulture);

        /// <summary>秒を「1h05m」「12m30s」「45s」の形にする。</summary>
        internal static string Duration(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds)) return "?";
            long s = (long)Math.Round(Math.Max(0, seconds));
            if (s >= 3600) return $"{s / 3600}h{s % 3600 / 60:D2}m";
            if (s >= 60) return $"{s / 60}m{s % 60:D2}s";
            return s + "s";
        }
    }

    /// <summary>--progress と --progress-file の値。</summary>
    internal readonly struct ProgressOptions
    {
        public ProgressOptions(double interval, string statusPath)
        {
            Interval = interval;
            StatusPath = statusPath;
        }

        /// <summary>標準エラーに書く間隔（秒）。0 以下なら書かない。</summary>
        public double Interval { get; }

        /// <summary>状態ファイルのパス（null なら書かない）。</summary>
        public string StatusPath { get; }

        /// <summary>引数から読む。</summary>
        public static ProgressOptions From(CliArgs args) => new ProgressOptions(args.GetDouble("progress", 30), args.Get("progress-file"));
    }
}
