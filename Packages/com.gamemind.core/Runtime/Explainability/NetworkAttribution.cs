using System;
using System.Collections.Generic;
using GameMind.Neural;

namespace GameMind.Explainability
{
    /// <summary>ネットのどの出力を説明するか。</summary>
    public enum NetworkTargetKind
    {
        /// <summary>価値：WDL なら W − L（勝ち確率 − 負け確率）、席相対なら指定した席の値。</summary>
        Value,

        /// <summary>方策ロジットの 1 つ（行動空間の番号）。</summary>
        PolicyLogit,

        /// <summary>補助ヘッドの出力の 1 つ。</summary>
        Aux,
    }

    /// <summary>
    /// ネットワークの 1 つの出力を、入力（符号化した局面 1 件）のスカラー関数として扱う。IG・Shapley の対象にする。
    /// <para>
    /// 値だけの評価は推論モードのテープで行い、ネットを読むだけ。勾配はネットの内部の複製（重みを毎回写す）で逆伝播するので、
    /// 元のネットの重みも勾配バッファも変わらない（学習中のネットに対して説明を求めても学習に影響しない）。
    /// </para>
    /// このクラスはスレッドセーフではない。
    /// </summary>
    public sealed class NetworkFunction : IDifferentiableFunction
    {
        private readonly Network network;
        private Network gradientCopy;
        private readonly Tape inferenceTape = new Tape(false);
        private readonly Tape gradientTape = new Tape(true);
        private readonly NetworkOutput output, gradientOutput;
        private readonly int[] tokenCounts;
        private readonly Tensor inferenceInput;
        private Tensor gradientInput;
        private float[] seed;

        private NetworkFunction(Network network, NetworkTargetKind kind, int index, int auxHead, int tokenCount)
        {
            this.network = network ?? throw new ArgumentNullException(nameof(network));
            var config = network.Config;
            Kind = kind;
            Index = index;
            AuxHead = auxHead;
            switch (kind)
            {
                case NetworkTargetKind.Value:
                    if (config.ValueHead == ValueHeadKind.SeatRelative && (index < 0 || index >= config.PlayerCount))
                        throw new ArgumentOutOfRangeException(nameof(index), "seat offset must be in [0, " + config.PlayerCount + ")");
                    break;
                case NetworkTargetKind.PolicyLogit:
                    if (index < 0 || index >= config.PolicySize) throw new ArgumentOutOfRangeException(nameof(index));
                    break;
                default:
                    if (auxHead < 0 || auxHead >= config.AuxHeads.Count) throw new ArgumentOutOfRangeException(nameof(auxHead));
                    if (index < 0 || index >= config.AuxHeads[auxHead].Size) throw new ArgumentOutOfRangeException(nameof(index));
                    break;
            }
            if (config.Input.Kind == EncoderShapeKind.Tokens)
            {
                int max = config.Input.MaxTokens;
                if (tokenCount < 0) tokenCount = max;
                if (tokenCount < 1 || tokenCount > max) throw new ArgumentOutOfRangeException(nameof(tokenCount), "token count must be in [1, " + max + "]");
                tokenCounts = new[] { tokenCount };
            }
            InputSize = network.InputSize;
            output = network.CreateOutput();
            gradientOutput = network.CreateOutput();
            inferenceInput = new Tensor(1, InputSize);
        }

        /// <summary>価値（視点プレイヤーから見た値。WDL なら W − L、席相対なら seatOffset 番目＝視点から数えた席）。</summary>
        public static NetworkFunction Value(Network network, int seatOffset = 0, int tokenCount = -1) =>
            new NetworkFunction(network, NetworkTargetKind.Value, seatOffset, -1, tokenCount);

        /// <summary>方策ロジット（行動空間の番号 actionIndex）。</summary>
        public static NetworkFunction PolicyLogit(Network network, int actionIndex, int tokenCount = -1) =>
            new NetworkFunction(network, NetworkTargetKind.PolicyLogit, actionIndex, -1, tokenCount);

        /// <summary>補助ヘッド head の index 番目の出力（Categorical・Binary はロジット、Regression は値）。</summary>
        public static NetworkFunction Aux(Network network, int head, int index, int tokenCount = -1) =>
            new NetworkFunction(network, NetworkTargetKind.Aux, index, head, tokenCount);

        /// <summary>対象の種類。</summary>
        public NetworkTargetKind Kind { get; }

        /// <summary>対象の番号（席・行動・補助出力）。</summary>
        public int Index { get; }

        /// <summary>補助ヘッドの番号（<see cref="NetworkTargetKind.Aux"/> のとき）。</summary>
        public int AuxHead { get; }

        /// <summary>入力の要素数（<see cref="Network.InputSize"/>）。</summary>
        public int InputSize { get; }

