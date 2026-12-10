using System;
using System.Collections.Generic;
using GameMind.Neural;

namespace GameMind.Training
{
    /// <summary>オフライン学習の方式。</summary>
    public enum OfflineMode
    {
        /// <summary>模倣学習（行動クローニング）：記録された手をそのまま方策の教師にする。価値は最終結果。</summary>
        Imitation,

        /// <summary>
        /// フィルタ付き模倣（filtered BC）：結果が閾値より良かったプレイヤーの手だけを方策の教師にする。価値はすべての局面で学ぶ。
        /// </summary>
        FilteredImitation,

        /// <summary>
        /// Advantage-Weighted Regression（AWR）：方策損失をサンプルごとに exp(A / β) で重み付けする。
        /// A = z − V(s) で、V は学習中のネットの価値（エポックごとに計算し直す）。価値も同時に学ぶ。
        /// </summary>
        AdvantageWeighted,
    }

    /// <summary>オフライン学習の設定。</summary>
    public sealed class OfflineConfig
    {
        /// <summary>方式。</summary>
        public OfflineMode Mode { get; set; } = OfflineMode.AdvantageWeighted;

        /// <summary>手を使うプレイヤーの強さ（rating）の下限（NaN なら下限なし）。強さ別の模倣に使う。</summary>
        public double MinRating { get; set; } = double.NaN;

        /// <summary>強さの上限（NaN なら上限なし）。</summary>
        public double MaxRating { get; set; } = double.NaN;

        /// <summary>FilteredImitation で方策の教師にする結果の下限（これより大きい結果だけ）。</summary>
        public float FilterMinReturn { get; set; }

        /// <summary>AWR の温度 β。</summary>
        public float AwrBeta { get; set; } = 0.5f;

        /// <summary>AWR の重みの上限。</summary>
        public float AwrMaxWeight { get; set; } = 20f;

        /// <summary>エポック数（データを何周するか）。</summary>
        public int Epochs { get; set; } = 10;

        /// <summary>検証用に取り分ける割合（手の一致率を測る）。</summary>
        public float ValidationFraction { get; set; } = 0.1f;

        /// <summary>記録された AI の方策があれば、選んだ手の代わりにそれを教師にする。</summary>
        public bool UseRecordedPolicy { get; set; }

        /// <summary>学習の設定（z / q 混合は使わない）。</summary>
        public TrainerConfig Trainer { get; set; } = new TrainerConfig { ValueQWeight = 0f, WarmupSteps = 50 };
    }

    /// <summary>オフライン学習のデータ（.gmr から作ったサンプル）。</summary>
    public sealed class OfflineDataset
    {
        private OfflineDataset(ReplayBuffer buffer, float[] returnsOfDecider, int games, int decisions, int skipped)
        {
            Buffer = buffer;
            DeciderReturns = returnsOfDecider;
            Games = games;
            Decisions = decisions;
            Skipped = skipped;
        }

        /// <summary>サンプル（方策教師は選んだ手の one-hot か記録された方策、価値は z = q = 結果）。</summary>
        public ReplayBuffer Buffer { get; }

        /// <summary>サンプルごとの、手を選んだプレイヤーの結果（フィルタ用）。</summary>
        public float[] DeciderReturns { get; }

        /// <summary>読み込んだ対局数。</summary>
        public int Games { get; }

        /// <summary>使った意思決定の数。</summary>
        public int Decisions { get; }

        /// <summary>強さのフィルタで除いた意思決定の数。</summary>
        public int Skipped { get; }

