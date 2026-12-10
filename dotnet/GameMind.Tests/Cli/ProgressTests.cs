using System;
using System.Collections.Generic;
using System.IO;
using GameMind.Cli;
using GameMind.Samples.TestGames;
using GameMind.Samples.Training;
using GameMind.Training;
using Xunit;

namespace GameMind.Tests.Cli
{
    /// <summary>長い処理の途中経過（終わった数・経過時間・残り時間）の表示。</summary>
    [Collection(CliCollection.Name)]
    public class ProgressTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "gamemind-progress-" + Guid.NewGuid().ToString("N"));

        public ProgressTests()
        {
            Directory.CreateDirectory(dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }

        private static (int code, string stdout, string stderr) Run(params string[] argv)
        {
            var oldOut = Console.Out;
            var oldErr = Console.Error;
            var o = new StringWriter();
            var e = new StringWriter();
            Console.SetOut(o);
            Console.SetError(e);
            try
            {
                return (Program.Run(argv), o.ToString(), e.ToString());
            }
            finally
            {
                Console.SetOut(oldOut);
                Console.SetError(oldErr);
            }
        }

        [Fact]
        public void LineShowsCountElapsedRemainingAndFinishTime()
        {
            var now = new DateTime(2026, 12, 10, 0, 30, 0);
            // 40 局中 10 局を 15 分で終えた → 残り 30 局は 45 分、終わるのは 1:15
            Assert.Equal("[distill: teacher games] 10/40 games (25.0%), elapsed 15m00s, about 45m00s left (finishes around 01:15)",
                ProgressLine.Format("distill: teacher games", "games", 10, 40, 900, now));
            Assert.Equal("[offline Imitation] 3,000/3,000 steps (100.0%), elapsed 2h05m, done",
                ProgressLine.Format("offline Imitation", "steps", 3000, 3000, 7500, now));
            Assert.Equal("45s", ProgressLine.Duration(44.6));
            Assert.Equal("1h00m", ProgressLine.Duration(3600));
            Assert.Equal("?", ProgressLine.Duration(double.PositiveInfinity));
        }

        [Fact]
        public void ReportsAreThrottledButTheLastOneIsAlwaysWritten()
        {
            var w = new StringWriter();
            var p = new ProgressLine("x", "steps", 3600, w);
            for (int i = 1; i <= 100; i++) p.Report(i, 100);
            var lines = w.ToString().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            // 最初の 1 つ（間隔の起点）と最後の 1 つだけ
            Assert.Equal(2, lines.Length);
            Assert.StartsWith("[x] 1/100 steps", lines[0]);
            Assert.StartsWith("[x] 100/100 steps (100.0%)", lines[1]);
            // 遅れて届いた古い数は書かない。0 秒間隔は無効
            p.Report(50, 100);
            Assert.Equal(2, w.ToString().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Length);
            Assert.Null(new ProgressLine("x", "steps", 0, w).Callback);
            // 数え直すと、また最初から書く
            p.Restart("y");
            p.Report(1, 10);
            Assert.Contains("[y] 1/10 steps", w.ToString());
        }

        [Fact]
        public void StatusFileShowsRemainingTimeAndProgressCommandReadsIt()
        {
            string path = Path.Combine(dir, "p.json");
            var clock = new DateTime(2026, 12, 10, 1, 0, 0);
            var p = new ProgressLine("distill: teacher games", "games", 0, new StringWriter(), () => clock, path);
            Assert.NotNull(p.Callback);
            p.Report(0, 200);
            var start = GameMind.Neural.JsonValue.Parse(File.ReadAllText(path));
            Assert.Equal(0, start.GetNumber("done", -1));
            Assert.Contains("starting", ProgressCommand.Describe(start, clock));
            System.Threading.Thread.Sleep(50);
            p.Report(50, 200);
            var mid = GameMind.Neural.JsonValue.Parse(File.ReadAllText(path));
            Assert.Equal(50, mid.GetNumber("done", 0));
            Assert.Equal(25, mid.GetNumber("percent", 0));
            Assert.True(mid.GetNumber("remainingSeconds", -1) > 0);
            Assert.StartsWith("2026-12-10T01:00", mid.GetString("finishesAt", ""));
            string text = ProgressCommand.Describe(mid, clock);
            Assert.StartsWith("[distill: teacher games] 50/200 games (25.0%)", text);
            Assert.Contains("left (finishes around 01:00)", text);
            // 更新が長く止まっていたら知らせる
            Assert.Contains("last updated 1h00m ago", ProgressCommand.Describe(mid, clock.AddHours(1)));
            // 書きかけの一時ファイルは残らない
            Assert.False(File.Exists(path + ".tmp"));
        }

        [Fact]
        public void ArenaReportsEveryGameAndKeepsResultsUnchanged()
        {
            var game = new TicTacToeGame();
            var a = PlayerModel<TicTacToeState, int>.FromFactory("a", () => new RolloutEvaluator<TicTacToeState, int>(game.Rules), new SearchConfig { Budget = SearchBudget.Simulations(20) });
            var plain = new Arena<TicTacToeState, int>(game, new SelfPlayConfig { Threads = 3 }).Play(a, a, 10, 7);
            var seen = new List<long>();
            long lastTotal = -1;
            var arena = new Arena<TicTacToeState, int>(game, new SelfPlayConfig { Threads = 3 })
            {
                Progress = (done, total) => { lock (seen) { seen.Add(done); lastTotal = total; } },
            };
            var withProgress = arena.Play(a, a, 10, 7);
            Assert.Equal(plain.ToString(), withProgress.ToString());
            Assert.Equal(10, lastTotal);
            seen.Sort();
            // 始めの 0 と、1 局ごとに 1〜10
            Assert.Equal(new long[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 }, seen.ToArray());
        }

        [Fact]
        public void LongCommandsWriteProgressToStandardError()
        {
            string logs = Path.Combine(dir, "logs.gmr"), run = Path.Combine(dir, "run"), offline = Path.Combine(dir, "offline.gmm"), student = Path.Combine(dir, "student.gmm");
            var (rc, ro, re) = Run("record", "--rules", "tictactoe", "--a", "mcts", "--b", "random", "--games", "6", "--sims", "20", "--threads", "2", "--out", logs, "--progress", "0.001");
            Assert.True(rc == 0, ro + re);
            Assert.Contains("[record] 6/6 games (100.0%)", re);
            Assert.DoesNotContain("[record]", ro);

            var (oc, oo, oe) = Run("offline", "--rules", "tictactoe", "--logs", logs, "--mode", "bc", "--epochs", "2", "--batch", "16", "--out", offline, "--progress", "0.001");
            Assert.True(oc == 0, oo + oe);
            Assert.Matches(@"\[offline Imitation\] (\d+)/\1 steps \(100\.0%\)", oe);

            string trainConfig = Path.Combine(dir, "train.json");
            File.WriteAllText(trainConfig, "{\"trainStepsPerIteration\":12,\"minReplaySamples\":1}");
            var (tc, to, te) = Run("train", "--rules", "tictactoe", "--out", run, "--config", trainConfig, "--iterations", "2", "--games", "4", "--sims", "8", "--fast-sims", "4", "--threads", "2", "--progress", "0.001");
            Assert.True(tc == 0, to + te);
            Assert.Contains("[iteration 2/2 self-play] 4/4 games (100.0%)", te);
            Assert.Contains("[iteration 1/2 training] 12/12 steps (100.0%)", te);
            Assert.Contains("[train] 1/2 iterations (50.0%)", to);
            // train は <out>/progress.json に書き、終わったら全体の終了を記録する
            var status = GameMind.Neural.JsonValue.Parse(File.ReadAllText(Path.Combine(run, "progress.json")));
            Assert.True(status.Get("context").GetBool("runFinished", false));
            Assert.Equal(2, status.Get("context").GetNumber("iteration", 0));
            var (pc, po, _) = Run("progress", run);
            Assert.True(pc == 0, po);
            Assert.Contains("run: 2/2 iterations", po);
            Assert.Contains("finished", po);
            var (hc, ho, _) = Run("dashboard", "--run", run);
            Assert.True(hc == 0, ho);
            Assert.Contains("\"progress\":{", File.ReadAllText(Path.Combine(run, "dashboard.html")));

            // offline は大きなログの読み込みも数える（MB）
            Assert.Contains("[offline: reading logs.gmr]", oe);

            var (dc, dout, de) = Run("distill", "--rules", "tictactoe", "--teacher", Path.Combine(run, "model.gmm"), "--out", student, "--games", "4", "--sims", "8",
                "--steps", "20", "--batch", "16", "--threads", "2", "--progress", "0.001");
            Assert.True(dc == 0, dout + de);
            Assert.Contains("[distill: teacher games] 4/4 games (100.0%)", de);
            Assert.Contains("[distill: student training] 20/20 steps (100.0%)", de);

            // --progress-file：標準エラーを止めても状態ファイルには書く
            string statusPath = Path.Combine(dir, "record-progress.json");
            var (sc, so, se) = Run("record", "--rules", "tictactoe", "--a", "random", "--b", "random", "--games", "3", "--out", logs, "--progress", "0", "--progress-file", statusPath);
            Assert.True(sc == 0, so + se);
            Assert.DoesNotContain("[record]", se);
            var rec = GameMind.Neural.JsonValue.Parse(File.ReadAllText(statusPath));
            Assert.Equal("record", rec.GetString("label", ""));
            Assert.Equal(3, rec.GetNumber("done", 0));
            Assert.True(rec.GetBool("finished", false));

            // --progress 0 で書かない
            var (qc, qo, qe) = Run("record", "--rules", "tictactoe", "--a", "random", "--b", "random", "--games", "2", "--out", logs, "--progress", "0");
            Assert.True(qc == 0, qo + qe);
            Assert.DoesNotContain("[record]", qe);
        }
    }
}
