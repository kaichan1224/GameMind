using System;
using System.IO;
using GameMind.Neural;
using GameMind.Samples.Training;
using GameMind.Training;
using Xunit;

namespace GameMind.Tests.Cli
{
    /// <summary>学習の進捗・モデル管理のツール（train のスナップショットと検証、accuracy、models、dashboard）。</summary>
    [Collection(CliCollection.Name)]
    public class RunToolsTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "gamemind-runs-" + Guid.NewGuid().ToString("N"));

        public RunToolsTests()
        {
            Directory.CreateDirectory(dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }

        private static (int code, string output) Run(params string[] argv)
        {
            var oldOut = Console.Out;
            var oldErr = Console.Error;
            var sw = new StringWriter();
            Console.SetOut(sw);
            Console.SetError(sw);
            try
            {
                return (GameMind.Cli.Program.Run(argv), sw.ToString());
            }
            finally
            {
                Console.SetOut(oldOut);
                Console.SetError(oldErr);
            }
        }

        [Fact]
        public void TrainWritesSnapshotsAccuracyAndDashboard()
        {
            string val = Path.Combine(dir, "val.gmr"), run = Path.Combine(dir, "run");
            var (rc, ro) = Run("record", "--rules", "tictactoe", "--a", "mcts", "--b", "random", "--games", "20", "--sims", "50", "--threads", "2", "--out", val);
            Assert.True(rc == 0, ro);
            var (tc, to) = Run("train", "--rules", "tictactoe", "--out", run, "--iterations", "2", "--games", "8", "--sims", "16", "--fast-sims", "8", "--threads", "2",
                "--eval-every", "2", "--eval-games", "4", "--eval-sims", "16", "--snapshot-every", "1", "--validation", val);
            Assert.True(tc == 0, to);
            Assert.True(File.Exists(Path.Combine(run, "models", "iter-0001.gmm")));
            Assert.True(File.Exists(Path.Combine(run, "models", "iter-0002.json")));
            var snap = JsonValue.Parse(File.ReadAllText(Path.Combine(run, "models", "iter-0002.json")));
            Assert.NotNull(snap.Get("evalScore"));
            Assert.InRange(snap.GetNumber("policyTop1", -1), 0, 1);
            Assert.InRange(snap.GetNumber("brier", -1), 0, 1);
            Assert.Equal(10, snap.Get("accuracy").Get("calibration").Count);

            var (mc, mo) = Run("models", "--run", run, "--promote", "best");
            Assert.True(mc == 0, mo);
            Assert.Contains("* ", mo);
            Assert.True(File.Exists(Path.Combine(run, "best.gmm")));
            Assert.True(File.Exists(Path.Combine(run, "best.json")));

            string acc = Path.Combine(dir, "acc.json");
            var (ac, ao) = Run("accuracy", "--rules", "tictactoe", "--model", Path.Combine(run, "best.gmm"), "--data", val, "--json", acc);
            Assert.True(ac == 0, ao);
            Assert.Contains("手の一致率", ao);
            Assert.Contains("較正誤差", ao);

            var (dc, dout) = Run("dashboard", "--run", run, "--accuracy", acc);
            Assert.True(dc == 0, dout);
            string html = File.ReadAllText(Path.Combine(run, "dashboard.html"));
            Assert.DoesNotContain("/*DATA*/null", html);
            Assert.Contains("\"snapshots\":[{", html);
            Assert.Contains("\"extraAccuracy\":[{", html);
        }

        [Fact]
        public void DashboardWorksForEmptyRun()
        {
            string run = Path.Combine(dir, "empty");
            Directory.CreateDirectory(run);
            var (code, output) = Run("dashboard", "--run", run);
            Assert.True(code == 0, output);
            Assert.Contains("\"metrics\":[]", File.ReadAllText(Path.Combine(run, "dashboard.html")));
            var (mc, mo) = Run("models", "--run", run);
            Assert.Equal(0, mc);
            Assert.Contains("スナップショットがありません", mo);
        }

        [Theory]
        // 20 局の評価はぶれる：首位（反復 2 の 65%）と誤差の範囲で並ぶ新しいモデル（反復 6）を選ぶ
        [InlineData("0.2,0.65,0.45,0.45,0.55,0.45", 6)]
        // 早い時期に明らかに強く、その後落ちた：落ちる前の新しい方（反復 2）を選ぶ
        [InlineData("0.9,0.9,0.9,0.2,0.1,0.1", 2)]
        public void BestSnapshotSmoothsNoisyEvaluations(string scores, int expected)
        {
            string run = Path.Combine(dir, "noisy");
            Directory.CreateDirectory(Path.Combine(run, "models"));
            var list = scores.Split(',');
            for (int i = 0; i < list.Length; i++)
            {
                string name = Path.Combine(run, "models", $"iter-{i + 1:D4}");
                File.WriteAllBytes(name + ".gmm", new byte[] { 0 });
                double score = double.Parse(list[i], System.Globalization.CultureInfo.InvariantCulture);
                int wins = (int)Math.Round(score * 20);
                File.WriteAllText(name + ".json", $"{{\"iteration\":{i + 1},\"evalScore\":{list[i]},\"evalWins\":{wins},\"evalDraws\":0,\"evalLosses\":{20 - wins}}}");
            }
            var (code, output) = Run("models", "--run", run, "--promote", "best");
            Assert.True(code == 0, output);
            Assert.Contains($"promoted iteration {expected} ", output);
        }

        [Fact]
        public void AccuracyMeasuresCalibrationAgainstOutcomes()
        {
            // 価値の出力がほぼ一定の作りたてのネット：Brier は 0.25 前後、勝敗の的中率は偶然程度
            var game = new TicTacToeGame();
            string val = Path.Combine(dir, "v.gmr");
            var (rc, ro) = Run("record", "--rules", "tictactoe", "--a", "mcts", "--b", "random", "--games", "30", "--sims", "50", "--threads", "2", "--out", val);
            Assert.True(rc == 0, ro);
            var games = GmrFormat.ReadAll(val, out var header);
            var net = Network.Create(game.CreateNetworkConfig(), 3);
            var r = ModelAccuracy.Evaluate(net, header, games);
            Assert.True(r.Samples > 50);
            Assert.InRange(r.Brier, 0.15, 0.4);
            Assert.InRange(r.PolicyTop1, 0, 1);
            Assert.True(r.PolicyTop3 >= r.PolicyTop1);
            int sum = 0;
            foreach (var b in r.Calibration) sum += b.Count;
            Assert.Equal(r.Samples, sum);
            int phases = 0;
            foreach (var p in r.Phases) phases += p.Count;
            Assert.Equal(r.Samples, phases);

            // 方策の教師が空の局面は方策の指標から除く（価値の指標には数える）
            foreach (var g in games)
                foreach (var d in g.Decisions)
                    d.Policy = new float[d.Legal.Length];
            var empty = ModelAccuracy.Evaluate(net, header, games);
            Assert.Equal(r.Samples, empty.Samples);
            Assert.True(double.IsNaN(empty.PolicyTop1));
            Assert.Equal(r.Brier, empty.Brier, 6);
        }

        [Fact]
        public void NetworkCommandResolvesOverridesAndTrainUsesThem()
        {
            var (code, output) = Run("network", "--rules", "gomoku", "--network", "{\"size\":\"small\",\"policyHead\":\"Spatial\"}", "--compare", "--bench", "3",
                "--json", Path.Combine(dir, "net.json"));
            Assert.True(code == 0, output);
            Assert.Contains("resolved ResNet 64ch × 6 blocks", output);
            Assert.Contains("default  ResNet 32ch × 4 blocks", output);
            Assert.Contains("spatial policy head", output);
            Assert.Contains("large", output);
            var saved = JsonValue.Parse(File.ReadAllText(Path.Combine(dir, "net.json")));
            Assert.Equal("Spatial", saved.GetString("policyHead", null));

            // 書き間違いは分かりやすく失敗する
            (code, output) = Run("network", "--rules", "gomoku", "--network", "{\"widht\":8}", "--bench", "0");
            Assert.NotEqual(0, code);
            Assert.Contains("widht", output);

            // train は --network を既定に重ねる
            string run = Path.Combine(dir, "net-run");
            (code, output) = Run("train", "--rules", "tictactoe", "--out", run, "--iterations", "1", "--games", "2", "--threads", "1", "--sims", "8", "--fast-sims", "4",
                "--network", "{\"width\":24,\"blocks\":1}");
            Assert.True(code == 0, output);
            Assert.Contains("network ResMlp 24x1", File.ReadAllText(Path.Combine(run, "train.log")));
        }
    }
}
