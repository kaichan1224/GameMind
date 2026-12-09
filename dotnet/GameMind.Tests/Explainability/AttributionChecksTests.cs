using System;
using System.Linq;
using GameMind.Explainability;
using GameMind.Neural;
using GameMind.Samples.TestGames;
using GameMind.Tests.Neural;
using Xunit;
using Xunit.Abstractions;
using static GameMind.Tests.Explainability.ExplainTestUtil;

namespace GameMind.Tests.Explainability
{
    /// <summary>寄与の健全性チェックのテスト。</summary>
    public class AttributionChecksTests
    {
        private readonly ITestOutputHelper output;

        public AttributionChecksTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        private static Network Net(NetworkKind kind)
        {
            var cfg = kind == NetworkKind.ResMlp
                ? NetworkConfig.ResMlp(EncoderShape.Vector(18), 9, 2, 32, 2)
                : NetworkConfig.Transformer(EncoderShape.Tokens(11, 4, 3, 3), 9, 2, 16, 2, 2);
            var net = Network.Create(cfg, 17);
            foreach (var p in net.Parameters)
            {
                if (p.Name.StartsWith("value.out") || p.Name.StartsWith("policy.out"))
                    for (int i = 0; i < p.Value.Length; i++) p.Value.Data[i] *= 20f;
            }
            return net;
        }

        [Fact]
        public void RankCorrelationIsSpearman()
        {
            Assert.Equal(1f, AttributionChecks.RankCorrelation(new[] { 1f, 2f, 3f }, new[] { 10f, 20f, 30f }), 5);
            Assert.Equal(-1f, AttributionChecks.RankCorrelation(new[] { 1f, 2f, 3f }, new[] { 3f, 2f, 1f }, absolute: false), 5);
            // 絶対値で比べると符号の違いは問わない
            Assert.Equal(1f, AttributionChecks.RankCorrelation(new[] { 1f, -2f, 3f }, new[] { -1f, 2f, -3f }), 5);
            Assert.True(float.IsNaN(AttributionChecks.RankCorrelation(new[] { 1f, 1f }, new[] { 1f, 2f })));
            Assert.Throws<ArgumentException>(() => AttributionChecks.RankCorrelation(new[] { 1f }, new[] { 1f, 2f }));
        }

        [Fact]
        public void ModelRandomizationSeparatesModelDependentFromInputOnlyExplanations()
        {
            var net = Net(NetworkKind.ResMlp);
            string before = Snapshot(net);
            // 密な入力では、IG はネットの重みに依存するので、ランダムにすると変わる（合格）
            var rng = new Xoshiro256(5);
            var dense = Enumerable.Range(0, 18).Select(_ => rng.NextGaussian()).ToArray();
            var ig = AttributionChecks.ModelRandomization(net, n => IntegratedGradients.Attribute(NetworkFunction.Value(n), dense).Attributions, new Xoshiro256(1));
            foreach (var s in ig.Steps) output.WriteLine("IG " + s);
            output.WriteLine(ig.ToString());
            Assert.True(ig.Passed);
            Assert.True(ig.Steps.Count > 3);

            // one-hot の盤面と全部 0 の基準点では、空きマスの寄与がすべて 0 になり、順位は「どの入力が 1 か」でほぼ決まる。
            // モデルをランダムにしても順位が変わらない（チェックがこの落とし穴を見つける。ガイドの「基準点の選び方」）
            var x = new float[18];
            new TicTacToeVectorEncoder().Encode(TicTacToeState.Parse("XO.XO...."), 0, x);
            var sparse = AttributionChecks.ModelRandomization(net, n => IntegratedGradients.Attribute(NetworkFunction.Value(n), x).Attributions, new Xoshiro256(1));
            output.WriteLine("one-hot, zero baseline: " + sparse);
            Assert.False(sparse.Passed);

            // 入力そのものを「寄与」とする説明は、モデルをランダムにしても変わらない（不合格）
            var inputOnly = AttributionChecks.ModelRandomization(net, n => x.Select(v => v * 0.5f).ToArray(), new Xoshiro256(1));
            Assert.False(inputOnly.Passed);
            Assert.Equal(1f, inputOnly.FinalCorrelation, 5);

            Assert.Equal(before, Snapshot(net)); // 元のネットは変えない
        }

