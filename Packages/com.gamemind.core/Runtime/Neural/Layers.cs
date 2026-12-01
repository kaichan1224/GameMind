using System;
using System.Collections.Generic;

namespace GameMind.Neural
{
    /// <summary>
    /// 層を組み立てるときにパラメータを作って登録する入れ物。名前は "block0.fc1.weight" のように階層で付ける。
    /// </summary>
    public sealed class ParameterStore
    {
        private readonly List<Parameter> parameters = new List<Parameter>();
        private readonly Dictionary<string, Parameter> byName = new Dictionary<string, Parameter>();
        private readonly IRng rng;

        /// <param name="rng">初期値の乱数。</param>
        public ParameterStore(IRng rng)
        {
            this.rng = rng ?? throw new ArgumentNullException(nameof(rng));
        }

        /// <summary>登録済みのパラメータ（作った順）。</summary>
        public IReadOnlyList<Parameter> Parameters => parameters;

        /// <summary>名前でパラメータを探す（なければ null）。</summary>
        public Parameter Find(string name) => byName.TryGetValue(name, out var p) ? p : null;

        /// <summary>重み行列 [rows, cols] を N(0, gain² / rows) で初期化して登録する。</summary>
        public Parameter Weight(string name, int rows, int cols, float gain = 1f, bool boundary = false)
        {
            var p = Add(new Parameter(name, ParameterKind.Weight, rows, cols, boundary));
            float std = gain / MathF.Sqrt(rows);
            var d = p.Value.Data;
            for (int i = 0; i < p.Length; i++) d[i] = rng.NextGaussian() * std;
            return p;
        }

        /// <summary>0 で初期化したバイアスを登録する。</summary>
        public Parameter Bias(string name, int size, bool boundary = false) => Add(new Parameter(name, ParameterKind.Bias, 1, size, boundary));

        /// <summary>正規化層のゲイン（1）またはシフト（0）を登録する。</summary>
        public Parameter Norm(string name, int size, float value)
        {
            var p = Add(new Parameter(name, ParameterKind.Norm, 1, size));
            for (int i = 0; i < size; i++) p.Value.Data[i] = value;
            return p;
        }

        /// <summary>埋め込み [rows, cols] を N(0, std²) で初期化して登録する。</summary>
        public Parameter Embedding(string name, int rows, int cols, float std = 0.02f)
        {
            var p = Add(new Parameter(name, ParameterKind.Embedding, rows, cols));
            for (int i = 0; i < p.Length; i++) p.Value.Data[i] = rng.NextGaussian() * std;
            return p;
        }

        private Parameter Add(Parameter p)
        {
            if (byName.ContainsKey(p.Name)) throw new ArgumentException("duplicate parameter name " + p.Name);
            parameters.Add(p);
            byName.Add(p.Name, p);
            return p;
        }
    }

    /// <summary>全結合層 y = x·W + b（W は [入力, 出力]）。</summary>
    public sealed class LinearLayer
    {
        public LinearLayer(ParameterStore store, string name, int inputs, int outputs, bool bias = true, float gain = 1f, bool boundary = false)
        {
            Weight = store.Weight(name + ".weight", inputs, outputs, gain, boundary);
            Bias = bias ? store.Bias(name + ".bias", outputs, boundary) : null;
        }

        public Parameter Weight { get; }
        public Parameter Bias { get; }
        public int Outputs => Weight.Cols;

        public Tensor Forward(Tape tape, Tensor x) => tape.Linear(x, Weight.Value, Bias?.Value);
    }

    /// <summary>2 次元畳み込み層（NHWC、same パディング）。</summary>
    public sealed class Conv2DLayer
    {
        public Conv2DLayer(ParameterStore store, string name, int inChannels, int outChannels, int kernel, bool bias = true, float gain = 1f, bool boundary = false)
        {
            Kernel = kernel;
            Weight = store.Weight(name + ".weight", kernel * kernel * inChannels, outChannels, gain, boundary);
            Bias = bias ? store.Bias(name + ".bias", outChannels, boundary) : null;
        }

        public int Kernel { get; }
        public Parameter Weight { get; }
        public Parameter Bias { get; }

