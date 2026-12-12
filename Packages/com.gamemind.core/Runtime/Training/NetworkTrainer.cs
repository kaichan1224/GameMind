using System;
using System.IO;
using GameMind.Neural;

namespace GameMind.Training
{
    /// <summary>学習（勾配の更新）の設定。</summary>
    public sealed class TrainerConfig
    {
        /// <summary>ミニバッチの大きさ。</summary>
        public int BatchSize { get; set; } = 128;

        /// <summary>最大の学習率。</summary>
        public float LearningRate { get; set; } = 2e-3f;

        /// <summary>コサイン減衰の最小の学習率。</summary>
        public float MinLearningRate { get; set; } = 2e-4f;

        /// <summary>ウォームアップのステップ数。</summary>
        public int WarmupSteps { get; set; } = 100;

        /// <summary>コサイン減衰の総ステップ数（0 ならウォームアップ後は一定）。</summary>
        public int TotalSteps { get; set; }

        /// <summary>重み減衰（Weight のパラメータだけ）。</summary>
        public float WeightDecay { get; set; } = 1e-4f;

        /// <summary>最適化手法（"adamw" か "muon"）。</summary>
        public string Optimizer { get; set; } = "adamw";

        /// <summary>勾配の全体ノルムの上限（0 以下で無効）。</summary>
        public float GradientClip { get; set; } = 1f;

        /// <summary>EMA の減衰率（0 で EMA なし）。</summary>
        public float EmaDecay { get; set; } = 0.99f;

        /// <summary>価値教師の q（探索値）の割合。教師 = (1 − w)·z + w·q（Leela Chess Zero ほかの z / q 混合）。</summary>
        public float ValueQWeight { get; set; } = 0.25f;

        /// <summary>方策損失の重み。</summary>
        public float PolicyWeight { get; set; } = 1f;

        /// <summary>価値損失の重み。</summary>
        public float ValueWeight { get; set; } = 1f;

        /// <summary>対称性拡張を使うか（サンプルごとに一様にランダムな変換をかける）。</summary>
        public bool UseSymmetry { get; set; } = true;

        /// <summary>JSON に書き出す。</summary>
        public JsonValue ToJson()
        {
            var o = JsonValue.NewObject();
            o.Set("batchSize", BatchSize);
            o.Set("learningRate", LearningRate);
            o.Set("minLearningRate", MinLearningRate);
            o.Set("warmupSteps", WarmupSteps);
            o.Set("totalSteps", TotalSteps);
            o.Set("weightDecay", WeightDecay);
            o.Set("optimizer", Optimizer);
            o.Set("gradientClip", GradientClip);
            o.Set("emaDecay", EmaDecay);
            o.Set("valueQWeight", ValueQWeight);
            o.Set("policyWeight", PolicyWeight);
            o.Set("valueWeight", ValueWeight);
            o.Set("useSymmetry", UseSymmetry);
            return o;
        }

        /// <summary>JSON から読み込む（ないキーは既定値のまま）。</summary>
        public static TrainerConfig FromJson(JsonValue o)
        {
            var c = new TrainerConfig();
            if (o == null) return c;
            c.BatchSize = o.GetInt("batchSize", c.BatchSize);
            c.LearningRate = (float)o.GetNumber("learningRate", c.LearningRate);
            c.MinLearningRate = (float)o.GetNumber("minLearningRate", c.MinLearningRate);
            c.WarmupSteps = o.GetInt("warmupSteps", c.WarmupSteps);
            c.TotalSteps = o.GetInt("totalSteps", c.TotalSteps);
            c.WeightDecay = (float)o.GetNumber("weightDecay", c.WeightDecay);
            c.Optimizer = o.GetString("optimizer", c.Optimizer);
            c.GradientClip = (float)o.GetNumber("gradientClip", c.GradientClip);
            c.EmaDecay = (float)o.GetNumber("emaDecay", c.EmaDecay);
            c.ValueQWeight = (float)o.GetNumber("valueQWeight", c.ValueQWeight);
            c.PolicyWeight = (float)o.GetNumber("policyWeight", c.PolicyWeight);
            c.ValueWeight = (float)o.GetNumber("valueWeight", c.ValueWeight);
            c.UseSymmetry = o.GetBool("useSymmetry", c.UseSymmetry);
            return c;
        }
    }

