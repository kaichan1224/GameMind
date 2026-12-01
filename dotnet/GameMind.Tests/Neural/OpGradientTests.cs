using System;
using GameMind.Neural;
using Xunit;

namespace GameMind.Tests.Neural
{
    /// <summary>各演算の勾配を、パラメータと入力の両方で数値微分と照合する。</summary>
    public class OpGradientTests
    {
        [Fact]
        public void Linear()
        {
            var rng = new Xoshiro256(1);
            var x = GradCheck.Random(rng, 1f, 5, 7);
            var w = GradCheck.Random(rng, 0.5f, 7, 6);
            var b = GradCheck.Random(rng, 0.5f, 6);
            GradCheck.Check(t => t.Linear(x, w, b), new[] { x, w, b });
        }

        [Fact]
        public void LinearLarge_UsesBlockedAndParallelPaths()
        {
            // 4 行ブロック・列の端数・K ブロック境界をまたぐ大きさ
            var rng = new Xoshiro256(2);
            var x = GradCheck.Random(rng, 1f, 13, 300);
            var w = GradCheck.Random(rng, 0.1f, 300, 37);
            var b = GradCheck.Random(rng, 0.1f, 37);
            GradCheck.Check(t => t.Linear(x, w, b), new[] { x, w, b }, maxPerTensor: 12);
        }

        [Fact]
        public void AddScaleAddScaledAddBias()
        {
            var rng = new Xoshiro256(3);
            var a = GradCheck.Random(rng, 1f, 3, 4);
            var b = GradCheck.Random(rng, 1f, 3, 4);
            var bias = GradCheck.Random(rng, 1f, 4);
            GradCheck.Check(t => t.AddBias(t.AddScaled(t.Scale(t.Add(a, b), 1.7f), b, -0.6f), bias), new[] { a, b, bias });
        }

        [Fact]
        public void Activations()
        {
            var rng = new Xoshiro256(4);
            var x = GradCheck.Random(rng, 1.5f, 4, 6);
            GradCheck.Check(t => t.Gelu(x), new[] { x });
            GradCheck.Check(t => t.Tanh(x), new[] { x });
            // ReLU は 0 付近の折れ点を避ける
            for (int i = 0; i < x.Length; i++) if (Math.Abs(x.Data[i]) < 0.05f) x.Data[i] = 0.3f;
            GradCheck.Check(t => t.Relu(x), new[] { x });
            var g = GradCheck.Random(rng, 1.5f, 4, 6);
            var u = GradCheck.Random(rng, 1.5f, 4, 6);
            GradCheck.Check(t => t.SiluMul(g, u), new[] { g, u });
        }

        [Fact]
        public void LayerNorm()
        {
            var rng = new Xoshiro256(5);
            var x = GradCheck.Random(rng, 2f, 4, 9);
            var gamma = GradCheck.Random(rng, 1f, 9);
            var beta = GradCheck.Random(rng, 1f, 9);
            GradCheck.Check(t => t.LayerNorm(x, gamma, beta), new[] { x, gamma, beta });
        }

        [Fact]
        public void RmsNorm()
        {
            var rng = new Xoshiro256(6);
            var x = GradCheck.Random(rng, 2f, 4, 9);
            var gamma = GradCheck.Random(rng, 1f, 9);
            GradCheck.Check(t => t.RmsNorm(x, gamma), new[] { x, gamma });
        }

        [Fact]
        public void Conv2D()
        {
            var rng = new Xoshiro256(7);
            var x = GradCheck.Random(rng, 1f, 2, 4, 5, 3);
            var w = GradCheck.Random(rng, 0.3f, 3 * 3 * 3, 4);
            var b = GradCheck.Random(rng, 0.3f, 4);
            GradCheck.Check(t => t.Conv2D(x, w, b, 3), new[] { x, w, b });
            var w1 = GradCheck.Random(rng, 0.3f, 3, 2);
            GradCheck.Check(t => t.Conv2D(x, w1, null, 1), new[] { x, w1 });
        }

