using System;
using System.Globalization;
using GameMind.Explainability;
using GameMind.Neural;
using GameMind.Training;

namespace GameMind.Cli
{
    /// <summary>
    /// <c>gamemind explain --attribution ig|shapley</c>：学習済みモデルの価値の出力に対する入力の寄与を、エンコーダの形から自動で作ったグループ
    /// （Spatial はマス、Tokens はトークン、Vector は特徴）ごとに出す。モデルのランダム化による健全性チェックの結果も添える。
    /// </summary>
    internal static class ExplainAttribution
    {
        public static void Print<TState, TAction>(GameDefinition<TState, TAction> game, Network network, TState state, int player,
            string method, string baselineKind, ulong seed, bool english, int top = 8)
        {
            var shape = game.Encoder.Shape;
            var x = new float[shape.Size];
            int tokens = game.Encoder.Encode(state, player, x);
            var groups = GroupsFor(shape, tokens, english);
            float[] baseline;
            switch (baselineKind)
            {
                case "zero": baseline = Baselines.Zero(x.Length); break;
                case "uniform":
                    if (shape.Kind == EncoderShapeKind.Vector) throw new CliException("--baseline uniform needs a spatial or token encoder");
                    baseline = Baselines.OneHotUniform(groups);
                    break;
                default: throw new CliException("--baseline must be zero or uniform");
            }
            var f = NetworkFunction.Value(network, 0, shape.Kind == EncoderShapeKind.Tokens ? tokens : -1);
            AttributionResult r;
            switch (method)
            {
                case "ig":
                    r = IntegratedGradients.AttributeAdaptive(f, x, baseline, 1e-3f).GroupBy(groups);
                    break;
                case "shapley":
                    r = groups.Count <= 12 ? ShapleyValues.Exact(f, x, baseline, groups) : ShapleyValues.Sample(f, x, baseline, groups, 200, new Xoshiro256(seed));
                    break;
                default: throw new CliException("--attribution must be ig or shapley");
            }

            Console.WriteLine();
            Console.WriteLine(english
                ? $"Attribution ({method}, baseline {baselineKind}) to the value output: {r.BaselineOutput:F3} -> {r.Output:F3} (completeness error {r.CompletenessError:E1})"
                : $"寄与（{method}、基準点 {baselineKind}）：価値の出力 {r.BaselineOutput:F3} → {r.Output:F3}（完全性の誤差 {r.CompletenessError:E1}）");
            foreach (int i in r.TopIndices(Math.Min(top, r.Attributions.Length)))
            {
                if (r.Attributions[i] == 0f) continue;
                Console.WriteLine($"  {r.NameOf(i),-12} {r.Attributions[i]:+0.0000;-0.0000}");
            }

            // 健全性チェック：重みをランダムにしても寄与の順位が変わらなければ、その寄与は入力の形を映しているだけ
            var check = AttributionChecks.ModelRandomization(network, n =>
            {
                var fn = NetworkFunction.Value(n, 0, shape.Kind == EncoderShapeKind.Tokens ? tokens : -1);
                return method == "ig"
                    ? IntegratedGradients.Attribute(fn, x, baseline).GroupBy(groups).Attributions
                    : ShapleyValues.Sample(fn, x, baseline, groups, 50, new Xoshiro256(seed)).Attributions;
            }, new Xoshiro256(seed ^ 0xA11CE));
            string corr = check.FinalCorrelation.ToString("F2", CultureInfo.InvariantCulture);
            Console.WriteLine(english
                ? (check.Passed ? $"Sanity check (model randomization): passed (rank correlation {corr})."
                    : $"Sanity check (model randomization): FAILED (rank correlation {corr}). The ranking barely depends on the model; try --baseline uniform.")
                : (check.Passed ? $"健全性チェック（モデルのランダム化）：合格（順位相関 {corr}）。"
                    : $"健全性チェック（モデルのランダム化）：不合格（順位相関 {corr}）。寄与の順位がモデルにほとんど依存していません。--baseline uniform を試してください。"));

            // 削除テスト：寄与の大きい順に基準点へ置き換えると、ランダムな順より早く価値が下がるか
            var del = AttributionChecks.Deletion(f, x, baseline, r.Attributions, groups, new Xoshiro256(seed ^ 0xDE1E7E), 16);
            string area = del.Area.ToString("F3", CultureInfo.InvariantCulture), rand = del.RandomArea.ToString("F3", CultureInfo.InvariantCulture);
            Console.WriteLine(english
                ? (del.BeatsRandom ? $"Deletion test: passed (area {area} vs random order {rand}; smaller means the top inputs matter more)."
                    : $"Deletion test: not better than a random order (area {area} vs {rand}).")
                : (del.BeatsRandom ? $"削除テスト：合格（曲線の面積 {area}、ランダムな順 {rand}。小さいほど上位の入力が効いている）。"
                    : $"削除テスト：ランダムな順より良くない（曲線の面積 {area}、ランダムな順 {rand}）。"));
        }

        private static FeatureGroups GroupsFor(EncoderShape shape, int tokens, bool english)
        {
            switch (shape.Kind)
            {
                case EncoderShapeKind.Spatial:
                {
                    var names = new string[shape.Height * shape.Width];
                    for (int y = 0; y < shape.Height; y++)
                        for (int xx = 0; xx < shape.Width; xx++) names[y * shape.Width + xx] = $"({y + 1},{xx + 1})";
                    return FeatureGroups.Cells(shape.Height, shape.Width, shape.Channels, names);
                }
                case EncoderShapeKind.Tokens:
                {
                    var names = new string[shape.MaxTokens];
                    int grid = shape.Height * shape.Width;
                    for (int i = 0; i < names.Length; i++)
                        names[i] = i < grid ? $"({i / shape.Width + 1},{i % shape.Width + 1})" : (english ? "token " : "トークン") + i;
                    return FeatureGroups.Tokens(shape.MaxTokens, shape.TokenDim, names);
                }
                default:
                {
                    var names = new string[shape.Size];
                    for (int i = 0; i < names.Length; i++) names[i] = (english ? "feature " : "特徴") + i;
                    return FeatureGroups.Individual(shape.Size, names);
                }
            }
        }
    }
}