    /// <summary>
    /// リプレイバッファからミニバッチを作ってネットを学習する。対称性拡張・z / q 混合・補助ヘッド（相手方策・ゲームの補助目標）・
    /// 方策の重み（オフライン強化学習）・AdamW / Muon・勾配クリップ・ウォームアップ＋コサイン・EMA を扱う。
    /// バッファ・テンソルは使い回し、学習ステップの定常状態でヒープ割り当てをしない（並列 GEMM の内部を除く）。
    /// </summary>
    public sealed class NetworkTrainer
    {
        private readonly NetworkConfig netConfig;
        private readonly TrainingHeads heads;
        private readonly ISymmetry symmetry;
        private readonly Optimizer optimizer;
        private readonly ExponentialMovingAverage ema;
        private readonly Tape tape = new Tape(recording: true);
        private readonly NetworkOutput output;
        private readonly Tensor input, policy, mask, value;
        private readonly Tensor[] aux;
        private readonly TrainingTargets targets;
        private readonly int[] tokenCounts, indices;
        private readonly float[] scratchIn, scratchAux;
        private readonly bool tokens;

        /// <param name="network">学習するネット（その場で更新される）。</param>
        /// <param name="config">学習の設定。</param>
        /// <param name="symmetry">対称性（null なら拡張しない）。</param>
        public NetworkTrainer(Network network, TrainerConfig config, ISymmetry symmetry = null)
        {
            Network = network ?? throw new ArgumentNullException(nameof(network));
            Config = config ?? new TrainerConfig();
            netConfig = network.Config;
            heads = TrainingHeads.From(netConfig);
            this.symmetry = Config.UseSymmetry ? symmetry : null;
            var opt = (Config.Optimizer ?? "adamw").ToLowerInvariant();
            if (opt == "muon") optimizer = new Muon(network.Parameters, Config.LearningRate, Config.WeightDecay);
            else if (opt == "adamw") optimizer = new AdamW(network.Parameters, Config.LearningRate, Config.WeightDecay);
            else throw new ArgumentException("unknown optimizer: " + Config.Optimizer);
            if (Config.EmaDecay > 0f) ema = new ExponentialMovingAverage(network.Parameters, Config.EmaDecay);
            output = network.CreateOutput();
            int b = Math.Max(1, Config.BatchSize);
            int inSize = netConfig.Input.Size, p = netConfig.PolicySize;
            input = new Tensor(b, inSize);
            policy = new Tensor(b, p);
            mask = new Tensor(b, p);
            value = new Tensor(b, netConfig.ValueSize);
            aux = new Tensor[netConfig.AuxHeads.Count];
            targets = new TrainingTargets(aux.Length) { PolicyWeight = Config.PolicyWeight, ValueWeight = Config.ValueWeight };
            for (int i = 0; i < aux.Length; i++)
            {
                aux[i] = new Tensor(b, netConfig.AuxHeads[i].Size);
                targets.Aux[i] = (i == heads.OpponentPolicyIndex || i == heads.GameIndex) ? aux[i] : null;
            }
            tokens = netConfig.Kind == NetworkKind.Transformer;
            tokenCounts = new int[b];
            indices = new int[b];
            scratchIn = new float[inSize];
            scratchAux = new float[Math.Max(1, heads.AuxSize)];
            LastLoss = new LossBreakdown(aux.Length);
        }

        /// <summary>ゲーム定義の対称性・補助目標を使う学習器を作る。</summary>
        public static NetworkTrainer ForGame<TState, TAction>(Network network, TrainerConfig config, GameDefinition<TState, TAction> game)
        {
            var t = new NetworkTrainer(network, config, game.Symmetry);
            if (game.AuxiliaryTargets != null) t.GameAuxSymmetry = new AuxiliarySymmetry<TState>(game.AuxiliaryTargets);
            return t;
        }

        /// <summary>学習中のネット。</summary>
        public Network Network { get; }

        /// <summary>学習の設定。</summary>
        public TrainerConfig Config { get; }

        /// <summary>最適化手法。</summary>
        public Optimizer Optimizer => optimizer;

        /// <summary>ゲームの補助目標を対称性で写す処理（なければ null）。</summary>
        internal IAuxiliarySymmetry GameAuxSymmetry { get; set; }

        /// <summary>これまでの学習ステップ数。</summary>
        public int StepCount => optimizer.StepCount;

        /// <summary>直前のステップの損失の内訳。</summary>
        public LossBreakdown LastLoss { get; }

        /// <summary>直前のステップの勾配ノルム（クリップ前）。</summary>
        public float LastGradientNorm { get; private set; }

        /// <summary>
        /// 推論・自己対戦用のネットに重みを書く（EMA があれば平均した重み、なければ学習中の重み）。
        /// </summary>
        public void CopyInferenceWeightsTo(Network target)
        {
            if (ema != null) ema.CopyTo(target);
            else target.CopyParametersFrom(Network);
        }

