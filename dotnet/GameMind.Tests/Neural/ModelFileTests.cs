using System;
using System.Collections.Generic;
using System.IO;
using GameMind.Neural;
using Xunit;

namespace GameMind.Tests.Neural
{
    public class ModelFileTests
    {
        private static float MaxAbsDiff(Tensor a, Tensor b)
        {
            float m = 0f;
            for (int i = 0; i < a.Length; i++) m = Math.Max(m, Math.Abs(a.Data[i] - b.Data[i]));
            return m;
        }

        private static (NetworkOutput, NetworkOutput) Compare(Network a, Network b, int batch, ulong seed)
        {
            var rng = new Xoshiro256(seed);
            var x = NetworkTests.RandomInput(a, batch, rng);
            var counts = new int[batch];
            for (int i = 0; i < batch; i++) counts[i] = a.Config.Kind == NetworkKind.Transformer ? 1 + rng.NextInt(a.Config.Input.MaxTokens) : 0;
            var oa = a.CreateOutput();
            var ob = b.CreateOutput();
            a.Forward(new Tape(false), x, counts, oa);
            b.Forward(new Tape(false), x, counts, ob);
            return (oa, ob);
        }

        [Theory]
        [InlineData(NetworkKind.ResMlp)]
        [InlineData(NetworkKind.ResNet)]
        [InlineData(NetworkKind.Transformer)]
        public void Fp32RoundTripIsExact(NetworkKind kind)
        {
            var net = Network.Create(NetworkTests.SmallConfig(kind, 3), 21);
            var bytes = GmmFormat.Save(net, new GmmSaveOptions { SchemaVersion = "ttt-v1", Metadata = new Dictionary<string, string> { ["generation"] = "12" } });
            var model = GmmFormat.Load(bytes);
            Assert.Equal(GmmFormat.CurrentVersion, model.FormatVersion);
            Assert.Equal(WeightPrecision.Fp32, model.Precision);
            Assert.Equal("ttt-v1", model.Fingerprint.SchemaVersion);
            Assert.Equal("12", model.Metadata["generation"]);
            Assert.Equal(net.Config.ToJson().ToString(), model.Network.Config.ToJson().ToString());
            var (a, b) = Compare(net, model.Network, 4, 1);
            Assert.Equal(0f, MaxAbsDiff(a.Policy, b.Policy));
            Assert.Equal(0f, MaxAbsDiff(a.Value, b.Value));
            for (int i = 0; i < a.Aux.Length; i++) Assert.Equal(0f, MaxAbsDiff(a.Aux[i], b.Aux[i]));
            Assert.Equal(0f, model.VerifySamples(0f));
        }

        [Fact]
        public void Fp16AndInt8ErrorsAreWithinTolerance()
        {
            var config = NetworkConfig.ResMlp(EncoderShape.Vector(18), 9, 2, 64, 3);
            var net = Network.Create(config, 5);
            var fp32 = GmmFormat.Save(net);
            var fp16 = GmmFormat.Save(net, new GmmSaveOptions { Precision = WeightPrecision.Fp16 });
            var int8 = GmmFormat.Save(net, new GmmSaveOptions { Precision = WeightPrecision.Int8 });
            Assert.True(fp16.Length < fp32.Length * 0.6, $"fp16 {fp16.Length} vs fp32 {fp32.Length}");
            Assert.True(int8.Length < fp32.Length * 0.4, $"int8 {int8.Length} vs fp32 {fp32.Length}");

            var m16 = GmmFormat.Load(fp16);
            var m8 = GmmFormat.Load(int8);
            // 同梱サンプルは丸めた重みで作るので、読み込み後は丸め誤差なしで一致する
            Assert.True(m16.VerifySamples(1e-5f) <= 1e-5f);
            Assert.True(m8.VerifySamples(1e-5f) <= 1e-5f);

            // 元のネットとの差：ロジットの尺度に対して小さい
            var (a, b16) = Compare(net, m16.Network, 16, 2);
            var (_, b8) = Compare(net, m8.Network, 16, 2);
            float scale = 0f;
            for (int i = 0; i < a.Policy.Length; i++) scale = Math.Max(scale, Math.Abs(a.Policy.Data[i]));
            float e16 = MaxAbsDiff(a.Policy, b16.Policy), e8 = MaxAbsDiff(a.Policy, b8.Policy);
            Assert.True(e16 <= 2e-3f * Math.Max(1f, scale), $"fp16 policy error {e16} (scale {scale})");
            Assert.True(e8 <= 3e-2f * Math.Max(1f, scale), $"int8 policy error {e8} (scale {scale})");
            Assert.True(MaxAbsDiff(a.Value, b16.Value) <= 2e-3f);
            Assert.True(MaxAbsDiff(a.Value, b8.Value) <= 3e-2f);

            // int8 はバイアス・正規化を fp32 のまま保存する
            for (int i = 0; i < net.Parameters.Count; i++)
            {
                var p = net.Parameters[i];
                if (p.Kind == ParameterKind.Weight) continue;
                for (int j = 0; j < p.Length; j++) Assert.Equal(p.Value.Data[j], m8.Network.Parameters[i].Value.Data[j]);
            }
        }

