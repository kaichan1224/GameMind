using System;
using System.IO;
using GameMind.Neural;
using GameMind.Samples.Training;
using Xunit;

namespace GameMind.Tests.Cli
{
    /// <summary>gamemind explain --audit のテスト。</summary>
    [Collection(CliCollection.Name)]
    public class ExplainAuditTests
    {
        private static (int code, string output) Run(params string[] argv)
        {
            var oldOut = Console.Out;
            var oldErr = Console.Error;
            var sw = new StringWriter();
            Console.SetOut(sw);
            Console.SetError(sw);
            try
            {
                int code = GameMind.Cli.Program.Run(argv);
                return (code, sw.ToString());
            }
            finally
            {
                Console.SetOut(oldOut);
                Console.SetError(oldErr);
            }
        }

        [Fact]
        public void AuditChecksEveryScenario()
        {
            var (code, output) = Run("explain", "--rules", "battle", "--audit", "--sims", "800");
            Assert.True(code == 0, output);
            Assert.Contains("weakness", output);
            Assert.Contains("finish", output);
            Assert.Contains("照合 3/3", output);
            Assert.Contains("意図 3/3", output);

            var (code2, output2) = Run("explain", "--rules", "battle", "--audit", "--sims", "800", "--lang", "en", "--counterfactual", "false");
            Assert.True(code2 == 0, output2);
            Assert.Contains("verified 3/3", output2);
            Assert.DoesNotContain("counterfactual claims", output2);
        }

        [Fact]
        public void AttributionPrintsCellContributionsAndASanityCheck()
        {
            var game = new TicTacToeGame();
            var net = Network.Create(game.CreateNetworkConfig(), 7);
            var rng = new Xoshiro256(11);
            foreach (var p in net.Parameters)
                for (int i = 0; i < p.Value.Length; i++) p.Value.Data[i] += 0.2f * (rng.NextFloat() - 0.5f);
            string dir = Path.Combine(Path.GetTempPath(), "gamemind-attr-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "m.gmm");
                File.WriteAllBytes(path, GmmFormat.Save(net, new GmmSaveOptions { SchemaVersion = game.SchemaVersion }));
                var (code, output) = Run("explain", "--rules", "tictactoe", "--moves", "0,3,1,4", "--model", path, "--sims", "200", "--attribution", "ig", "--counterfactual", "false");
                Assert.True(code == 0, output);
                Assert.Contains("寄与（ig、基準点 zero）", output);
                Assert.Contains("特徴", output);
                Assert.Contains("健全性チェック（モデルのランダム化）", output);
                Assert.Contains("削除テスト", output);

                var (code2, output2) = Run("explain", "--rules", "tictactoe", "--moves", "0,3,1,4", "--model", path, "--sims", "200", "--attribution", "shapley", "--lang", "en", "--counterfactual", "false");
                Assert.True(code2 == 0, output2);
                Assert.Contains("Attribution (shapley, baseline zero)", output2);
                Assert.Contains("Sanity check", output2);

                var (code3, output3) = Run("explain", "--rules", "tictactoe", "--sims", "50", "--attribution", "ig");
                Assert.NotEqual(0, code3);
                Assert.Contains("--model <model.gmm>", output3);
                var (code4, output4) = Run("explain", "--rules", "tictactoe", "--model", path, "--sims", "50", "--attribution", "ig", "--baseline", "uniform");
                Assert.NotEqual(0, code4); // Vector のエンコーダでは uniform を使えない
                Assert.Contains("spatial or token", output4);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void VersusExplainsWhyNotTheOtherMove()
        {
            var (code, output) = Run("explain", "--rules", "tictactoe", "--moves", "0,3,1,4", "--sims", "2000", "--versus", "6", "--counterfactual", "false");
            Assert.True(code == 0, output);
            Assert.Contains("6にはプレイヤー1の5が有力な応手", output);
            var (code2, output2) = Run("explain", "--rules", "tictactoe", "--moves", "0,3,1,4", "--sims", "100", "--versus", "0");
            Assert.NotEqual(0, code2); // 埋まっているマス
        }

        [Fact]
        public void AuditNeedsScenarios()
        {
            var (code, output) = Run("explain", "--rules", "gomoku", "--audit", "--sims", "100");
            Assert.NotEqual(0, code);
            Assert.Contains("no scenarios", output);

            // 三目並べには場面集（勝ち・止める）がある
            var (code2, output2) = Run("explain", "--rules", "tictactoe", "--audit", "--sims", "2000");
            Assert.True(code2 == 0, output2);
            Assert.Contains("win", output2);
            Assert.Contains("block", output2);
        }
    }
}