        public float Evaluate(ReadOnlySpan<float> input)
        {
            Check(input);
            input.CopyTo(inferenceInput.AsSpan());
            inferenceTape.Reset();
            network.Forward(inferenceTape, inferenceInput, tokenCounts, output);
            return Target(output, null);
        }

        public float EvaluateWithGradient(ReadOnlySpan<float> input, Span<float> gradient)
        {
            Check(input);
            if (gradient.Length != InputSize) throw new ArgumentException("gradient length must equal the input size", nameof(gradient));
            if (gradientCopy == null)
            {
                gradientCopy = network.Clone();
                gradientInput = new Tensor(1, InputSize, requiresGrad: true);
            }
            else
            {
                gradientCopy.CopyParametersFrom(network); // 元のネットが更新されていても最新の重みで計算する
                gradientCopy.ZeroGrad();
            }
            input.CopyTo(gradientInput.AsSpan());
            gradientInput.GradSpan().Clear();
            gradientTape.Reset();
            gradientCopy.Forward(gradientTape, gradientInput, tokenCounts, gradientOutput);
            var target = Source(gradientOutput);
            if (seed == null || seed.Length != target.Length) seed = new float[target.Length];
            float value = Target(gradientOutput, seed);
            gradientTape.BackwardFrom(target, seed);
            gradientInput.GradSpan().CopyTo(gradient);
            return value;
        }

        private void Check(ReadOnlySpan<float> input)
        {
            if (input.Length != InputSize) throw new ArgumentException("input length " + input.Length + " != network input size " + InputSize, nameof(input));
        }

        private Tensor Source(NetworkOutput o)
        {
            switch (Kind)
            {
                case NetworkTargetKind.Value: return o.Value;
                case NetworkTargetKind.PolicyLogit: return o.Policy;
                default: return o.Aux[AuxHead];
            }
        }

        /// <summary>対象の値を返し、seed が null でなければ ∂値/∂出力テンソル を書き込む。</summary>
        private float Target(NetworkOutput o, float[] seedOut)
        {
            var t = Source(o);
            var d = t.Data;
            if (seedOut != null) Array.Clear(seedOut, 0, seedOut.Length);
            if (Kind == NetworkTargetKind.Value && network.Config.ValueHead == ValueHeadKind.Wdl)
            {
                // v = p_W − p_L、p = softmax(z)。∂v/∂z_j = δ_jW p_W − δ_jL p_L − p_j v
                float a = d[0], b = d[1], c = d[2];
                float m = Math.Max(a, Math.Max(b, c));
                float ea = MathF.Exp(a - m), eb = MathF.Exp(b - m), ec = MathF.Exp(c - m);
                float s = ea + eb + ec;
                float pw = ea / s, pd = eb / s, pl = ec / s;
                float v = pw - pl;
                if (seedOut != null)
                {
                    seedOut[0] = pw - pw * v;
                    seedOut[1] = -pd * v;
                    seedOut[2] = -pl - pl * v;
                }
                return v;
            }
            if (seedOut != null) seedOut[Index] = 1f;
            return d[Index];
        }
    }

    /// <summary>Attention Rollout の結果。</summary>
    public sealed class AttentionRolloutResult
    {
        internal AttentionRolloutResult(float[] tokenImportance, float clsSelf, float[,] rollout, float[][,] layers)
        {
            TokenImportance = tokenImportance;
            ClsSelf = clsSelf;
            Rollout = rollout;
            Layers = layers;
        }

        /// <summary>入力トークンごとの重要度（CLS トークンから各トークンへのロールアウトした注意。CLS 自身の分を除く）。</summary>
        public float[] TokenImportance { get; }

        /// <summary>CLS トークンが自分自身に残した注意（TokenImportance と合わせて合計 1）。</summary>
        public float ClsSelf { get; }

        /// <summary>全トークン（先頭が CLS）間のロールアウト行列 [L, L]（L = 有効トークン数 + 1）。</summary>
        public float[,] Rollout { get; }

        /// <summary>層ごとの注意（ヘッドを統合し、残差を加えて行を正規化したもの）。</summary>
        public float[][,] Layers { get; }

        /// <summary>重要度の高い順のトークン番号。</summary>
        public int[] Ranking()
        {
            var order = new int[TokenImportance.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            var t = TokenImportance;
            Array.Sort(order, (x, y) =>
            {
                int c = t[y].CompareTo(t[x]);
                return c != 0 ? c : x.CompareTo(y);
            });
            return order;
        }
    }

    /// <summary>注意ヘッドの統合の方法。</summary>
    public enum HeadFusion
    {
        /// <summary>ヘッドの平均（Abnar &amp; Zuidema 2020 の既定）。</summary>
        Mean,

        /// <summary>ヘッドの最大。</summary>
        Max,
    }