        [Fact]
        public void FingerprintMismatchIsReportedSpecifically()
        {
            var net = Network.Create(NetworkConfig.ResMlp(EncoderShape.Vector(18), 9, 2, 16, 1), 1);
            var model = GmmFormat.Load(GmmFormat.Save(net, new GmmSaveOptions { SchemaVersion = "ttt-v1" }));
            model.CheckCompatibility(new TicTacToeVectorEncoder(), new CellActionSpace(), 2, "ttt-v1");
            var e = Assert.Throws<ModelCompatibilityException>(() => model.CheckCompatibility(EncoderShape.Vector(20), 10, 3, "ttt-v2"));
            Assert.Equal(4, e.Differences.Count);
            Assert.Contains("Vector(18)", e.Differences[0]);
            Assert.Contains("Vector(20)", e.Differences[0]);
            Assert.Contains("action space size", e.Differences[1]);
            Assert.Contains("player count", e.Differences[2]);
            Assert.Contains("ttt-v2", e.Differences[3]);
            Assert.Single(model.FindDifferences(EncoderShape.Vector(18), 9, 2, "other"));
        }

        [Fact]
        public void CorruptedOrForeignFilesAreRejected()
        {
            var net = Network.Create(NetworkConfig.ResMlp(EncoderShape.Vector(4), 3, 2, 8, 1), 1);
            var bytes = GmmFormat.Save(net);

            var flipped = (byte[])bytes.Clone();
            flipped[bytes.Length / 2] ^= 0x40;
            Assert.Contains("checksum", Assert.Throws<ModelFormatException>(() => GmmFormat.Load(flipped)).Message);

            var truncated = new byte[bytes.Length - 20];
            Array.Copy(bytes, truncated, truncated.Length);
            Assert.Throws<ModelFormatException>(() => GmmFormat.Load(truncated));

            Assert.Contains("magic", Assert.Throws<ModelFormatException>(() => GmmFormat.Load(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 })).Message);

            var newer = (byte[])bytes.Clone();
            newer[4] = 99;
            Assert.Contains("newer", Assert.Throws<ModelFormatException>(() => GmmFormat.Load(newer)).Message);
        }

        [Fact]
        public void StreamApiAndUserSamples()
        {
            var config = NetworkConfig.Transformer(new TicTacToeTokenEncoder().Shape, 9, 2, 16, 1, 2);
            var net = Network.Create(config, 3);
            var enc = new TicTacToeTokenEncoder();
            var inputs = new List<float[]>();
            var counts = new List<int>();
            foreach (var s in TrainingTests.RandomPositions(3, 4))
            {
                var x = new float[enc.Shape.Size];
                counts.Add(enc.Encode(s, s.Turn, x));
                inputs.Add(x);
            }
            var ms = new MemoryStream();
            GmmFormat.Save(net, ms, new GmmSaveOptions { SampleInputs = inputs, SampleTokenCounts = counts, Precision = WeightPrecision.Fp16 });
            ms.Position = 0;
            var model = GmmFormat.Load(ms);
            Assert.Equal(3, model.Samples.Count);
            Assert.Equal(counts[1], model.Samples[1].TokenCount);
            Assert.True(model.VerifySamples(1e-5f) <= 1e-5f);
        }

        [Fact]
        public void HalfConversion()
        {
            float[] exact = { 0f, -0f, 1f, -2f, 0.5f, 65504f, 6.1035156e-5f, 5.9604645e-8f, 1000.5f };
            foreach (var v in exact) Assert.Equal(v, HalfPrecision.ToFloat(HalfPrecision.FromFloat(v)));
            Assert.True(float.IsPositiveInfinity(HalfPrecision.ToFloat(HalfPrecision.FromFloat(1e6f))));
            Assert.True(float.IsNaN(HalfPrecision.ToFloat(HalfPrecision.FromFloat(float.NaN))));
            Assert.Equal(0f, HalfPrecision.ToFloat(HalfPrecision.FromFloat(1e-9f)));
            var rng = new Xoshiro256(1);
            for (int i = 0; i < 10000; i++)
            {
                float v = (rng.NextFloat() * 2f - 1f) * MathF.Pow(2f, rng.NextInt(20) - 10);
                float r = HalfPrecision.ToFloat(HalfPrecision.FromFloat(v));
                Assert.True(Math.Abs(r - v) <= Math.Abs(v) * (1f / 2048f) + 6e-8f, $"{v} -> {r}");
            }
            // 最近接偶数への丸め：1 + 2^-11 は 1 に、1 + 3·2^-11 は 1 + 2^-9 に
            Assert.Equal(1f, HalfPrecision.ToFloat(HalfPrecision.FromFloat(1f + 1f / 2048f)));
            Assert.Equal(1f + 1f / 512f, HalfPrecision.ToFloat(HalfPrecision.FromFloat(1f + 3f / 2048f)));
        }

        [Fact]
        public void JsonParseAndWrite()
        {
            var v = JsonValue.Parse("{ \"a\": [1, 2.5, -3e2, true, false, null], \"b\": \"x\\\"y\\n\\u00e9\", \"c\": {} }");
            Assert.Equal(3, v.Count);
            Assert.Equal(-300.0, v["a"][2].NumberValue);
            Assert.Equal("x\"y\né", v["b"].StringValue);
            Assert.Equal(JsonKind.Null, v["a"][5].Kind);
            var round = JsonValue.Parse(v.ToString());
            Assert.Equal(v.ToString(), round.ToString());
            Assert.Throws<FormatException>(() => JsonValue.Parse("{\"a\": }"));
            Assert.Throws<FormatException>(() => JsonValue.Parse("[1, 2"));
            Assert.Throws<FormatException>(() => JsonValue.Parse("{} x"));
        }
    }
}