        public Tensor Forward(Tape tape, Tensor x) => tape.Conv2D(x, Weight.Value, Bias?.Value, Kernel);
    }

    /// <summary>LayerNorm 層。</summary>
    public sealed class LayerNormLayer
    {
        public LayerNormLayer(ParameterStore store, string name, int size)
        {
            Gamma = store.Norm(name + ".gamma", size, 1f);
            Beta = store.Norm(name + ".beta", size, 0f);
        }

        public Parameter Gamma { get; }
        public Parameter Beta { get; }

        public Tensor Forward(Tape tape, Tensor x) => tape.LayerNorm(x, Gamma.Value, Beta.Value);
    }

    /// <summary>RMSNorm 層。</summary>
    public sealed class RmsNormLayer
    {
        public RmsNormLayer(ParameterStore store, string name, int size)
        {
            Gamma = store.Norm(name + ".gamma", size, 1f);
        }

        public Parameter Gamma { get; }

        public Tensor Forward(Tape tape, Tensor x) => tape.RmsNorm(x, Gamma.Value);
    }

    /// <summary>
    /// マルチヘッド自己注意（Pre-Norm の残差ブランチの中身）。Q・K・V・出力の射影はバイアスなし。
    /// QK-Norm：Q と K をヘッドごとに RMSNorm してから内積を取り、学習初期のロジットの爆発を防ぐ。
    /// </summary>
    public sealed class SelfAttentionLayer
    {
        public SelfAttentionLayer(ParameterStore store, string name, int dim, int heads, bool qkNorm, float outputGain)
        {
            if (dim % heads != 0) throw new ArgumentException("dim must be divisible by heads");
            Dim = dim;
            Heads = heads;
            Query = new LinearLayer(store, name + ".q", dim, dim, false);
            Key = new LinearLayer(store, name + ".k", dim, dim, false);
            ValueProj = new LinearLayer(store, name + ".v", dim, dim, false);
            Output = new LinearLayer(store, name + ".o", dim, dim, false, outputGain);
            if (qkNorm)
            {
                QueryNorm = new RmsNormLayer(store, name + ".qnorm", dim / heads);
                KeyNorm = new RmsNormLayer(store, name + ".knorm", dim / heads);
            }
        }

        public int Dim { get; }
        public int Heads { get; }
        public LinearLayer Query { get; }
        public LinearLayer Key { get; }
        public LinearLayer ValueProj { get; }
        public LinearLayer Output { get; }
        public RmsNormLayer QueryNorm { get; }
        public RmsNormLayer KeyNorm { get; }

        /// <summary>x は [N, T, D]。validLengths はサンプルごとの有効トークン数（null なら全部）。</summary>
        public Tensor Forward(Tape tape, Tensor x, int[] validLengths)
        {
            int n = x.Dim(0), t = x.Dim(1);
            int dh = Dim / Heads;
            var q = Query.Forward(tape, x);
            var k = Key.Forward(tape, x);
            var v = ValueProj.Forward(tape, x);
            if (QueryNorm != null)
            {
                q = tape.Reshape(QueryNorm.Forward(tape, tape.Reshape(q, n * t * Heads, dh)), n, t, Dim);
                k = tape.Reshape(KeyNorm.Forward(tape, tape.Reshape(k, n * t * Heads, dh)), n, t, Dim);
            }
            var o = tape.Attention(q, k, v, Heads, validLengths);
            return Output.Forward(tape, o);
        }
    }

    /// <summary>SwiGLU の前向き層：down(silu(gate(x)) ⊙ up(x))。</summary>
    public sealed class SwiGluLayer
    {
        public SwiGluLayer(ParameterStore store, string name, int dim, int hidden, float outputGain)
        {
            Gate = new LinearLayer(store, name + ".gate", dim, hidden, false);
            Up = new LinearLayer(store, name + ".up", dim, hidden, false);
            Down = new LinearLayer(store, name + ".down", hidden, dim, false, outputGain);
        }

        public LinearLayer Gate { get; }
        public LinearLayer Up { get; }
        public LinearLayer Down { get; }