    /// <summary>
    /// 階層 2：Attention Rollout（Abnar &amp; Zuidema 2020）。Transformer の各層の注意をヘッドで統合し、残差接続を
    /// 単位行列として混ぜて（Â = w·I + (1−w)·A、行を正規化）層の順に掛け合わせ、CLS トークンから各入力トークンへの情報の流れを見積もる。
    /// 推論モードで順伝播するだけで、ネットは変更しない。
    /// <para>
    /// 注意：これは<b>注意の流れの可視化</b>で、出力への寄与ではない。注意の重みは勾配による重要度と相関しないことが多く、
    /// 違う注意の分布でも同じ出力になりうる（Jain &amp; Wallace 2019）。結果は残差の重み w にも依存する。
    /// プレイヤーに「この要素が判断に効いた」と見せるなら <see cref="IntegratedGradients"/> か <see cref="ShapleyValues"/> を使い、
    /// Rollout を使う場合は <see cref="AttributionChecks.RolloutAgreement"/> で IG との順位の一致を確かめる。
    /// </para>
    /// </summary>
    public static class AttentionRollout
    {
        /// <summary>局面 1 件の符号化 input（[MaxTokens, TokenDim]）について計算する。</summary>
        /// <param name="network">Transformer のネットワーク。</param>
        /// <param name="input">入力（長さ <see cref="Network.InputSize"/>）。</param>
        /// <param name="tokenCount">有効なトークン数（-1 なら全部）。</param>
        /// <param name="residualWeight">残差（単位行列）の重み w。</param>
        /// <param name="fusion">ヘッドの統合方法。</param>
        public static AttentionRolloutResult Compute(Network network, ReadOnlySpan<float> input, int tokenCount = -1, float residualWeight = 0.5f,
            HeadFusion fusion = HeadFusion.Mean)
        {
            if (network == null) throw new ArgumentNullException(nameof(network));
            var config = network.Config;
            if (config.Kind != NetworkKind.Transformer) throw new ArgumentException("Attention Rollout requires a Transformer network", nameof(network));
            if (input.Length != network.InputSize) throw new ArgumentException("input length " + input.Length + " != " + network.InputSize, nameof(input));
            if (residualWeight < 0f || residualWeight > 1f) throw new ArgumentOutOfRangeException(nameof(residualWeight));
            int max = config.Input.MaxTokens;
            if (tokenCount < 0) tokenCount = max;
            if (tokenCount < 1 || tokenCount > max) throw new ArgumentOutOfRangeException(nameof(tokenCount));

            var tape = new Tape(false) { AttentionCapture = new List<Tensor>() };
            var x = new Tensor(1, network.InputSize);
            input.CopyTo(x.AsSpan());
            var output = network.CreateOutput();
            network.Forward(tape, x, new[] { tokenCount }, output);
            var captured = tape.AttentionCapture;
            if (captured.Count == 0) throw new InvalidOperationException("no attention weights were captured");

            int heads = config.Heads;
            int t = max + 1;           // CLS + 最大トークン数（テンソルの大きさ）
            int len = tokenCount + 1;  // 有効な長さ
            var layers = new float[captured.Count][,];
            float[,] rollout = null;
            for (int l = 0; l < captured.Count; l++)
            {
                var p = captured[l].Data; // [1, heads, t, t]、サンプル 0
                var a = new float[len, len];
                for (int i = 0; i < len; i++)
                {
                    for (int j = 0; j < len; j++)
                    {
                        float v = fusion == HeadFusion.Max ? float.NegativeInfinity : 0f;
                        for (int h = 0; h < heads; h++)
                        {
                            float w = p[(h * t + i) * t + j];
                            if (fusion == HeadFusion.Max) { if (w > v) v = w; }
                            else v += w;
                        }
                        if (fusion == HeadFusion.Mean) v /= heads;
                        a[i, j] = (1f - residualWeight) * v + (i == j ? residualWeight : 0f);
                    }
                    double sum = 0.0;
                    for (int j = 0; j < len; j++) sum += a[i, j];
                    float inv = (float)(1.0 / sum);
                    for (int j = 0; j < len; j++) a[i, j] *= inv;
                }
                layers[l] = a;
                rollout = rollout == null ? a : Multiply(a, rollout, len);
            }

            var importance = new float[tokenCount];
            for (int j = 0; j < tokenCount; j++) importance[j] = rollout[0, j + 1];
            return new AttentionRolloutResult(importance, rollout[0, 0], rollout, layers);
        }

        private static float[,] Multiply(float[,] a, float[,] b, int n)
        {
            var c = new float[n, n];
            for (int i = 0; i < n; i++)
            {
                for (int k = 0; k < n; k++)
                {
                    float aik = a[i, k];
                    if (aik == 0f) continue;
                    for (int j = 0; j < n; j++) c[i, j] += aik * b[k, j];
                }
            }
            return c;
        }
    }
}
