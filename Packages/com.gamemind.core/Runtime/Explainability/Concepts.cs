using System;
using System.Collections.Generic;
using GameMind.Neural;

namespace GameMind.Explainability
{
    /// <summary>
    /// ゲームの概念（「相手が瀕死」「四がある」「相性で有利」など）。局面とプレイヤーから、その概念が成り立つか（0/1）を返す関数として、ゲーム側が定義する。
    /// </summary>
    public interface IConcept<TState>
    {
        /// <summary>概念の名前（説明文にそのまま入る）。</summary>
        string Name { get; }

        /// <summary>player から見て、state でこの概念が成り立つか。</summary>
        bool Holds(TState state, int player);
    }

    /// <summary><see cref="IConcept{TState}"/> の作成補助。</summary>
    public static class Concept
    {
        /// <summary>関数から作る。</summary>
        public static IConcept<TState> From<TState>(string name, Func<TState, int, bool> holds) => new FuncConcept<TState>(name, holds);

        private sealed class FuncConcept<TState> : IConcept<TState>
        {
            private readonly Func<TState, int, bool> holds;

            public FuncConcept(string name, Func<TState, int, bool> holds)
            {
                Name = name ?? throw new ArgumentNullException(nameof(name));
                this.holds = holds ?? throw new ArgumentNullException(nameof(holds));
            }

            public string Name { get; }

            public bool Holds(TState state, int player) => holds(state, player);
        }
    }

    /// <summary>プローブを学習する局面 1 つ（局面と、どのプレイヤーから見るか）。</summary>
    public readonly struct ProbeSample<TState>
    {
        public ProbeSample(TState state, int player)
        {
            State = state;
            Player = player;
        }

        /// <summary>局面。</summary>
        public TState State { get; }

        /// <summary>視点プレイヤー。</summary>
        public int Player { get; }
    }

    /// <summary>
    /// 学習済みの概念プローブ：ネットの胴体の特徴から、概念が成り立つかを当てる線形分類器（ロジスティック回帰）。
    /// 精度が高ければ「ネットはその概念を（線形に読み取れる形で）内部に持っている」とみなせる。相関であって、ネットがその概念を判断に使っている証拠ではない。
    /// </summary>
    public sealed class ConceptProbe<TState>
    {
        private readonly float[] mean, scale, weights;
        private readonly float bias;

        internal ConceptProbe(IConcept<TState> concept, float[] mean, float[] scale, float[] weights, float bias)
        {
            Concept = concept;
            this.mean = mean;
            this.scale = scale;
            this.weights = weights;
            this.bias = bias;
        }

        /// <summary>概念。</summary>
        public IConcept<TState> Concept { get; }

        /// <summary>検証用の局面での正解率。</summary>
        public float Accuracy { get; internal set; }

        /// <summary>多数派の答えを常に返したときの正解率（偶然の水準）。</summary>
        public float MajorityAccuracy { get; internal set; }

        /// <summary>
        /// 対照：同じ構成で重みをランダムにしたネットの特徴で学習したプローブの正解率。入力そのものから読み取れる概念は、学習していないネットでも当たる。
        /// <see cref="ConceptProbes.Train{TState}"/> で control を true にしたときだけ（それ以外は NaN）。
        /// </summary>
        public float ControlAccuracy { get; internal set; } = float.NaN;

        /// <summary>選択性：<see cref="Accuracy"/> − <see cref="ControlAccuracy"/>（対照がなければ NaN）。大きいほど学習で身についた概念。</summary>
        public float Selectivity => float.IsNaN(ControlAccuracy) ? float.NaN : Accuracy - ControlAccuracy;

        /// <summary>学習に使った局面のうち、概念が成り立った割合。</summary>
        public float PositiveRate { get; internal set; }

        /// <summary>
        /// ネットがこの概念を持っているとみなせるか：正解率が偶然の水準より margin 以上高く、対照があれば対照より margin 以上高い。
        /// </summary>
        public bool IsLearned(float margin = 0.05f) =>
            Accuracy >= MajorityAccuracy + margin && (float.IsNaN(ControlAccuracy) || Accuracy >= ControlAccuracy + margin);

