using System;
using System.IO;
using System.Text;
using GameMind.Neural;
using GameMind.Samples.TestGames;
using GameMind.Samples.Training;
using Xunit;

namespace GameMind.Tests.Neural
{
    /// <summary>コード点検（M4・M5）で直したニューラル層の不具合の回帰テスト。</summary>
    public class NeuralRobustnessTests
    {
        [Theory]
        [InlineData(0f)]
        [InlineData(-1f)]
        [InlineData(float.NaN)]
        [InlineData(float.PositiveInfinity)]
        public void PolicyTemperatureMustBePositiveAndFinite(float t)
        {
            var game = new TicTacToeGame();
            var ev = new NeuralEvaluator<TicTacToeState, int>(Network.Create(game.CreateNetworkConfig(), 1), game.Encoder, game.ActionSpace);
            Assert.Throws<ArgumentOutOfRangeException>(() => ev.PolicyTemperature = t);
            ev.PolicyTemperature = 0.5f;
            Assert.Equal(0.5f, ev.PolicyTemperature);
        }

        /// <summary>.gmm のヘッダー（JSON）を書き換え、チェックサムを付け直したバイト列を作る。</summary>
        private static byte[] WithHeader(byte[] data, Func<string, string> edit)
        {
            int oldLen = BitConverter.ToInt32(data, 6);
            string header = Encoding.UTF8.GetString(data, 10, oldLen);
            byte[] h = Encoding.UTF8.GetBytes(edit(header));
            var ms = new MemoryStream();
            ms.Write(data, 0, 6);
            ms.Write(BitConverter.GetBytes(h.Length), 0, 4);
            ms.Write(h, 0, h.Length);
            ms.Write(data, 10 + oldLen, data.Length - 4 - (10 + oldLen));
            var body = ms.ToArray();
            uint crc = Crc32.Compute(body, 0, body.Length);
            var result = new byte[body.Length + 4];
            Buffer.BlockCopy(body, 0, result, 0, body.Length);
            Buffer.BlockCopy(BitConverter.GetBytes(crc), 0, result, body.Length, 4);
            return result;
        }

        [Fact]
        public void ModelWithAHugeDeclaredNetworkIsRejectedBeforeAllocation()
        {
            var game = new TicTacToeGame();
            var config = game.CreateNetworkConfig();
            var data = GmmFormat.Save(Network.Create(config, 1));
            Assert.NotNull(GmmFormat.Load(WithHeader(data, s => s))); // 書き換えの手順そのものは正しい
            string width = "\"width\":" + config.Width;
            var huge = WithHeader(data, s =>
            {
                Assert.Contains(width, s);
                return s.Replace(width, "\"width\":1000000");
            });
            // 以前は幅 100 万のネットを作ろうとしてメモリを使い切った
            var e = Assert.Throws<ModelFormatException>(() => GmmFormat.Load(huge));
            Assert.Contains("parameters", e.Message);
        }
    }
}
