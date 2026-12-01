using System;
using System.Collections.Generic;

namespace GameMind.Explainability
{
    /// <summary>説明の対象になるスカラー関数 f(x)（ネットの価値、ロジット、任意の評価関数など）。Shapley 値はこれだけで計算できる。</summary>
    public interface IScalarFunction
    {
        /// <summary>入力の要素数。</summary>
        int InputSize { get; }

        /// <summary>f(input) を返す。input を変更してはいけない。</summary>
        float Evaluate(ReadOnlySpan<float> input);
    }

    /// <summary>勾配も返せるスカラー関数。Integrated Gradients に使う。</summary>
    public interface IDifferentiableFunction : IScalarFunction
    {
        /// <summary>f(input) を返し、∂f/∂input を gradient（長さ <see cref="IScalarFunction.InputSize"/>）に書き込む。</summary>
        float EvaluateWithGradient(ReadOnlySpan<float> input, Span<float> gradient);
    }

    /// <summary>関数から <see cref="IScalarFunction"/> を作る補助。</summary>
    public static class ScalarFunction
    {
        /// <summary>配列を受け取る関数から作る（関数は渡された配列を変更してはいけない）。</summary>
        public static IScalarFunction From(int inputSize, Func<float[], float> f) => new FuncScalar(inputSize, f, null);

        /// <summary>値と勾配の関数から作る。gradient は (入力, 勾配の書き込み先) → 値。</summary>
        public static IDifferentiableFunction From(int inputSize, Func<float[], float> f, Func<float[], float[], float> gradient) =>
            new FuncScalar(inputSize, f, gradient ?? throw new ArgumentNullException(nameof(gradient)));

        private sealed class FuncScalar : IDifferentiableFunction
        {
            private readonly Func<float[], float> f;
            private readonly Func<float[], float[], float> g;
            private readonly float[] x, grad;

            public FuncScalar(int inputSize, Func<float[], float> f, Func<float[], float[], float> g)
            {
                if (inputSize < 1) throw new ArgumentOutOfRangeException(nameof(inputSize));
                this.f = f ?? throw new ArgumentNullException(nameof(f));
                this.g = g;
                InputSize = inputSize;
                x = new float[inputSize];
                grad = new float[inputSize];
            }

            public int InputSize { get; }

            public float Evaluate(ReadOnlySpan<float> input)
            {
                input.CopyTo(x);
                return f(x);
            }

            public float EvaluateWithGradient(ReadOnlySpan<float> input, Span<float> gradient)
            {
                if (g == null) throw new NotSupportedException("This function has no gradient.");
                input.CopyTo(x);
                Array.Clear(grad, 0, grad.Length);
                float v = g(x, grad);
                grad.AsSpan().CopyTo(gradient);
                return v;
            }
        }
    }

    /// <summary>
    /// 特徴のグループ化（例：盤面の 1 マス = チャンネル数個の特徴、ユニット 1 体 = トークン 1 個）。
    /// Shapley 値はグループを 1 人のプレイヤーとして扱い、IG の帰属はグループごとに合計できる。
    /// </summary>
    public sealed class FeatureGroups
    {
        /// <param name="groupOf">特徴ごとのグループ番号（0〜groupCount−1）。</param>
        /// <param name="names">グループの名前（null 可）。</param>
        public FeatureGroups(int[] groupOf, string[] names = null)
        {
            if (groupOf == null) throw new ArgumentNullException(nameof(groupOf));
            int count = 0;
            for (int i = 0; i < groupOf.Length; i++)
            {
                if (groupOf[i] < 0) throw new ArgumentException("group index must be non-negative", nameof(groupOf));
                count = Math.Max(count, groupOf[i] + 1);
            }
            if (names != null && names.Length != count) throw new ArgumentException("names length must equal the group count " + count, nameof(names));
            GroupOf = (int[])groupOf.Clone();
            Count = count;
            Names = names;
            var members = new List<int>[count];
            for (int g = 0; g < count; g++) members[g] = new List<int>();
            for (int i = 0; i < groupOf.Length; i++) members[groupOf[i]].Add(i);
            Members = new int[count][];
            for (int g = 0; g < count; g++) Members[g] = members[g].ToArray();
        }

