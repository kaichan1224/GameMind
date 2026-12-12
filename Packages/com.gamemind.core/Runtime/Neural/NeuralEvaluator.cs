using System;

namespace GameMind.Neural
{
    /// <summary>
    /// ニューラルネットによる評価器。エンコーダで局面を入力にし、方策ロジットを行動空間で合法手に割り当て（合法手だけのソフトマックス）、
    /// 席相対の価値を絶対席に戻して <see cref="EvaluationContext{TAction}"/> に書く。
    /// <para>
    /// 同時手番ではアクティブプレイヤーごとに、その視点で符号化して 1 回の推論にまとめる。価値は先頭のアクティブプレイヤーの視点の出力を使う。
    /// ネットワークは共有でき、評価器（テープ・入力バッファ）はスレッドごとに作る。初回の推論でワークスペースを確保した後は割り当てなしで動く。
    /// </para>
    /// </summary>
    public sealed class NeuralEvaluator<TState, TAction> : IBatchEvaluator<TState, TAction>
    {
        private readonly Network network;
        private readonly IStateEncoder<TState> encoder;
        private readonly IActionSpace<TAction> actionSpace;
        private readonly Tape tape = new Tape(recording: false);
        private readonly NetworkOutput output;
        private readonly Tensor input;
        private readonly int[] tokenCounts;
        private readonly int[] rowContext;
        private readonly int[] rowSlot;
        private readonly int maxRows;
        private readonly int inputSize;
        private readonly EvaluationContext<TAction>[] single = new EvaluationContext<TAction>[1];
        private readonly TState[] singleState = new TState[1];

        /// <param name="network">ネットワーク（読むだけなので評価器どうしで共有してよい）。</param>
        /// <param name="encoder">状態エンコーダ。形がネットワークの入力と一致すること。</param>
        /// <param name="actionSpace">行動空間。サイズが方策ヘッドと一致すること。</param>
        /// <param name="maxBatchSize">1 回の推論でまとめる最大の局面数。</param>
        public NeuralEvaluator(Network network, IStateEncoder<TState> encoder, IActionSpace<TAction> actionSpace, int maxBatchSize = 1)
        {
            this.network = network ?? throw new ArgumentNullException(nameof(network));
            this.encoder = encoder ?? throw new ArgumentNullException(nameof(encoder));
            this.actionSpace = actionSpace ?? throw new ArgumentNullException(nameof(actionSpace));
            if (maxBatchSize < 1) throw new ArgumentOutOfRangeException(nameof(maxBatchSize));
            var config = network.Config;
            if (encoder.Shape != config.Input)
                throw new ArgumentException("encoder shape " + encoder.Shape + " does not match the network input " + config.Input);
            if (actionSpace.Size != config.PolicySize)
                throw new ArgumentException("action space size " + actionSpace.Size + " does not match the policy head size " + config.PolicySize);
            MaxBatchSize = maxBatchSize;
            maxRows = maxBatchSize * config.PlayerCount;
            inputSize = config.Input.Size;
            input = new Tensor(maxRows, inputSize);
            tokenCounts = new int[maxRows];
            rowContext = new int[maxRows];
            rowSlot = new int[maxRows];
            output = network.CreateOutput();
        }

        /// <summary>ネットワーク。</summary>
        public Network Network => network;

        /// <inheritdoc/>
        public int MaxBatchSize { get; }

        /// <summary>
        /// 方策の温度（1 なら確率そのまま。大きいほど平らになり、小さいほど尖る）。正の有限値であること
        /// （0 は 1/0 で事前確率が NaN になり、探索が黙って一様分布に戻ってしまうので拒む）。
        /// </summary>
        public float PolicyTemperature
        {
            get => policyTemperature;
            set
            {
                if (!(value > 0f) || float.IsInfinity(value))
                    throw new ArgumentOutOfRangeException(nameof(value), value, "PolicyTemperature must be a positive finite number.");
                policyTemperature = value;
            }
        }

        private float policyTemperature = 1f;