        /// <summary>
        /// 対局の列からデータを作る。強さのフィルタ（MinRating / MaxRating）をかけ、補助目標の長さ auxSize を確保する
        /// （相手方策の補助ヘッドがあれば、相手が次に選んだ手を教師にする）。
        /// </summary>
        public static OfflineDataset Build(GmrHeader header, IReadOnlyList<GmrGame> games, OfflineConfig config, TrainingHeads heads)
        {
            config = config ?? new OfflineConfig();
            int pc = header.PlayerCount;
            int total = 0;
            foreach (var g in games) total += g.Decisions.Count;
            var buffer = new ReplayBuffer(Math.Max(1, total), header.Input.Size, header.PolicySize, pc, heads?.AuxSize ?? 0);
            var deciderReturns = new List<float>(total);
            int skipped = 0, used = 0;
            foreach (var g in games)
            {
                for (int k = 0; k < g.Decisions.Count; k++)
                {
                    var d = g.Decisions[k];
                    double rating = g.Rating(d.Player);
                    if (!double.IsNaN(config.MinRating) && !(rating >= config.MinRating)) { skipped++; continue; }
                    if (!double.IsNaN(config.MaxRating) && !(rating <= config.MaxRating)) { skipped++; continue; }
                    int slot = buffer.Add();
                    d.Observation.AsSpan().CopyTo(buffer.InputSpan(slot));
                    buffer.TokenCount(slot) = d.TokenCount;
                    var pol = buffer.PolicySpan(slot);
                    var mask = buffer.MaskSpan(slot);
                    for (int i = 0; i < d.Legal.Length; i++) mask[d.Legal[i]] = 1;
                    if (config.UseRecordedPolicy && d.Policy != null)
                    {
                        for (int i = 0; i < d.Legal.Length; i++) pol[d.Legal[i]] += d.Policy[i];
                    }
                    else
                    {
                        pol[d.Chosen] = 1f;
                    }
                    var z = buffer.ZSpan(slot);
                    var q = buffer.QSpan(slot);
                    for (int j = 0; j < pc; j++) z[j] = q[j] = g.Returns[(d.Player + j) % pc];
                    buffer.Perspective(slot) = d.Player;
                    buffer.Ply(slot) = d.Ply;
                    if (heads != null && heads.OpponentPolicySize > 0)
                    {
                        // 相手方策の教師：この手以降に他のプレイヤーが選んだ最初の手
                        for (int m = k + 1; m < g.Decisions.Count; m++)
                        {
                            var o = g.Decisions[m];
                            if (o.Player == d.Player) continue;
                            if (o.Ply < d.Ply) continue;
                            buffer.AuxSpan(slot)[o.Chosen] = 1f;
                            buffer.HasOpponentPolicy(slot) = true;
                            break;
                        }
                        if (!buffer.HasOpponentPolicy(slot))
                        {
                            // 同時手番：同じ手数で前に記録された相手の手
                            for (int m = k - 1; m >= 0 && g.Decisions[m].Ply == d.Ply; m--)
                            {
                                if (g.Decisions[m].Player == d.Player) continue;
                                buffer.AuxSpan(slot)[g.Decisions[m].Chosen] = 1f;
                                buffer.HasOpponentPolicy(slot) = true;
                                break;
                            }
                        }
                    }
                    deciderReturns.Add(g.Returns[d.Player]);
                    used++;
                }
            }
            return new OfflineDataset(buffer, deciderReturns.ToArray(), games.Count, used, skipped);
        }
    }

    /// <summary>オフライン学習の結果。</summary>
    public sealed class OfflineReport
    {
        /// <summary>学習ステップ数。</summary>
        public int Steps { get; set; }

        /// <summary>学習に使ったサンプル数。</summary>
        public int TrainSamples { get; set; }

        /// <summary>検証用のサンプル数。</summary>
        public int ValidationSamples { get; set; }

        /// <summary>方策の教師にした（重みが 0 でない）サンプルの割合。</summary>
        public double PolicyFraction { get; set; }

        /// <summary>検証データで、ネットの最大確率の手が記録された手と一致した割合。</summary>
        public double ValidationAccuracy { get; set; }

        /// <summary>最後の損失。</summary>
        public float FinalLoss { get; set; }

        /// <summary>エポックごとの要約。</summary>
        public List<string> Log { get; } = new List<string>();
    }