        /// <summary>特徴ごとのグループ番号。</summary>
        public int[] GroupOf { get; }

        /// <summary>グループの数。</summary>
        public int Count { get; }

        /// <summary>グループの名前（null 可）。</summary>
        public string[] Names { get; }

        /// <summary>グループごとの特徴の番号。</summary>
        public int[][] Members { get; }

        /// <summary>特徴の数。</summary>
        public int FeatureCount => GroupOf.Length;

        /// <summary>特徴 1 つずつを 1 グループにする。</summary>
        public static FeatureGroups Individual(int featureCount, string[] names = null)
        {
            var g = new int[featureCount];
            for (int i = 0; i < g.Length; i++) g[i] = i;
            return new FeatureGroups(g, names);
        }

        /// <summary>連続した大きさ sizes[k] の区間を 1 グループずつにする。</summary>
        public static FeatureGroups Contiguous(int[] sizes, string[] names = null)
        {
            if (sizes == null) throw new ArgumentNullException(nameof(sizes));
            int total = 0;
            for (int k = 0; k < sizes.Length; k++) total += sizes[k];
            var g = new int[total];
            int p = 0;
            for (int k = 0; k < sizes.Length; k++)
            {
                for (int j = 0; j < sizes[k]; j++) g[p++] = k;
            }
            return new FeatureGroups(g, names);
        }

        /// <summary>トークン入力 [tokens, tokenDim] のトークン 1 個ずつを 1 グループにする。</summary>
        public static FeatureGroups Tokens(int tokens, int tokenDim, string[] names = null)
        {
            var sizes = new int[tokens];
            for (int i = 0; i < tokens; i++) sizes[i] = tokenDim;
            return Contiguous(sizes, names);
        }

        /// <summary>空間入力 [H, W, C]（NHWC）のマス 1 つ（C 個のチャンネル）ずつを 1 グループにする。</summary>
        public static FeatureGroups Cells(int height, int width, int channels, string[] names = null) => Tokens(height * width, channels, names);
    }

    /// <summary>特徴の帰属（IG・Shapley）の結果。</summary>
    public sealed class AttributionResult
    {
        internal AttributionResult(float[] attributions, float output, float baselineOutput, string[] names, float[] standardErrors)
        {
            Attributions = attributions;
            Output = output;
            BaselineOutput = baselineOutput;
            Names = names;
            StandardErrors = standardErrors;
            double sum = 0.0;
            for (int i = 0; i < attributions.Length; i++) sum += attributions[i];
            Sum = (float)sum;
        }

        /// <summary>特徴（またはグループ）ごとの寄与。</summary>
        public float[] Attributions { get; }

        /// <summary>入力での出力 f(x)。</summary>
        public float Output { get; }

        /// <summary>基準点での出力 f(x′)。</summary>
        public float BaselineOutput { get; }

        /// <summary>出力差 f(x) − f(x′)。</summary>
        public float Delta => Output - BaselineOutput;

        /// <summary>寄与の合計。</summary>
        public float Sum { get; }

        /// <summary>
        /// 完全性（効率性）の誤差 |Σ寄与 − (f(x) − f(x′))|。IG では積分の離散化誤差、Shapley では丸め誤差だけになる。
        /// </summary>
        public float CompletenessError => Math.Abs(Sum - Delta);

        /// <summary>完全性の相対誤差（出力差の絶対値で割る。出力差が非常に小さいときは絶対誤差）。</summary>
        public float RelativeCompletenessError => CompletenessError / Math.Max(Math.Abs(Delta), 1e-6f);

        /// <summary>グループの名前（null 可）。</summary>
        public string[] Names { get; }

        /// <summary>サンプリング近似の標準誤差（厳密計算・IG では null）。</summary>
        public float[] StandardErrors { get; }

