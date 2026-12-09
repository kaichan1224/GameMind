using System;
using System.Diagnostics;
using System.IO;
using GameMind.Training;

namespace GameMind.Cli
{
    /// <summary>
    /// 長い処理の進み具合を、一定の間隔で 1 行ずつ標準エラーに書く（終わった数・割合・経過時間・残り時間の見込み・終わる時刻）。
    /// 標準出力の結果の行とは混ざらない。スレッド安全。
    /// </summary>
    internal sealed class ProgressLine
    {
        public const string Help = "--progress <seconds>      途中経過（終わった数・経過時間・残り時間）を何秒ごとに標準エラーに書くか（既定 30、0 で書かない）";

        private string label;
        private string unit;
        private readonly TextWriter output;
        private readonly double intervalSeconds;
        private readonly Func<DateTime> now;
        private readonly Stopwatch watch = Stopwatch.StartNew();
        private readonly object gate = new object();
        private double lastPrinted = double.NegativeInfinity;
        private long lastDone = -1;

        /// <param name="label">何の処理か（例 "teacher games"）。</param>
        /// <param name="unit">数える単位（例 "games"、"steps"）。</param>
        /// <param name="intervalSeconds">書く間隔（秒）。0 以下なら書かない。</param>
        /// <param name="output">書き先（既定は標準エラー）。</param>
        /// <param name="now">終わる時刻の計算に使う今の時刻（テスト用。既定は DateTime.Now）。</param>
        public ProgressLine(string label, string unit, double intervalSeconds, TextWriter output = null, Func<DateTime> now = null)
        {
            this.label = label;
            this.unit = unit;
            this.intervalSeconds = intervalSeconds;
            this.output = output ?? Console.Error;
            this.now = now ?? (() => DateTime.Now);
        }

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

        /// <summary>--progress の値（秒）。</summary>
        public static double Interval(CliArgs args) => args.GetDouble("progress", 30);

        /// <summary>進み具合の通知の受け口（<see cref="ProgressCallback"/> として渡す）。書かない設定なら null。</summary>
        public ProgressCallback Callback => intervalSeconds > 0 ? Report : (ProgressCallback)null;

        /// <summary>進み具合を受け取る。間隔が空いたときと、最後の 1 つが終わったときに書く。</summary>
        public void Report(long done, long total)
        {
            if (intervalSeconds <= 0 || done <= 0) return;
            lock (gate)
            {
                if (done <= lastDone) return;
                double t = watch.Elapsed.TotalSeconds;
                bool finished = done >= total;
                if (!finished && t - lastPrinted < intervalSeconds) return;
                lastPrinted = t;
                lastDone = done;
                output.WriteLine(Format(label, unit, done, total, t, now()));
                output.Flush();
            }
        }

        /// <summary>1 行の文。残り時間は、ここまでの平均の速さが続くとした見込み。</summary>
        internal static string Format(string label, string unit, long done, long total, double elapsedSeconds, DateTime current)
        {
            string head = $"[{label}] {done:N0}/{total:N0} {unit} ({(total > 0 ? 100.0 * done / total : 0):F1}%), elapsed {Duration(elapsedSeconds)}";
            if (done >= total) return head + ", done";
            double left = elapsedSeconds / done * (total - done);
            return head + $", about {Duration(left)} left (finishes around {current.AddSeconds(left):HH:mm})";
        }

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
}