        /// <summary>特徴空間での概念の向き（標準化を戻した重み。長さは特徴の次元）。</summary>
        public float[] Direction()
        {
            var d = new float[weights.Length];
            for (int i = 0; i < d.Length; i++) d[i] = weights[i] / scale[i];
            return d;
        }

        /// <summary>特徴 features から、概念が成り立つ確率を返す。</summary>
        public float Probability(ReadOnlySpan<float> features)
        {
            if (features.Length != weights.Length) throw new ArgumentException("feature size mismatch.", nameof(features));
            double z = bias;
            for (int i = 0; i < weights.Length; i++) z += weights[i] * (features[i] - mean[i]) / scale[i];
            return (float)(1.0 / (1.0 + Math.Exp(-z)));
        }

        public override string ToString() =>
            $"{Concept.Name}: accuracy {Accuracy:P1} (majority {MajorityAccuracy:P1}" + (float.IsNaN(ControlAccuracy) ? "" : $", control {ControlAccuracy:P1}") + ")";
    }

    /// <summary>ある局面で、概念がどれだけ効いているか。</summary>
    public readonly struct ConceptInsight
    {
        public ConceptInsight(string name, float probability, bool holds, float sensitivity)
        {
            Name = name;
            Probability = probability;
            Holds = holds;
            Sensitivity = sensitivity;
        }

        /// <summary>概念の名前。</summary>
        public string Name { get; }

        /// <summary>プローブが読み取った、概念が成り立つ確率（ネットの「見立て」）。</summary>
        public float Probability { get; }

        /// <summary>実際に概念が成り立つか（ゲームの定義による正解）。</summary>
        public bool Holds { get; }

        /// <summary>
        /// 概念の向きの感度：特徴を概念の向き（単位ベクトル）に動かしたときの価値の変化率。価値はロジットで測る
        /// （WDL なら勝ちと負けのロジットの差、席相対なら tanh の前の値）。確率は勝ち負けがはっきりすると飽和して変化が見えないため。
        /// 正なら「この概念が強まると、ネットはこのプレイヤーに有利と見る」。
        /// </summary>
        public float Sensitivity { get; }

        public override string ToString() => $"{Name}: p={Probability:P0}{(Holds ? " (holds)" : "")}, sensitivity={Sensitivity:+0.0000;-0.0000}";
    }