        /// <inheritdoc/>
        public void Evaluate(TState state, EvaluationContext<TAction> context, IRng rng)
        {
            singleState[0] = state;
            single[0] = context;
            EvaluateBatch(singleState, single, 1, rng);
            singleState[0] = default;
            single[0] = null;
        }

        /// <inheritdoc/>
        public void EvaluateBatch(TState[] states, EvaluationContext<TAction>[] contexts, int count, IRng rng)
        {
            int start = 0;
            while (start < count)
            {
                // 行数（局面 × アクティブプレイヤー）が上限に収まる範囲をまとめる
                int rows = 0, end = start;
                while (end < count)
                {
                    int need = Math.Max(1, contexts[end].ActivePlayerCount);
                    if (rows + need > maxRows) break;
                    for (int k = 0; k < need; k++)
                    {
                        rowContext[rows + k] = end;
                        rowSlot[rows + k] = contexts[end].ActivePlayerCount == 0 ? -1 : k;
                    }
                    rows += need;
                    end++;
                }
                if (end == start) throw new InvalidOperationException("a single state needs more rows than the batch allows");
                RunChunk(states, contexts, rows);
                start = end;
            }
        }

        private void RunChunk(TState[] states, EvaluationContext<TAction>[] contexts, int rows)
        {
            Array.Clear(input.Data, 0, rows * inputSize);
            for (int r = 0; r < rows; r++)
            {
                var ctx = contexts[rowContext[r]];
                int slot = rowSlot[r];
                int perspective = slot < 0 ? 0 : ctx.ActivePlayer(slot);
                tokenCounts[r] = encoder.Encode(states[rowContext[r]], perspective, new Span<float>(input.Data, r * inputSize, inputSize));
            }
            tape.Reset();
            var batch = tape.TakeRows(input, rows);
            network.Forward(tape, batch, network.Config.Kind == NetworkKind.Transformer ? tokenCounts : null, output);

            var config = network.Config;
            int policySize = config.PolicySize;
            float invT = 1f / PolicyTemperature;
            float[] logits = output.Policy.Data, values = output.Value.Data;
            for (int r = 0; r < rows; r++)
            {
                var ctx = contexts[rowContext[r]];
                int slot = rowSlot[r];
                if (slot <= 0) WriteValues(ctx, slot < 0 ? 0 : ctx.ActivePlayer(0), values, r, config);
                if (slot < 0) continue;
                var legal = ctx.LegalActions(slot);
                var priors = ctx.Priors(slot);
                int n = legal.Count;
                float max = float.NegativeInfinity;
                int lo = r * policySize;
                for (int i = 0; i < n; i++)
                {
                    int idx = actionSpace.ToIndex(legal[i]);
                    if ((uint)idx >= (uint)policySize) throw new InvalidOperationException("action index " + idx + " out of the policy size " + policySize);
                    float z = logits[lo + idx] * invT;
                    priors[i] = z;
                    if (z > max) max = z;
                }
                float sum = 0f;
                for (int i = 0; i < n; i++)
                {
                    float e = MathF.Exp(priors[i] - max);
                    priors[i] = e;
                    sum += e;
                }
                float inv = 1f / sum;
                for (int i = 0; i < n; i++) priors[i] *= inv;
                ctx.PriorsWritten = true;
            }
        }

        private static void WriteValues(EvaluationContext<TAction> ctx, int perspective, float[] values, int row, NetworkConfig config)
        {
            float[] dst = ctx.Values;
            int players = config.PlayerCount;
            if (config.ValueHead == ValueHeadKind.Wdl)
            {
                int o = row * 3;
                float a = values[o], b = values[o + 1], c = values[o + 2];
                float m = Math.Max(a, Math.Max(b, c));
                float ea = MathF.Exp(a - m), eb = MathF.Exp(b - m), ec = MathF.Exp(c - m);
                float v = (ea - ec) / (ea + eb + ec);
                dst[perspective] = v;
                dst[1 - perspective] = -v;
            }
            else
            {
                int o = row * players;
                for (int k = 0; k < players; k++) dst[(perspective + k) % players] = values[o + k];
            }
        }
    }
}