        /// <summary>推論用の重みを持つ新しいネットを作る。</summary>
        public Network CreateInferenceNetwork()
        {
            var n = Network.Clone();
            CopyInferenceWeightsTo(n);
            return n;
        }

        /// <summary>
        /// バッファから一様にミニバッチを取って 1 ステップ学習する。rng はサンプリングと対称性の選択に使う。
        /// </summary>
        public LossBreakdown TrainStep(ReplayBuffer buffer, IRng rng)
        {
            int b = Math.Min(Config.BatchSize, Math.Max(1, buffer.Count));
            var idx = new Span<int>(indices, 0, b);
            buffer.Sample(rng, idx);
            return TrainOn(buffer, idx, rng);
        }

        /// <summary>指定したサンプルで 1 ステップ学習する（数は BatchSize 以下）。</summary>
        public LossBreakdown TrainOn(ReplayBuffer buffer, ReadOnlySpan<int> slots, IRng rng)
        {
            int b = slots.Length;
            if (b == 0 || b > Config.BatchSize) throw new ArgumentOutOfRangeException(nameof(slots));
            CheckBuffer(buffer);
            FillBatch(buffer, slots, rng);

            optimizer.LearningRate = Config.TotalSteps > 0
                ? LearningRateSchedule.WarmupCosine(optimizer.StepCount, Config.WarmupSteps, Config.TotalSteps, Config.LearningRate, Config.MinLearningRate)
                : (optimizer.StepCount < Config.WarmupSteps ? Config.LearningRate * (optimizer.StepCount + 1) / Config.WarmupSteps : Config.LearningRate);

            tape.Reset();
            var x = tape.TakeRows(input, b);
            targets.Policy = tape.TakeRows(policy, b);
            targets.PolicyMask = tape.TakeRows(mask, b);
            targets.Value = tape.TakeRows(value, b);
            for (int i = 0; i < aux.Length; i++)
                if (targets.Aux[i] != null) targets.Aux[i] = tape.TakeRows(aux[i], b);
            Network.Forward(tape, x, tokens ? tokenCounts : null, output);
            var loss = Losses.Compute(tape, netConfig, output, targets, LastLoss);
            tape.Backward(loss);
            LastGradientNorm = Config.GradientClip > 0f
                ? GradientClipping.ClipByGlobalNorm(Network.Parameters, Config.GradientClip)
                : GradientClipping.GlobalNorm(Network.Parameters);
            optimizer.Step();
            optimizer.ZeroGrad();
            ema?.Update();
            return LastLoss;
        }

        /// <summary>サンプルのバッチを教師テンソルに展開する（対称性拡張・z / q 混合を含む）。</summary>
        private void FillBatch(ReplayBuffer buffer, ReadOnlySpan<int> slots, IRng rng)
        {
            int inSize = buffer.InputSize, p = buffer.PolicySize, players = buffer.PlayerCount;
            bool wdl = netConfig.ValueHead == ValueHeadKind.Wdl;
            int vs = netConfig.ValueSize;
            float a = Config.ValueQWeight;
            for (int r = 0; r < slots.Length; r++)
            {
                int s = slots[r];
                int sym = symmetry != null && symmetry.Count > 1 ? rng.NextInt(symmetry.Count) : 0;
                var dstIn = new Span<float>(input.Data, r * inSize, inSize);
                if (sym == 0) buffer.InputSpan(s).CopyTo(dstIn);
                else symmetry.TransformInput(sym, buffer.InputSpan(s), dstIn);
                tokenCounts[r] = buffer.TokenCount(s);

                var srcP = buffer.PolicySpan(s);
                var srcM = buffer.MaskSpan(s);
                var dstP = new Span<float>(policy.Data, r * p, p);
                var dstM = new Span<float>(mask.Data, r * p, p);
                dstP.Clear();
                dstM.Clear();
                float w = buffer.Weight(s);
                for (int j = 0; j < p; j++)
                {
                    if (srcM[j] == 0 && srcP[j] == 0f) continue;
                    int t = sym == 0 ? j : symmetry.TransformAction(sym, j);
                    dstP[t] = srcP[j] * w;
                    if (srcM[j] != 0) dstM[t] = 1f;
                }

                var z = buffer.ZSpan(s);
                var q = buffer.QSpan(s);
                var dstV = new Span<float>(value.Data, r * vs, vs);
                if (wdl) WdlTarget(z[0], q[0], a, dstV);
                else
                {
                    for (int j = 0; j < players; j++) dstV[j] = (1f - a) * z[j] + a * q[j];
                }

                if (heads.AuxSize > 0)
                {
                    var src = buffer.AuxSpan(s);
                    if (heads.OpponentPolicyIndex >= 0)
                    {
                        var dst = new Span<float>(aux[heads.OpponentPolicyIndex].Data, r * p, p);
                        dst.Clear();
                        if (buffer.HasOpponentPolicy(s))
                        {
                            for (int j = 0; j < p; j++)
                            {
                                if (src[j] == 0f) continue;
                                dst[sym == 0 ? j : symmetry.TransformAction(sym, j)] = src[j];
                            }
                        }
                    }
                    if (heads.GameIndex >= 0)
                    {
                        int gs = heads.GameSize;
                        var srcG = src.Slice(heads.OpponentPolicySize, gs);
                        var dst = new Span<float>(aux[heads.GameIndex].Data, r * gs, gs);
                        if (sym == 0 || GameAuxSymmetry == null) srcG.CopyTo(dst);
                        else GameAuxSymmetry.Apply(symmetry, sym, srcG, dst);
                    }
                }
            }
        }