        [Fact]
        public void DeletionRewardsFaithfulAttributions()
        {
            // f(x) = w·x：IG の寄与は w_i x_i（厳密）
            var w = new[] { 3f, -1f, 0.5f, 2f, 0f, -2f, 1f, 4f };
            var f = ScalarFunction.From(w.Length, v => w.Select((wi, i) => wi * v[i]).Sum(), (v, g) =>
            {
                for (int i = 0; i < w.Length; i++) g[i] = w[i];
                return w.Select((wi, i) => wi * v[i]).Sum();
            });
            var x = Enumerable.Repeat(1f, w.Length).ToArray();
            var ig = IntegratedGradients.Attribute(f, x);
            var good = AttributionChecks.Deletion(f, x, default, ig.Attributions, null, new Xoshiro256(2), 16);
            output.WriteLine("IG: " + good);
            Assert.True(good.BeatsRandom);
            Assert.Equal(w.Length + 1, good.Curve.Length);
            Assert.Equal(f.Evaluate(x), good.Curve[0], 5);
            Assert.Equal(0f, good.Curve[w.Length], 5);

            // 逆向きの寄与は、ランダムな順より悪い
            var reversed = AttributionChecks.Deletion(f, x, default, ig.Attributions.Select(a => -a).ToArray(), null, new Xoshiro256(2), 16);
            output.WriteLine("reversed: " + reversed);
            Assert.False(reversed.BeatsRandom);

            // 基準点を変えても順位が保たれる（線形なので寄与は w_i (x_i − b_i)）
            float agree = AttributionChecks.BaselineAgreement(b => IntegratedGradients.Attribute(f, x, b).Attributions,
                new[] { new float[w.Length], Enumerable.Repeat(0.1f, w.Length).ToArray() });
            Assert.True(agree > 0.95f);
            // 片方の基準点が入力と同じ特徴を持つと、結論が変わる
            float disagree = AttributionChecks.BaselineAgreement(b => IntegratedGradients.Attribute(f, x, b).Attributions,
                new[] { new float[w.Length], new[] { 1f, 1f, 1f, 1f, 0f, 0f, 0f, 0f } });
            Assert.True(disagree < agree);
        }

        [Fact]
        public void RolloutAgreementComparesWithTokenIg()
        {
            var net = Net(NetworkKind.Transformer);
            var enc = new TicTacToeTokenEncoder();
            var x = new float[enc.Shape.Size];
            int tokens = enc.Encode(TicTacToeState.Parse("XO.XO.X.."), 0, x);
            var rollout = AttentionRollout.Compute(net, x, tokens);
            var groups = FeatureGroups.Tokens(11, 4);
            var ig = IntegratedGradients.Attribute(NetworkFunction.Value(net, 0, tokens), x).GroupBy(groups);
            var tokenIg = new float[tokens];
            Array.Copy(ig.Attributions, tokenIg, tokens);
            float c = AttributionChecks.RankCorrelation(rollout.TokenImportance, tokenIg);
            output.WriteLine($"rollout vs IG rank correlation: {c:F3}");
            Assert.InRange(c, -1f, 1f);
            if (tokens == ig.Attributions.Length) Assert.Equal(c, AttributionChecks.RolloutAgreement(rollout, ig), 5);
            // 特徴ごとの寄与（トークンでまとめていない）とは比べられない
            var raw = IntegratedGradients.Attribute(NetworkFunction.Value(net, 0, tokens), x);
            Assert.Throws<ArgumentException>(() => AttributionChecks.RolloutAgreement(rollout, raw));
        }
    }
}