        [Fact]
        public void GlobalPoolAndPerSampleBias()
        {
            var rng = new Xoshiro256(8);
            // 最大値が近接しないよう、並べ替えた等間隔の値を使う
            var x = new Tensor(2, 3, 3, 4, true);
            var order = new int[x.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            rng.Shuffle(new Span<int>(order));
            for (int i = 0; i < x.Length; i++) x.Data[i] = order[i] * 0.1f - 3f;
            GradCheck.Check(t => t.GlobalPool(x), new[] { x });
            var bias = GradCheck.Random(rng, 1f, 2, 4);
            GradCheck.Check(t => t.AddPerSample(x, bias), new[] { x, bias });
        }

        [Fact]
        public void AttentionWithMask()
        {
            var rng = new Xoshiro256(9);
            var q = GradCheck.Random(rng, 1f, 2, 5, 8);
            var k = GradCheck.Random(rng, 1f, 2, 5, 8);
            var v = GradCheck.Random(rng, 1f, 2, 5, 8);
            var lengths = new[] { 5, 3 };
            GradCheck.Check(t => t.Attention(q, k, v, 2, lengths), new[] { q, k, v }, maxPerTensor: 40);
        }

        [Fact]
        public void TokenOps()
        {
            var rng = new Xoshiro256(10);
            var x = GradCheck.Random(rng, 1f, 2, 7, 4);
            var cls = GradCheck.Random(rng, 1f, 4);
            var seq = GradCheck.Random(rng, 1f, 3, 4);
            var row = GradCheck.Random(rng, 1f, 2, 4);
            var col = GradCheck.Random(rng, 1f, 2, 4);
            GradCheck.Check(t =>
            {
                var h = t.PrependToken(x, cls);
                h = t.AddPositional(h, seq, row, col, 1, 2, 2);
                return t.Add(t.Reshape(t.SelectToken(h, 0), 2, 4), t.Reshape(t.SelectToken(h, 6), 2, 4));
            }, new[] { x, cls, seq, row, col });
        }

        [Fact]
        public void Losses()
        {
            var rng = new Xoshiro256(11);
            var z = GradCheck.Random(rng, 1f, 3, 5);
            var target = new Tensor(3, 5);
            var mask = new Tensor(3, 5);
            for (int i = 0; i < 3; i++)
            {
                float sum = 0f;
                for (int j = 0; j < 5; j++)
                {
                    bool legal = j != i;
                    mask.Data[i * 5 + j] = legal ? 1f : 0f;
                    float v = legal ? rng.NextFloat() : 0f;
                    target.Data[i * 5 + j] = v;
                    sum += v;
                }
                for (int j = 0; j < 5; j++) target.Data[i * 5 + j] /= sum;
            }
            GradCheck.Check(t => t.SoftmaxCrossEntropy(z, target, mask), new[] { z });
            GradCheck.Check(t => t.SoftmaxCrossEntropy(z, target), new[] { z });
            var p = GradCheck.Random(rng, 1f, 3, 2);
            var y = GradCheck.Constant(rng, 1f, 3, 2);
            GradCheck.Check(t => t.MeanSquaredError(p, y), new[] { p });
            var bt = new Tensor(3, 2);
            for (int i = 0; i < bt.Length; i++) bt.Data[i] = rng.NextFloat();
            GradCheck.Check(t => t.BinaryCrossEntropy(p, bt), new[] { p });
        }

        [Fact]
        public void SharedInputAccumulatesFromSeveralUses()
        {
            var rng = new Xoshiro256(12);
            var x = GradCheck.Random(rng, 1f, 3, 4);
            var w = GradCheck.Random(rng, 0.5f, 4, 4);
            GradCheck.Check(t => t.Add(t.Linear(x, w, null), t.Gelu(t.Linear(t.Linear(x, w, null), w, null))), new[] { x, w });
        }
    }
}
