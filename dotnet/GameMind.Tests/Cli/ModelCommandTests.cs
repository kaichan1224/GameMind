using System;
using System.Collections.Generic;
using System.IO;
using GameMind.Neural;
using GameMind.Samples.Training;
using Xunit;

namespace GameMind.Tests.Cli
{
    /// <summary>標準出力を差し替えるので、他のテストと同時に走らせない。</summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class CliCollection
    {
        public const string Name = "Cli";
    }

    [Collection(CliCollection.Name)]
    public class ModelCommandTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "gamemind-cli-" + Guid.NewGuid().ToString("N"));

        public ModelCommandTests()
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
                int code = GameMind.Cli.Program.Run(argv);
                return (code, sw.ToString());
            }
            finally
            {
                Console.SetOut(oldOut);
                Console.SetError(oldErr);
            }
        }

        /// <summary>重みが乱数で初期化された三目並べのネットを .gmm（fp32）で保存する。</summary>
        private string SaveTicTacToeModel(string schema = "tictactoe-v1")
        {
            var game = new TicTacToeGame();
            var net = Network.Create(game.CreateNetworkConfig(), 7);
            // 作りたてのネットは出力ヘッドが 0 で出力が一定なので、学習後のように全パラメータへ乱数を足す
            var rng = new Xoshiro256(11);
            foreach (var p in net.Parameters)
            {
                for (int i = 0; i < p.Value.Length; i++) p.Value.Data[i] += 0.2f * (rng.NextFloat() - 0.5f);
            }
            string path = Path.Combine(dir, "source.gmm");
            File.WriteAllBytes(path, GmmFormat.Save(net, new GmmSaveOptions { SchemaVersion = schema, Metadata = new Dictionary<string, string> { ["generation"] = "3" } }));
            return path;
        }

        [Theory]
        [InlineData("fp32", WeightPrecision.Fp32)]
        [InlineData("fp16", WeightPrecision.Fp16)]
        [InlineData("int8", WeightPrecision.Int8)]
        public void ExportWritesVerifiableModel(string precision, WeightPrecision expected)
        {
            string src = SaveTicTacToeModel();
            string dst = Path.Combine(dir, "out-" + precision + ".gmm");
            var (code, output) = Run("export", src, "--rules", "tictactoe", "--precision", precision, "--samples", "16", "--out", dst, "--meta", "author=test");
            Assert.True(code == 0, output);
            var model = GmmFormat.Load(File.ReadAllBytes(dst));
            Assert.Equal(expected, model.Precision);
            Assert.Equal(16, model.Samples.Count);
            Assert.Equal("tictactoe-v1", model.Fingerprint.SchemaVersion);
            Assert.Equal("3", model.Metadata["generation"]); // 元のメタデータを引き継ぐ
            Assert.Equal("test", model.Metadata["author"]);
            Assert.Equal("tictactoe", model.Metadata["game"]);
            // 同梱サンプルは実際の局面（石は 0/1、少なくとも 1 つは空でない盤）
            Assert.Contains(model.Samples, s => Array.Exists(s.Input, x => x != 0f));
            Assert.All(model.Samples, s => Assert.All(s.Input, x => Assert.True(x == 0f || x == 1f)));
            Assert.True(model.VerifySamples(1e-5f) <= 1e-5f);

            var (vcode, voutput) = Run("verify", dst, "--rules", "tictactoe");
            Assert.True(vcode == 0, voutput);
            Assert.Contains("PASS", voutput);
        }

        [Fact]
        public void QuantizedModelsAreSmallerAndClose()
        {
            string src = SaveTicTacToeModel();
            long fp32 = 0, fp16 = 0, int8 = 0;
            foreach (var p in new[] { "fp32", "fp16", "int8" })
            {
                string dst = Path.Combine(dir, p + ".gmm");
                var (code, output) = Run("export", src, "--precision", p, "--out", dst);
                Assert.True(code == 0, output);
                long len = new FileInfo(dst).Length;
                if (p == "fp32") fp32 = len; else if (p == "fp16") fp16 = len; else int8 = len;
            }
            Assert.InRange((double)fp16 / fp32, 0.45, 0.6);
            Assert.InRange((double)int8 / fp32, 0.2, 0.4);

            // 元の fp32 ネットとの差は量子化の分だけ（0 ではないが小さい）
            var source = GmmFormat.Load(File.ReadAllBytes(src));
            var q = GmmFormat.Load(File.ReadAllBytes(Path.Combine(dir, "int8.gmm")));
            float drift = GameMind.Cli.ModelIo.MaxOutputDifference(source.Network, q.Network, source.Samples);
            Assert.InRange(drift, 1e-6f, 0.1f);
        }

        [Fact]
        public void ExportFailsWhenQuantizationErrorExceedsTolerance()
        {
            string src = SaveTicTacToeModel();
            var (code, output) = Run("export", src, "--precision", "int8", "--tolerance", "1e-9", "--out", Path.Combine(dir, "bad.gmm"));
            Assert.Equal(4, code);
            Assert.Contains("exceeds tolerance", output);
        }

        [Fact]
        public void VerifyReportsIncompatibleGame()
        {
            string src = SaveTicTacToeModel();
            var (code, output) = Run("verify", src, "--rules", "gomoku", "--settings", "{\"boardSize\":9}");
            Assert.Equal(4, code);
            Assert.Contains("action space size: model has 9, game has", output);
            Assert.Contains("FAIL", output);

            var (code2, output2) = Run("verify", src, "--rules", "tictactoe", "--schema", "tictactoe-v2");
            Assert.Equal(4, code2);
            Assert.Contains("schema version", output2);
        }

        [Fact]
        public void VerifyDetectsCorruptFile()
        {
            string src = SaveTicTacToeModel();
            var bytes = File.ReadAllBytes(src);
            bytes[bytes.Length / 2] ^= 0x5A;
            string bad = Path.Combine(dir, "corrupt.gmm");
            File.WriteAllBytes(bad, bytes);
            var (code, output) = Run("verify", bad);
            Assert.Equal(2, code);
            Assert.Contains("error:", output);
        }

        [Fact]
        public void ExplainFindsTicTacToeWinAndNamesIt()
        {
            // X: 0, 1 / O: 3, 4 → X の手番で 2 に置けば勝ち
            var (code, output) = Run("explain", "--rules", "tictactoe", "--moves", "0,3,1,4", "--sims", "600", "--json");
            Assert.True(code == 0, output);
            var json = JsonValue.Parse(output.Trim());
            Assert.Equal(2, json.GetInt("bestActionIndex", -1));
            Assert.Equal(0, json.GetInt("player", -1));
            Assert.True(json.GetNumber("winRate", 0) > 0.9);
        }

        [Fact]
        public void ExplainBattleScenarioIncludesCounterfactuals()
        {
            var (code, output) = Run("explain", "--rules", "battle", "--scenario", "0", "--sims", "1500");
            Assert.True(code == 0, output);
            Assert.Contains("を選びました", output);
            Assert.Contains("仮定「自分の HP が半分」", output);

            var (code2, output2) = Run("explain", "--rules", "battle", "--scenario", "0", "--sims", "1500", "--lang", "en", "--counterfactual", "false");
            Assert.True(code2 == 0, output2);
            Assert.Contains("Chose ", output2);
            Assert.DoesNotContain("If ", output2);
        }

        [Fact]
        public void ExplainRejectsIllegalMoves()
        {
            var (code, output) = Run("explain", "--rules", "tictactoe", "--moves", "4,4");
            Assert.Equal(2, code);
            Assert.Contains("not legal", output);
        }
    }
}