        public Tensor Forward(Tape tape, Tensor x) => Down.Forward(tape, tape.SiluMul(Gate.Forward(tape, x), Up.Forward(tape, x)));
    }

    /// <summary>ResMLP の Pre-Norm 残差ブロック：x + fc2(GELU(fc1(LayerNorm(x))))。</summary>
    public sealed class ResMlpBlock
    {
        public ResMlpBlock(ParameterStore store, string name, int width, int hidden, float outputGain)
        {
            Norm = new LayerNormLayer(store, name + ".norm", width);
            Fc1 = new LinearLayer(store, name + ".fc1", width, hidden);
            Fc2 = new LinearLayer(store, name + ".fc2", hidden, width, true, outputGain);
        }

        public LayerNormLayer Norm { get; }
        public LinearLayer Fc1 { get; }
        public LinearLayer Fc2 { get; }

        public Tensor Forward(Tape tape, Tensor x) => tape.Add(x, Fc2.Forward(tape, tape.Gelu(Fc1.Forward(tape, Norm.Forward(tape, x)))));
    }

    /// <summary>
    /// 畳み込みの Pre-Norm 残差ブロック：x + conv2(GELU(norm2(h)))、h = conv1(GELU(norm1(x)))。
    /// Global Pooling Bias（KataGo）を有効にすると、h の平均・最大を全結合でチャンネルごとのバイアスにして h の全マスに足し、
    /// 盤面全体の状況（劫・残り時間など大域的な情報）を各マスに伝える。正規化はチャンネル方向の LayerNorm（バッチに依存しない）。
    /// </summary>
    public sealed class ResConvBlock
    {
        public ResConvBlock(ParameterStore store, string name, int channels, int kernel, bool globalPoolingBias, float outputGain)
        {
            Norm1 = new LayerNormLayer(store, name + ".norm1", channels);
            Conv1 = new Conv2DLayer(store, name + ".conv1", channels, channels, kernel);
            Norm2 = new LayerNormLayer(store, name + ".norm2", channels);
            Conv2 = new Conv2DLayer(store, name + ".conv2", channels, channels, kernel, true, outputGain);
            if (globalPoolingBias) PoolBias = new LinearLayer(store, name + ".gpool", 2 * channels, channels);
        }

        public LayerNormLayer Norm1 { get; }
        public Conv2DLayer Conv1 { get; }
        public LayerNormLayer Norm2 { get; }
        public Conv2DLayer Conv2 { get; }
        public LinearLayer PoolBias { get; }

        public Tensor Forward(Tape tape, Tensor x)
        {
            var h = Conv1.Forward(tape, tape.Gelu(Norm1.Forward(tape, x)));
            if (PoolBias != null) h = tape.AddPerSample(h, PoolBias.Forward(tape, tape.GlobalPool(tape.Gelu(h))));
            var o = Conv2.Forward(tape, tape.Gelu(Norm2.Forward(tape, h)));
            return tape.Add(x, o);
        }
    }

    /// <summary>Transformer の Pre-Norm ブロック：x + Attn(RMSNorm(x))、その後 x + SwiGLU(RMSNorm(x))。</summary>
    public sealed class TransformerBlock
    {
        public TransformerBlock(ParameterStore store, string name, int dim, int heads, int hidden, bool qkNorm, float outputGain)
        {
            AttnNorm = new RmsNormLayer(store, name + ".attn_norm", dim);
            Attention = new SelfAttentionLayer(store, name + ".attn", dim, heads, qkNorm, outputGain);
            FfnNorm = new RmsNormLayer(store, name + ".ffn_norm", dim);
            Ffn = new SwiGluLayer(store, name + ".ffn", dim, hidden, outputGain);
        }

        public RmsNormLayer AttnNorm { get; }
        public SelfAttentionLayer Attention { get; }
        public RmsNormLayer FfnNorm { get; }
        public SwiGluLayer Ffn { get; }

        public Tensor Forward(Tape tape, Tensor x, int[] validLengths)
        {
            x = tape.Add(x, Attention.Forward(tape, AttnNorm.Forward(tape, x), validLengths));
            return tape.Add(x, Ffn.Forward(tape, FfnNorm.Forward(tape, x)));
        }
    }
}