        /// <summary>特徴ごとの寄与をグループごとに合計した結果を返す（出力と完全性はそのまま）。</summary>
        public AttributionResult GroupBy(FeatureGroups groups)
        {
            if (groups == null) throw new ArgumentNullException(nameof(groups));
            if (groups.FeatureCount != Attributions.Length) throw new ArgumentException("group map size " + groups.FeatureCount + " != attributions " + Attributions.Length);
            var sums = new double[groups.Count];
            for (int i = 0; i < Attributions.Length; i++) sums[groups.GroupOf[i]] += Attributions[i];
            var a = new float[groups.Count];
            for (int g = 0; g < a.Length; g++) a[g] = (float)sums[g];
            return new AttributionResult(a, Output, BaselineOutput, groups.Names, null);
        }

        /// <summary>寄与の絶対値が大きい順に、上位 count 個の番号を返す。</summary>
        public int[] TopIndices(int count)
        {
            var order = new int[Attributions.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            var a = Attributions;
            Array.Sort(order, (x, y) =>
            {
                int c = Math.Abs(a[y]).CompareTo(Math.Abs(a[x]));
                return c != 0 ? c : x.CompareTo(y);
            });
            if (count < order.Length) Array.Resize(ref order, Math.Max(0, count));
            return order;
        }

        /// <summary>番号 i の名前（なければ番号）。</summary>
        public string NameOf(int i) => Names != null && i < Names.Length ? Names[i] : "#" + i;
    }

    /// <summary>基準点（ベースライン）の作成補助。</summary>
    public static class Baselines
    {
        /// <summary>すべて 0 の基準点。</summary>
        public static float[] Zero(int size) => new float[size];

        /// <summary>すべて value の基準点。</summary>
        public static float[] Constant(int size, float value)
        {
            var b = new float[size];
            for (int i = 0; i < size; i++) b[i] = value;
            return b;
        }

        /// <summary>参照用の入力（典型的な局面の符号化）の平均。</summary>
        public static float[] Mean(IReadOnlyList<float[]> samples)
        {
            if (samples == null || samples.Count == 0) throw new ArgumentException("at least one sample is required", nameof(samples));
            int n = samples[0].Length;
            var sum = new double[n];
            for (int s = 0; s < samples.Count; s++)
            {
                if (samples[s].Length != n) throw new ArgumentException("samples have different lengths", nameof(samples));
                for (int i = 0; i < n; i++) sum[i] += samples[s][i];
            }
            var b = new float[n];
            for (int i = 0; i < n; i++) b[i] = (float)(sum[i] / samples.Count);
            return b;
        }

        /// <summary>
        /// one-hot 符号化の基準点：各グループ（例：1 マスの「空・黒・白」）の要素を 1/グループの大きさ にする（どのカテゴリにも偏らない点）。
        /// グループに入っていない特徴はない前提（<see cref="FeatureGroups"/> は全特徴を覆う）。
        /// </summary>
        public static float[] OneHotUniform(FeatureGroups groups)
        {
            if (groups == null) throw new ArgumentNullException(nameof(groups));
            var b = new float[groups.FeatureCount];
            for (int g = 0; g < groups.Count; g++)
            {
                var m = groups.Members[g];
                if (m.Length == 0) continue;
                float v = 1f / m.Length;
                for (int k = 0; k < m.Length; k++) b[m[k]] = v;
            }
            return b;
        }

        /// <summary>
        /// one-hot 符号化の基準点：各グループの offset 番目のカテゴリ（例：「空きマス」）を 1、それ以外を 0 にする。
        /// 「何もない盤面」を基準にするときに使う。
        /// </summary>
        public static float[] OneHotCategory(FeatureGroups groups, int offset)
        {
            if (groups == null) throw new ArgumentNullException(nameof(groups));
            var b = new float[groups.FeatureCount];
            for (int g = 0; g < groups.Count; g++)
            {
                var m = groups.Members[g];
                if (offset < 0 || offset >= m.Length) throw new ArgumentOutOfRangeException(nameof(offset), "group " + g + " has " + m.Length + " features");
                b[m[offset]] = 1f;
            }
            return b;
        }
    }
}