    /// <summary>
    /// プレイログからの模倣学習・オフライン強化学習。できたネットは自己対戦学習の初期値に使える（<see cref="AlphaZeroPipeline{TState,TAction}"/> の initial）。
    /// </summary>
    public static class OfflineTrainer
    {
        /// <summary>
        /// network をデータで学習する（その場で更新し、最後に EMA の重みを network に書く）。
        /// </summary>
        /// <param name="network">学習するネット。</param>
        /// <param name="data">学習データ。</param>
        /// <param name="config">学習の設定。</param>
        /// <param name="symmetry">盤の対称性（水増しに使う）。</param>
        /// <param name="seed">乱数のシード。</param>
        /// <param name="log">エポックごとの記録の出力先。</param>
        /// <param name="progress">ステップごとの進み具合の通知（全エポック通しての数。null なら呼ばない）。</param>
        public static OfflineReport Train(Network network, OfflineDataset data, OfflineConfig config, ISymmetry symmetry, ulong seed, Action<string> log = null, ProgressCallback progress = null)
        {
            config = config ?? new OfflineConfig();
            var report = new OfflineReport();
            var buffer = data.Buffer;
            int n = buffer.Count;
            if (n == 0) throw new InvalidOperationException("no training samples (check the rating filter)");
            var rng = new Xoshiro256(seed);

            // 検証用に取り分ける（並びをシャッフルして末尾）
            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;
            rng.Shuffle(order.AsSpan());
            int nVal = (int)Math.Min(n - 1, Math.Floor(n * config.ValidationFraction));
            int nTrain = n - nVal;
            report.TrainSamples = nTrain;
            report.ValidationSamples = nVal;
            var train = new int[nTrain];
            Array.Copy(order, 0, train, 0, nTrain);
            var val = new int[nVal];
            Array.Copy(order, nTrain, val, 0, nVal);

            // 方式ごとの方策の重み
            var weights = new float[n];
            for (int i = 0; i < n; i++) weights[i] = 1f;
            if (config.Mode == OfflineMode.FilteredImitation)
            {
                for (int i = 0; i < n; i++) weights[i] = data.DeciderReturns[i] > config.FilterMinReturn ? 1f : 0f;
            }
            ApplyWeights(buffer, weights);

            var tc = config.Trainer ?? new TrainerConfig();
            int batch = Math.Max(1, Math.Min(tc.BatchSize, nTrain));
            int stepsPerEpoch = Math.Max(1, nTrain / batch);
            if (tc.TotalSteps <= 0) tc.TotalSteps = stepsPerEpoch * Math.Max(1, config.Epochs);
            var trainer = new NetworkTrainer(network, tc, symmetry);
            var slots = new int[batch];
            long totalSteps = (long)stepsPerEpoch * Math.Max(1, config.Epochs);
            progress?.Invoke(0, totalSteps);
            for (int epoch = 0; epoch < Math.Max(1, config.Epochs); epoch++)
            {
                if (config.Mode == OfflineMode.AdvantageWeighted)
                {
                    var tmp = trainer.CreateInferenceNetwork();
                    ComputeAwrWeights(tmp, buffer, data, config, weights);
                    ApplyWeights(buffer, weights);
                }
                rng.Shuffle(train.AsSpan());
                for (int s = 0; s < stepsPerEpoch; s++)
                {
                    for (int b = 0; b < batch; b++) slots[b] = train[(s * batch + b) % nTrain];
                    var l = trainer.TrainOn(buffer, slots, rng);
                    report.FinalLoss = l.Total;
                    report.Steps++;
                    progress?.Invoke(report.Steps, totalSteps);
                }
                var infer = trainer.CreateInferenceNetwork();
                double acc = nVal > 0 ? Metrics.Top1Agreement(infer, buffer, val) : double.NaN;
                string line = $"epoch {epoch + 1}: loss {report.FinalLoss:F3} (p {trainer.LastLoss.Policy:F3} v {trainer.LastLoss.Value:F3}), validation top-1 {acc:P1}";
                report.Log.Add(line);
                log?.Invoke(line);
                report.ValidationAccuracy = acc;
            }
            double nonZero = 0;
            for (int i = 0; i < n; i++) if (weights[i] > 0f) nonZero++;
            report.PolicyFraction = nonZero / n;
            trainer.CopyInferenceWeightsTo(network);
            return report;
        }

        private static void ApplyWeights(ReplayBuffer buffer, float[] weights)
        {
            for (int i = 0; i < buffer.Count; i++) buffer.Weight(i) = weights[i];
        }