        /// <summary>
        /// WDL ヘッドの教師（勝ち・引き分け・負けの確率）を、最終結果 z と探索値 q を qWeight で混ぜて dest に書く。
        /// どちらも [−1, 1] に丸めてから W = max(v, 0)、D = 1 − |v|、L = max(−v, 0) に写す。期待値 W − L は v に一致し、
        /// ±1・0 の結果では従来の one-hot と同じになる。時間切れの僅差（例 z = +0.02）を完勝として学習しないための連続の写像。
        /// </summary>
        public static void WdlTarget(float z, float q, float qWeight, Span<float> dest)
        {
            float zt = Math.Max(-1f, Math.Min(1f, z));
            float qt = Math.Max(-1f, Math.Min(1f, q));
            float a = qWeight;
            dest[0] = (1f - a) * Math.Max(zt, 0f) + a * Math.Max(qt, 0f);
            dest[1] = (1f - a) * (1f - Math.Abs(zt)) + a * (1f - Math.Abs(qt));
            dest[2] = (1f - a) * Math.Max(-zt, 0f) + a * Math.Max(-qt, 0f);
        }

        private void CheckBuffer(ReplayBuffer buffer)
        {
            if (buffer.InputSize != netConfig.Input.Size) throw new ArgumentException("replay input size " + buffer.InputSize + " != network input " + netConfig.Input.Size);
            if (buffer.PolicySize != netConfig.PolicySize) throw new ArgumentException("replay policy size differs from the network");
            if (buffer.AuxSize != heads.AuxSize) throw new ArgumentException("replay aux size " + buffer.AuxSize + " != heads " + heads.AuxSize);
        }

        /// <summary>学習の状態（ネットの重み・最適化手法・EMA）を書き出す。</summary>
        public void WriteState(BinaryWriter w)
        {
            w.Write(Network.Parameters.Count);
            foreach (var prm in Network.Parameters)
            {
                w.Write(prm.Length);
                ReplayBuffer.WriteFloats(w, prm.Value.AsSpan());
            }
            optimizer.WriteState(w);
            w.Write(ema != null);
            ema?.WriteState(w);
        }

        /// <summary><see cref="WriteState"/> で書いた状態を読み込む（同じ構成のネットであること）。</summary>
        public void ReadState(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n != Network.Parameters.Count) throw new InvalidDataException("trainer state: parameter count mismatch");
            foreach (var prm in Network.Parameters)
            {
                if (r.ReadInt32() != prm.Length) throw new InvalidDataException("trainer state: parameter size mismatch " + prm.Name);
                ReplayBuffer.ReadFloats(r, prm.Value.AsSpan());
            }
            optimizer.ReadState(r);
            bool hasEma = r.ReadBoolean();
            if (hasEma != (ema != null)) throw new InvalidDataException("trainer state: EMA setting differs");
            ema?.ReadState(r);
        }
    }

    /// <summary>補助目標を対称性で写す処理（<see cref="IAuxiliaryTargets{TState}.ApplySymmetry"/> を型引数なしで呼ぶため）。</summary>
    internal interface IAuxiliarySymmetry
    {
        void Apply(ISymmetry symmetry, int index, ReadOnlySpan<float> source, Span<float> destination);
    }

    /// <summary><see cref="IAuxiliaryTargets{TState}"/> を <see cref="IAuxiliarySymmetry"/> に包む。</summary>
    internal sealed class AuxiliarySymmetry<TState> : IAuxiliarySymmetry
    {
        private readonly IAuxiliaryTargets<TState> targets;

        public AuxiliarySymmetry(IAuxiliaryTargets<TState> targets)
        {
            this.targets = targets;
        }

        public void Apply(ISymmetry symmetry, int index, ReadOnlySpan<float> source, Span<float> destination)
            => targets.ApplySymmetry(symmetry, index, source, destination);
    }
}