    /// <summary>
    /// 概念による説明（概念プローブ）。自己対戦などで集めた局面でネットの胴体の特徴を集め、概念ごとに線形のプローブを学習する。
    /// 学習したプローブで、ある局面で「ネットが見立てている概念」と「価値に効いている向き」を出す（TCAV と同じ考え方を、勾配の代わりに差分で）。
    /// <para>相関であって因果ではない。対照（ランダムなネット）との差（選択性）も見ること。</para>
    /// </summary>
    public static class ConceptProbes
    {
        /// <summary>
        /// 概念ごとにプローブを学習する。局面の 1/5 を検証用に取り分けて正解率を測る（決定的：5 件ごとに 1 件）。
        /// </summary>
        /// <param name="network">調べるネット（変更しない）。</param>
        /// <param name="encoder">局面のエンコーダ（ネットの入力と同じもの）。</param>
        /// <param name="samples">局面（概念が成り立つものと成り立たないものの両方を含めること）。</param>
        /// <param name="concepts">概念。</param>
        /// <param name="control">重みをランダムにしたネットでも学習して、対照の正解率を出すか。</param>
        /// <param name="seed">対照のネットの乱数。</param>
        public static IReadOnlyList<ConceptProbe<TState>> Train<TState>(Network network, IStateEncoder<TState> encoder,
            IReadOnlyList<ProbeSample<TState>> samples, IReadOnlyList<IConcept<TState>> concepts, bool control = true, ulong seed = 1)
        {
            if (network == null) throw new ArgumentNullException(nameof(network));
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            if (samples == null || samples.Count < 10) throw new ArgumentException("at least 10 samples are required.", nameof(samples));
            if (concepts == null) throw new ArgumentNullException(nameof(concepts));
            var feats = Features(network, encoder, samples);
            float[][] controlFeats = null;
            if (control)
            {
                var random = Network.Create(network.Config, seed);
                var rng = new Xoshiro256(seed);
                foreach (var p in random.Parameters)
                {
                    // 作りたてのネットは出力ヘッドが 0 なので、胴体も含めてすべての重みに乱数を入れる
                    if (p.Kind == ParameterKind.Norm) continue;
                    for (int i = 0; i < p.Value.Length; i++) p.Value.Data[i] = rng.NextGaussian() * 0.5f / (float)Math.Sqrt(Math.Max(1, p.Rows));
                }
                controlFeats = Features(random, encoder, samples);
            }
            var list = new List<ConceptProbe<TState>>(concepts.Count);
            foreach (var c in concepts)
            {
                var labels = new bool[samples.Count];
                int pos = 0;
                for (int i = 0; i < labels.Length; i++)
                {
                    labels[i] = c.Holds(samples[i].State, samples[i].Player);
                    if (labels[i]) pos++;
                }
                var probe = Fit(c, feats, labels, out float acc, out float majority);
                probe.Accuracy = acc;
                probe.MajorityAccuracy = majority;
                probe.PositiveRate = (float)pos / labels.Length;
                if (controlFeats != null)
                {
                    Fit(c, controlFeats, labels, out float controlAcc, out _);
                    probe.ControlAccuracy = controlAcc;
                }
                list.Add(probe);
            }
            return list;
        }

        /// <summary>局面ごとの胴体の特徴を集める。</summary>
        public static float[][] Features<TState>(Network network, IStateEncoder<TState> encoder, IReadOnlyList<ProbeSample<TState>> samples)
        {
            var tape = new Tape(false);
            var input = new Tensor(1, network.InputSize);
            var output = network.CreateOutput();
            var tokens = new int[1];
            bool isTokens = network.Config.Input.Kind == EncoderShapeKind.Tokens;
            var result = new float[samples.Count][];
            for (int i = 0; i < samples.Count; i++)
            {
                var span = input.AsSpan();
                span.Clear();
                tokens[0] = encoder.Encode(samples[i].State, samples[i].Player, span);
                tape.Reset();
                network.Forward(tape, input, isTokens ? tokens : null, output);
                result[i] = output.Features.AsSpan().ToArray();
            }
            return result;
        }