        /// <summary>AWR の重み exp((z − V) / β)（上限つき、平均が 1 になるよう正規化）を計算する。</summary>
        private static void ComputeAwrWeights(Network net, ReplayBuffer buffer, OfflineDataset data, OfflineConfig config, float[] weights)
        {
            int n = buffer.Count;
            var values = Metrics.PredictValues(net, buffer);
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                double a = buffer.ZSpan(i)[0] - values[i];
                double w = Math.Min(config.AwrMaxWeight, Math.Exp(a / Math.Max(1e-3, config.AwrBeta)));
                weights[i] = (float)w;
                sum += w;
            }
            float scale = sum > 0 ? (float)(n / sum) : 1f;
            for (int i = 0; i < n; i++) weights[i] *= scale;
        }
    }

    /// <summary>ネットの評価の補助（手の一致率・価値の予測）。</summary>
    public static class Metrics
    {
        /// <summary>
        /// サンプル slots で、ネットの方策の最大の手（合法手の中）が教師の方策の最大の手と一致した割合。
        /// </summary>
        public static double Top1Agreement(Network net, ReplayBuffer buffer, IReadOnlyList<int> slots)
        {
            if (slots.Count == 0) return double.NaN;
            int match = 0;
            ForEachOutput(net, buffer, slots, (slot, logits, value) =>
            {
                var mask = buffer.MaskSpan(slot);
                var target = buffer.PolicySpan(slot);
                int bestNet = -1, bestT = -1;
                for (int j = 0; j < mask.Length; j++)
                {
                    if (mask[j] == 0) continue;
                    if (bestNet < 0 || logits[j] > logits[bestNet]) bestNet = j;
                    if (bestT < 0 || target[j] > target[bestT]) bestT = j;
                }
                if (bestNet == bestT) match++;
            });
            return (double)match / slots.Count;
        }

        /// <summary>
        /// 2 つのネットの方策の最大の手（合法手の中）が一致した割合（蒸留の評価）。
        /// </summary>
        public static double Top1Agreement(Network a, Network b, ReplayBuffer buffer, IReadOnlyList<int> slots)
        {
            if (slots.Count == 0) return double.NaN;
            var bestA = new int[buffer.Capacity];
            ForEachOutput(a, buffer, slots, (slot, logits, value) => bestA[slot] = ArgMax(logits, buffer.MaskSpan(slot)));
            int match = 0;
            ForEachOutput(b, buffer, slots, (slot, logits, value) => { if (ArgMax(logits, buffer.MaskSpan(slot)) == bestA[slot]) match++; });
            return (double)match / slots.Count;
        }

        /// <summary>全サンプルの価値（視点のプレイヤーから見た値。WDL なら W − L）を予測する。</summary>
        public static float[] PredictValues(Network net, ReplayBuffer buffer)
        {
            var all = new int[buffer.Count];
            for (int i = 0; i < all.Length; i++) all[i] = i;
            var v = new float[buffer.Count];
            ForEachOutput(net, buffer, all, (slot, logits, value) => v[slot] = value);
            return v;
        }

        private static int ArgMax(ReadOnlySpan<float> logits, ReadOnlySpan<byte> mask)
        {
            int best = -1;
            for (int j = 0; j < mask.Length; j++)
            {
                if (mask[j] == 0) continue;
                if (best < 0 || logits[j] > logits[best]) best = j;
            }
            return best;
        }

        /// <summary>出力を受け取るコールバック（サンプルの番号・方策のロジット・視点の価値）。</summary>
        public delegate void OutputCallback(int slot, ReadOnlySpan<float> logits, float value);

        /// <summary>サンプルを 64 件ずつ推論してコールバックに渡す。</summary>
        public static void ForEachOutput(Network net, ReplayBuffer buffer, IReadOnlyList<int> slots, OutputCallback callback)
        {
            const int chunk = 64;
            var cfg = net.Config;
            int inSize = buffer.InputSize, p = cfg.PolicySize;
            var input = new Tensor(chunk, inSize);
            var tokens = new int[chunk];
            var tape = new Tape(false);
            var output = net.CreateOutput();
            bool tr = cfg.Kind == NetworkKind.Transformer;
            for (int start = 0; start < slots.Count; start += chunk)
            {
                int m = Math.Min(chunk, slots.Count - start);
                for (int i = 0; i < m; i++)
                {
                    buffer.InputSpan(slots[start + i]).CopyTo(new Span<float>(input.Data, i * inSize, inSize));
                    tokens[i] = buffer.TokenCount(slots[start + i]);
                }
                tape.Reset();
                net.Forward(tape, tape.TakeRows(input, m), tr ? tokens : null, output);
                for (int i = 0; i < m; i++)
                {
                    float value;
                    if (cfg.ValueHead == ValueHeadKind.Wdl)
                    {
                        float a = output.Value.Data[i * 3], b = output.Value.Data[i * 3 + 1], c = output.Value.Data[i * 3 + 2];
                        float mx = Math.Max(a, Math.Max(b, c));
                        float ea = MathF.Exp(a - mx), eb = MathF.Exp(b - mx), ec = MathF.Exp(c - mx);
                        value = (ea - ec) / (ea + eb + ec);
                    }
                    else value = output.Value.Data[i * cfg.ValueSize];
                    callback(slots[start + i], new ReadOnlySpan<float>(output.Policy.Data, i * p, p), value);
                }
            }
        }
    }
}
