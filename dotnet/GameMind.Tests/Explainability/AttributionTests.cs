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
    public class AttributionTests
    {
        private readonly ITestOutputHelper output;

        public AttributionTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        /// <summary>f(x) = tanh(w·x) + x0·x1 − 0.5·x2²（勾配は解析的に）。</summary>
        private static IDifferentiableFunction Analytic()
        {
            float[] w = { 0.7f, -0.4f, 0.3f, 1.1f };
            return ScalarFunction.From(4,
                x => MathF.Tanh(Dot(w, x)) + x[0] * x[1] - 0.5f * x[2] * x[2],
                (x, g) =>
                {
                    float t = MathF.Tanh(Dot(w, x));
                    float d = 1f - t * t;
                    for (int i = 0; i < 4; i++) g[i] = d * w[i];
                    g[0] += x[1];
                    g[1] += x[0];
                    g[2] -= x[2];
                    return t + x[0] * x[1] - 0.5f * x[2] * x[2];
                });
        }

        private static float Dot(float[] a, float[] b)
        {
            float s = 0f;
            for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
            return s;
        }

        [Theory]
        [InlineData(IntegrationRule.Midpoint, 64, 2e-3)]
        [InlineData(IntegrationRule.Trapezoid, 64, 2e-3)]
        [InlineData(IntegrationRule.GaussLegendre, 8, 5e-5)]
        public void IntegratedGradientsSatisfyCompletenessOnAnalyticFunction(IntegrationRule rule, int steps, double tol)
        {
            var f = Analytic();
            float[] x = { 1.2f, -0.8f, 0.5f, 0.9f };
            float[] b = { -0.3f, 0.2f, 0.0f, -0.5f };
            var r = IntegratedGradients.Attribute(f, x, b, steps, rule);
            output.WriteLine($"{rule}: delta={r.Delta:F6}, sum={r.Sum:F6}, error={r.CompletenessError:E2}");
            Assert.Equal(f.Evaluate(x), r.Output);
            Assert.Equal(f.Evaluate(b), r.BaselineOutput);
            Assert.True(r.CompletenessError < tol, $"completeness error {r.CompletenessError}");
            // 基準点と同じ値の特徴の寄与は 0（x2 は基準点と違うが、x の差が 0 の特徴を別に確認）
            var same = IntegratedGradients.Attribute(f, x, new[] { x[0], 0.2f, 0.0f, -0.5f }, steps, rule);
            Assert.Equal(0f, same.Attributions[0]);
        }

        [Fact]
        public void IntegratedGradientsOnLinearFunctionAreExact()
        {
            // 線形関数では φ_i = w_i (x_i − x′_i) が厳密に成り立つ
            float[] w = { 2f, -1f, 0.5f };
            var f = ScalarFunction.From(3, x => Dot(w, x), (x, g) => { Array.Copy(w, g, 3); return Dot(w, x); });
            var r = IntegratedGradients.Attribute(f, new[] { 1f, 2f, 3f }, null, 4);
            Assert.Equal(2f, r.Attributions[0], 5);
            Assert.Equal(-2f, r.Attributions[1], 5);
            Assert.Equal(1.5f, r.Attributions[2], 5);
            Assert.True(r.CompletenessError < 1e-5f);
        }

        private static Network MakeNetwork(NetworkKind kind, ValueHeadKind valueHead = ValueHeadKind.Wdl)
        {
            NetworkConfig cfg;
            switch (kind)
            {
                case NetworkKind.ResMlp: cfg = NetworkConfig.ResMlp(EncoderShape.Vector(18), 9, 2, 32, 2); break;
                case NetworkKind.ResNet: cfg = NetworkConfig.ResNet(EncoderShape.Spatial(3, 3, 3), 9, 2, 16, 2); break;
                default: cfg = NetworkConfig.Transformer(EncoderShape.Tokens(11, 4, 3, 3), 9, 2, 16, 2, 2); break;
            }
            cfg.ValueHead = valueHead;
            if (valueHead == ValueHeadKind.SeatRelative) cfg.PlayerCount = 3;
            var net = Network.Create(cfg, 17);
            // 出力ヘッドの初期化は 0.1 倍で出力が小さいので、帰属の数値を見やすくするため拡大する（テストの準備）
            foreach (var p in net.Parameters)
            {
                if (p.Name.StartsWith("value.out") || p.Name.StartsWith("policy.out"))
                {
                    for (int i = 0; i < p.Value.Length; i++) p.Value.Data[i] *= 20f;
                }
            }
            return net;
        }

        private static float[] Encode(IStateEncoder<TicTacToeState> enc, string pos, out int tokens)
        {
            var buf = new float[enc.Shape.Size];
            tokens = enc.Encode(TicTacToeState.Parse(pos), 0, buf);
            return buf;
        }

        private static IStateEncoder<TicTacToeState> EncoderFor(NetworkKind kind) =>
            kind == NetworkKind.ResMlp ? new TicTacToeVectorEncoder() : kind == NetworkKind.ResNet ? (IStateEncoder<TicTacToeState>)new TicTacToeSpatialEncoder() : new TicTacToeTokenEncoder();

        [Theory]
        [InlineData(NetworkKind.ResMlp)]
        [InlineData(NetworkKind.ResNet)]
        [InlineData(NetworkKind.Transformer)]
        public void IntegratedGradientsOnNetworksAreCompleteAndReadOnly(NetworkKind kind)
        {
            var net = MakeNetwork(kind);
            var enc = EncoderFor(kind);
            var x = Encode(enc, "XO.XO.X..", out int tokens);
            int tc = kind == NetworkKind.Transformer ? tokens : -1;
            // 学習中のネットを想定して勾配バッファを一度作っておき、説明で変わらないことも確かめる
            FillGradients(net, x, kind == NetworkKind.Transformer ? tokens : 0);
            string before = Snapshot(net);
            Assert.DoesNotContain("nograd", before);

            var value = NetworkFunction.Value(net, 0, tc);
            // one-hot 符号化（Spatial・Tokens のマス）向けの基準点：各マスの 3 カテゴリを 1/3 ずつ
            float[] baseline = kind == NetworkKind.ResMlp ? Baselines.Zero(x.Length)
                : kind == NetworkKind.ResNet ? Baselines.OneHotUniform(FeatureGroups.Cells(3, 3, 3))
                : TokenBaseline(x.Length);
            var ig = IntegratedGradients.AttributeAdaptive(value, x, baseline, 1e-3f);
            output.WriteLine($"{kind} value: f(x)={ig.Output:F5}, f(x')={ig.BaselineOutput:F5}, delta={ig.Delta:F5}, sum={ig.Sum:F5}, rel.err={ig.RelativeCompletenessError:P3}");
            Assert.True(Math.Abs(ig.Delta) > 1e-3f, "test network output should vary");
            Assert.True(ig.RelativeCompletenessError < 0.01f, $"relative completeness error {ig.RelativeCompletenessError}");

            var logit = NetworkFunction.PolicyLogit(net, 2, tc);
            var igLogit = IntegratedGradients.AttributeAdaptive(logit, x, baseline, 1e-3f);
            output.WriteLine($"{kind} logit[2]: delta={igLogit.Delta:F5}, rel.err={igLogit.RelativeCompletenessError:P3}");
            Assert.True(igLogit.RelativeCompletenessError < 0.01f, $"relative completeness error {igLogit.RelativeCompletenessError}");

            // 固定の分割（中点則 128 点）でも、経路上で急な変化がない場合は誤差を返す（大きさは環境・ネットによる）
            var fixedGrid = IntegratedGradients.Attribute(value, x, baseline, 128);
            output.WriteLine($"{kind} fixed grid: rel.err={fixedGrid.RelativeCompletenessError:P3}");
            Assert.Equal(ig.Output, fixedGrid.Output);

            // NetworkFunction の値は推論と一致する
            var tape = new Tape();
            var o = net.CreateOutput();
            var xt = new Tensor(1, x.Length);
            x.AsSpan().CopyTo(xt.AsSpan());
            net.Forward(tape, xt, kind == NetworkKind.Transformer ? new[] { tokens } : null, o);
            Assert.Equal(o.Policy.Data[2], logit.Evaluate(x), 5);

            Assert.Equal(before, Snapshot(net)); // 重みも勾配バッファも変わらない
        }

        /// <summary>学習の途中のように、パラメータの勾配バッファに値を入れておく。</summary>
        private static void FillGradients(Network net, float[] x, int tokens)
        {
            var tape = new Tape(true);
            var xt = new Tensor(1, x.Length);
            x.AsSpan().CopyTo(xt.AsSpan());
            var o = net.CreateOutput();
            net.Forward(tape, xt, tokens > 0 ? new[] { tokens } : null, o);
            var seed = new float[o.Value.Length];
            for (int i = 0; i < seed.Length; i++) seed[i] = 1f;
            tape.BackwardFrom(o.Value, seed);
            var pseed = new float[o.Policy.Length];
            for (int i = 0; i < pseed.Length; i++) pseed[i] = 0.1f;
            tape.BackwardFrom(o.Policy, pseed);
        }

        [Fact]
        public void AdaptiveIntegrationHandlesLayerNormNearZeroBaseline()
        {
            // LayerNorm を含むネットで基準点 0 から積分すると、α ≈ 0 の近く（分散がほぼ 0）で出力が急に変わり、
            // 固定の分割では完全性が大きく崩れる。適応的な積分は区間ごとの完全性を確かめて細かくするので収束する。
            var net = MakeNetwork(NetworkKind.ResMlp);
            var x = Encode(new TicTacToeVectorEncoder(), "XO.XO.X..", out _);
            var f = NetworkFunction.Value(net);
            float worstFixed = 0f;
            foreach (int steps in new[] { 8, 16, 32, 64 })
            {
                var fixedGrid = IntegratedGradients.Attribute(f, x, null, steps);
                output.WriteLine($"fixed {steps}: rel.err={fixedGrid.RelativeCompletenessError:P2}");
                worstFixed = Math.Max(worstFixed, fixedGrid.RelativeCompletenessError);
            }
            var adaptive = IntegratedGradients.AttributeAdaptive(f, x, null, 1e-3f);
            output.WriteLine($"adaptive: rel.err={adaptive.RelativeCompletenessError:P4}");
            Assert.True(worstFixed > 0.01f); // 固定の分割の失敗は CompletenessError で検出できる
            Assert.True(adaptive.RelativeCompletenessError < 2e-3f);
        }

        private static float[] TokenBaseline(int size)
        {
            // マス 9 トークンは「自分・相手・空き」を 1/3 ずつ、履歴トークンは 0
            var b = new float[size];
            for (int i = 0; i < 9; i++)
            {
                for (int c = 0; c < 3; c++) b[i * 4 + c] = 1f / 3f;
            }
            return b;
        }

        [Fact]
        public void NetworkGradientMatchesFiniteDifferences()
        {
            var net = MakeNetwork(NetworkKind.ResMlp);
            var x = Encode(new TicTacToeVectorEncoder(), "XO.XO.X..", out _);
            for (int i = 0; i < x.Length; i++) x[i] += 0.1f * (i % 3 - 1); // 角を避ける（GELU は滑らか）
            foreach (var f in new[] { NetworkFunction.Value(net), NetworkFunction.PolicyLogit(net, 4) })
            {
                var g = new float[x.Length];
                f.EvaluateWithGradient(x, g);
                const float h = 1e-2f;
                for (int i = 0; i < x.Length; i++)
                {
                    var xp = (float[])x.Clone();
                    var xm = (float[])x.Clone();
                    xp[i] += h;
                    xm[i] -= h;
                    float num = (f.Evaluate(xp) - f.Evaluate(xm)) / (2 * h);
                    Assert.True(Math.Abs(num - g[i]) < 2e-3f + 0.02f * Math.Abs(num), $"feature {i}: analytic {g[i]}, numeric {num}");
                }
            }
        }

        [Fact]
        public void SeatRelativeValueTarget()
        {
            var net = MakeNetwork(NetworkKind.ResMlp, ValueHeadKind.SeatRelative);
            var x = Encode(new TicTacToeVectorEncoder(), "X...O....", out _);
            for (int seat = 0; seat < 3; seat++)
            {
                var ig = IntegratedGradients.AttributeAdaptive(NetworkFunction.Value(net, seat), x, null, 1e-3f);
                Assert.True(ig.CompletenessError < 0.01f * Math.Max(1e-2f, Math.Abs(ig.Delta)) + 1e-4f, $"seat {seat}: {ig.CompletenessError}");
            }
            Assert.Throws<ArgumentOutOfRangeException>(() => NetworkFunction.Value(net, 3));
        }

        [Fact]
        public void ShapleyExactMatchesKnownValues()
        {
            // f = 2a + b·c（基準点 0、入力 1）：a は 2、b と c は交互作用 1 を半分ずつ
            var f = ScalarFunction.From(3, x => 2 * x[0] + x[1] * x[2]);
            var r = ShapleyValues.Exact(f, new[] { 1f, 1f, 1f });
            Assert.Equal(2f, r.Attributions[0], 6);
            Assert.Equal(0.5f, r.Attributions[1], 6);
            Assert.Equal(0.5f, r.Attributions[2], 6);
            Assert.Equal(3f, r.Delta, 6);
            Assert.True(r.CompletenessError < 1e-6f);
            // 関数に影響しない特徴（ダミー）は 0
            var g = ScalarFunction.From(4, x => x[0] * x[1] + MathF.Sin(x[2]));
            var rg = ShapleyValues.Exact(g, new[] { 0.3f, 2f, 1f, 5f }, new[] { 1f, 0.5f, 0f, -1f });
            Assert.Equal(0f, rg.Attributions[3], 6);
        }

        [Theory]
        [InlineData(NetworkKind.ResMlp)]
        [InlineData(NetworkKind.ResNet)]
        [InlineData(NetworkKind.Transformer)]
        public void ShapleyEfficiencyHoldsExactlyOnNetworks(NetworkKind kind)
        {
            var net = MakeNetwork(kind);
            var enc = EncoderFor(kind);
            var x = Encode(enc, "XO.XO.X..", out int tokens);
            int tc = kind == NetworkKind.Transformer ? tokens : -1;
            string before = Snapshot(net);
            // マス 9 個（＋履歴トークン）をグループに：Vector は (自分, 相手) の 2 特徴、Spatial はマスの 3 チャンネル、Tokens はトークン
            FeatureGroups groups;
            if (kind == NetworkKind.ResMlp)
            {
                var map = new int[18];
                for (int i = 0; i < 9; i++) map[i] = map[9 + i] = i;
                groups = new FeatureGroups(map, TicTacToeJa);
            }
            else if (kind == NetworkKind.ResNet) groups = FeatureGroups.Cells(3, 3, 3, TicTacToeJa);
            else groups = FeatureGroups.Tokens(11, 4, TicTacToeJa.Concat(new[] { "履歴1", "履歴2" }).ToArray());
            var f = NetworkFunction.Value(net, 0, tc);
            var baseline = kind == NetworkKind.ResNet ? Baselines.OneHotCategory(groups, 2) : Baselines.Zero(x.Length); // 空き盤面
            if (kind == NetworkKind.Transformer)
            {
                for (int i = 0; i < 9; i++) baseline[i * 4 + 2] = 1f; // マスは「空き」
            }
            var exact = ShapleyValues.Exact(f, x, baseline, groups);
            output.WriteLine($"{kind}: delta={exact.Delta:F6}, sum={exact.Sum:F6}, err={exact.CompletenessError:E2}");
            foreach (int i in exact.TopIndices(3)) output.WriteLine($"  {exact.NameOf(i)}: {exact.Attributions[i]:+0.0000;-0.0000}");
            Assert.True(exact.CompletenessError < 1e-5f + 1e-5f * Math.Abs(exact.Delta), $"efficiency error {exact.CompletenessError}");
            Assert.Equal(f.Evaluate(x), exact.Output, 5);
            Assert.Equal(f.Evaluate(baseline), exact.BaselineOutput, 5);
            // 入力と基準点が同じグループの寄与は 0（Null player）
            for (int g = 0; g < groups.Count; g++)
            {
                if (groups.Members[g].All(i => x[i] == baseline[i])) Assert.Equal(0f, exact.Attributions[g], 6);
            }

            // サンプリング近似：効率性は各順列で成り立ち、値は厳密解に近い
            var approx = ShapleyValues.Sample(f, x, baseline, groups, 200, new Xoshiro256(3));
            Assert.True(approx.CompletenessError < 1e-5f + 1e-5f * Math.Abs(approx.Delta));
            float maxErr = 0f, scale = exact.Attributions.Max(Math.Abs);
            for (int g = 0; g < groups.Count; g++)
            {
                maxErr = Math.Max(maxErr, Math.Abs(approx.Attributions[g] - exact.Attributions[g]));
                Assert.True(Math.Abs(approx.Attributions[g] - exact.Attributions[g]) <= 5 * approx.StandardErrors[g] + 1e-4f + 0.05f * scale,
                    $"group {g}: approx {approx.Attributions[g]} ± {approx.StandardErrors[g]}, exact {exact.Attributions[g]}");
            }
            output.WriteLine($"  sampled max error {maxErr:E2} (scale {scale:E2})");
            Assert.Equal(before, Snapshot(net));
        }

        [Fact]
        public void ShapleyWorksOnHeuristicEvaluator()
        {
            // ネットでない評価関数（コマンドバトルの評価器）を、ユニット 6 体の HP をグループにして説明する
            var s = LastStandBattle(60);
            var names = new[] { "味方1", "味方2", "味方3", "相手1", "相手2", "相手3" };
            var f = ScalarFunction.From(6, hp =>
            {
                var c = s.Copy();
                for (int u = 0; u < 6; u++) c.Hp[u] = (int)MathF.Round(hp[u]);
                var ctx = new EvaluationContext<int>(2);
                new GameMind.Samples.CommandBattle.BattleEvaluator().Evaluate(c, ctx, null);
                return ctx.Values[0];
            });
            var x = Enumerable.Range(0, 6).Select(u => (float)s.Hp[u]).ToArray();
            var full = Enumerable.Range(0, 6).Select(u => (float)s.SpeciesOf(u).Hp).ToArray(); // 全員満タンを基準に
            var r = ShapleyValues.Exact(f, x, full, new FeatureGroups(new[] { 0, 1, 2, 3, 4, 5 }, names));
            foreach (int i in r.TopIndices(6)) output.WriteLine($"{r.NameOf(i)}: {r.Attributions[i]:+0.000;-0.000}");
            Assert.True(r.CompletenessError < 1e-5f);
            Assert.True(r.Attributions[0] < 0f);   // 味方の HP が減っている分は不利に
            Assert.True(r.Attributions[4] > 0f);   // 相手の控えが倒れている分は有利に
        }

        [Fact]
        public void AttributionGroupingAndBaselineHelpers()
        {
            var groups = FeatureGroups.Contiguous(new[] { 2, 3 }, new[] { "a", "b" });
            Assert.Equal(new[] { 0, 0, 1, 1, 1 }, groups.GroupOf);
            Assert.Equal(new[] { 0.5f, 0.5f, 1f / 3, 1f / 3, 1f / 3 }, Baselines.OneHotUniform(groups));
            Assert.Equal(new[] { 0f, 1f, 0f, 1f, 0f }, Baselines.OneHotCategory(groups, 1));
            Assert.Equal(new[] { 1f, 2f }, Baselines.Mean(new[] { new[] { 0f, 1f }, new[] { 2f, 3f } }));

            float[] w = { 1f, 2f, 3f, 4f, 5f };
            var f = ScalarFunction.From(5, x => Dot(w, x), (x, g) => { Array.Copy(w, g, 5); return Dot(w, x); });
            var ig = IntegratedGradients.Attribute(f, new[] { 1f, 1f, 1f, 1f, 1f }, null, 8);
            var grouped = ig.GroupBy(groups);
            Assert.Equal(3f, grouped.Attributions[0], 5);
            Assert.Equal(12f, grouped.Attributions[1], 5);
            Assert.Equal("b", grouped.NameOf(1));
            Assert.Equal(new[] { 1, 0 }, grouped.TopIndices(5));

            // 複数の基準点の平均（完全性は基準点の出力の平均に対して）
            var avg = IntegratedGradients.AttributeAveraged(f, new[] { 1f, 1f, 1f, 1f, 1f }, new[] { new float[5], Baselines.Constant(5, 0.5f) }, 8);
            Assert.True(avg.CompletenessError < 1e-4f);
            Assert.Equal((0f + 7.5f) / 2f, avg.BaselineOutput, 4);
        }

        [Fact]
        public void AttentionRolloutIsADistributionAndReadOnly()
        {
            var net = MakeNetwork(NetworkKind.Transformer);
            var enc = new TicTacToeTokenEncoder();
            string before = Snapshot(net);
            foreach (var pos in new[] { ".........", "XO.XO.X.." })
            {
                var x = Encode(enc, pos, out int tokens);
                var r = AttentionRollout.Compute(net, x, tokens);
                Assert.Equal(tokens, r.TokenImportance.Length);
                Assert.Equal(2, r.Layers.Length); // ブロック 2 つ
                Assert.Equal(1f, r.TokenImportance.Sum() + r.ClsSelf, 4);
                Assert.All(r.TokenImportance, v => Assert.InRange(v, 0f, 1f));
                int len = tokens + 1;
                for (int i = 0; i < len; i++)
                {
                    float row = 0f;
                    for (int j = 0; j < len; j++) row += r.Rollout[i, j];
                    Assert.Equal(1f, row, 4);
                }
                var rank = r.Ranking();
                Assert.True(r.TokenImportance[rank[0]] >= r.TokenImportance[rank[rank.Length - 1]]);
                output.WriteLine(pos + ": " + string.Join(", ", r.TokenImportance.Select(v => v.ToString("F3"))) + $" (CLS {r.ClsSelf:F3})");

                // 残差の重みが 1 なら注意は流れず、CLS は自分自身だけを見る
                var identity = AttentionRollout.Compute(net, x, tokens, residualWeight: 1f);
                Assert.Equal(1f, identity.ClsSelf, 5);
                var max = AttentionRollout.Compute(net, x, tokens, fusion: HeadFusion.Max);
                Assert.Equal(1f, max.TokenImportance.Sum() + max.ClsSelf, 4);
            }
            Assert.Equal(before, Snapshot(net));
            Assert.Throws<ArgumentException>(() => AttentionRollout.Compute(MakeNetwork(NetworkKind.ResMlp), new float[18]));
        }

        [Fact]
        public void AttentionCaptureDoesNotChangeOutputs()
        {
            var net = MakeNetwork(NetworkKind.Transformer);
            var x = Encode(new TicTacToeTokenEncoder(), "XO.XO.X..", out int tokens);
            var xt = new Tensor(1, x.Length);
            x.AsSpan().CopyTo(xt.AsSpan());
            var plain = new Tape();
            var o1 = net.CreateOutput();
            net.Forward(plain, xt, new[] { tokens }, o1);
            var captured = new System.Collections.Generic.List<Tensor>();
            var cap = new Tape { AttentionCapture = captured };
            var o2 = net.CreateOutput();
            net.Forward(cap, xt, new[] { tokens }, o2);
            Assert.Equal(o1.Policy.AsSpan().ToArray(), o2.Policy.AsSpan().ToArray());
            Assert.Equal(o1.Value.AsSpan().ToArray(), o2.Value.AsSpan().ToArray());
            Assert.Equal(2, captured.Count);
            Assert.Equal(4, captured[0].Rank); // [N, heads, T, T]
        }
    }
}