        // 標準化した特徴でロジスティック回帰（L2 正則化、全バッチの勾配降下）。5 件ごとに 1 件を検証に使う
        private static ConceptProbe<TState> Fit<TState>(IConcept<TState> concept, float[][] x, bool[] y, out float accuracy, out float majority)
        {
            int n = x.Length, d = x[0].Length;
            var mean = new float[d];
            var scale = new float[d];
            int trainCount = 0;
            for (int i = 0; i < n; i++)
            {
                if (i % 5 == 4) continue;
                trainCount++;
                for (int k = 0; k < d; k++) mean[k] += x[i][k];
            }
            for (int k = 0; k < d; k++) mean[k] /= trainCount;
            for (int i = 0; i < n; i++)
            {
                if (i % 5 == 4) continue;
                for (int k = 0; k < d; k++)
                {
                    float t = x[i][k] - mean[k];
                    scale[k] += t * t;
                }
            }
            for (int k = 0; k < d; k++) scale[k] = Math.Max((float)Math.Sqrt(scale[k] / trainCount), 1e-4f);

            var w = new double[d];
            double b = 0;
            var grad = new double[d];
            const double lr = 0.5, l2 = 1e-3;
            for (int epoch = 0; epoch < 300; epoch++)
            {
                Array.Clear(grad, 0, d);
                double gb = 0;
                for (int i = 0; i < n; i++)
                {
                    if (i % 5 == 4) continue;
                    double z = b;
                    for (int k = 0; k < d; k++) z += w[k] * (x[i][k] - mean[k]) / scale[k];
                    double err = 1.0 / (1.0 + Math.Exp(-z)) - (y[i] ? 1 : 0);
                    gb += err;
                    for (int k = 0; k < d; k++) grad[k] += err * (x[i][k] - mean[k]) / scale[k];
                }
                for (int k = 0; k < d; k++) w[k] -= lr * (grad[k] / trainCount + l2 * w[k]);
                b -= lr * gb / trainCount;
            }
            var wf = new float[d];
            for (int k = 0; k < d; k++) wf[k] = (float)w[k];
            var probe = new ConceptProbe<TState>(concept, mean, scale, wf, (float)b);

            int correct = 0, tested = 0, testPos = 0;
            for (int i = 4; i < n; i += 5)
            {
                tested++;
                if (y[i]) testPos++;
                if ((probe.Probability(x[i]) >= 0.5f) == y[i]) correct++;
            }
            accuracy = tested > 0 ? (float)correct / tested : float.NaN;
            majority = tested > 0 ? (float)Math.Max(testPos, tested - testPos) / tested : float.NaN;
            return probe;
        }

        /// <summary>
        /// 局面 state で、各概念のプローブの見立てと、価値に対する概念の向きの感度を出す（感度の絶対値が大きい順）。
        /// 感度は、胴体の特徴を概念の向き（単位ベクトル）に ±epsilon 動かしたときの価値の差分。ネットは変更しない。
        /// </summary>
        public static IReadOnlyList<ConceptInsight> Explain<TState>(Network network, IStateEncoder<TState> encoder, TState state, int player,
            IReadOnlyList<ConceptProbe<TState>> probes, float epsilon = 0.5f)
        {
            if (network == null) throw new ArgumentNullException(nameof(network));
            if (probes == null) throw new ArgumentNullException(nameof(probes));
            var f = Features(network, encoder, new[] { new ProbeSample<TState>(state, player) })[0];
            var tape = new Tape(false);
            var shifted = new Tensor(1, f.Length);
            var list = new List<ConceptInsight>(probes.Count);
            foreach (var p in probes)
            {
                var dir = p.Direction();
                double norm = 0;
                for (int k = 0; k < dir.Length; k++) norm += dir[k] * dir[k];
                norm = Math.Sqrt(norm);
                float sens = 0f;
                if (norm > 1e-12)
                {
                    float plus = ValueAt(network, tape, shifted, f, dir, (float)(epsilon / norm));
                    float minus = ValueAt(network, tape, shifted, f, dir, (float)(-epsilon / norm));
                    sens = (plus - minus) / (2f * epsilon);
                }
                list.Add(new ConceptInsight(p.Concept.Name, p.Probability(f), p.Concept.Holds(state, player), sens));
            }
            list.Sort((a, b) => Math.Abs(b.Sensitivity).CompareTo(Math.Abs(a.Sensitivity)));
            return list;
        }

        private static float ValueAt(Network network, Tape tape, Tensor shifted, float[] f, float[] dir, float step)
        {
            var span = shifted.AsSpan();
            for (int k = 0; k < f.Length; k++) span[k] = f[k] + step * dir[k];
            tape.Reset();
            var v = network.ValueFromFeatures(tape, shifted).Data;
            if (network.Config.ValueHead != ValueHeadKind.Wdl)
            {
                // tanh の前に戻す（勝ち負けがはっきりした局面でも感度が 0 に潰れないように）
                double t = Math.Max(-0.999999, Math.Min(0.999999, v[0]));
                return (float)(0.5 * Math.Log((1 + t) / (1 - t)));
            }
            return v[0] - v[2]; // 勝ちと負けのロジットの差（確率に直すと飽和するので、ロジットで測る）
        }
    }
}
