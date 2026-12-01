using System;

namespace GameMind.Neural
{
    /// <summary>
    /// 1 バッチ分の教師。テンソルは呼び出し側が持ち、使い回してよい（勾配は不要）。
    /// </summary>
    public sealed class TrainingTargets
    {
        public TrainingTargets(int auxCount)
        {
            Aux = new Tensor[auxCount];
        }

        /// <summary>方策の教師 [N, PolicySize]（探索の訪問分布などの確率。合計 1）。</summary>
        public Tensor Policy { get; set; }

        /// <summary>合法手マスク [N, PolicySize]（1 = 合法）。null ならマスクなし。</summary>
        public Tensor PolicyMask { get; set; }

        /// <summary>価値の教師：WDL なら [N, 3] の確率（勝ち・引分・負け）、席相対なら [N, PlayerCount] の値。</summary>
        public Tensor Value { get; set; }

        /// <summary>補助ヘッドの教師（null の要素はそのヘッドの損失を計算しない）。</summary>
        public Tensor[] Aux { get; }

        /// <summary>方策損失の重み。</summary>
        public float PolicyWeight { get; set; } = 1f;

        /// <summary>価値損失の重み。</summary>
        public float ValueWeight { get; set; } = 1f;
    }

    /// <summary>損失の内訳（記録・表示用）。</summary>
    public sealed class LossBreakdown
    {
        public LossBreakdown(int auxCount)
        {
            Aux = new float[auxCount];
        }

        public float Total { get; internal set; }
        public float Policy { get; internal set; }
        public float Value { get; internal set; }
        public float[] Aux { get; }
    }

    /// <summary>方策・価値・補助ヘッドの損失をまとめて作る。</summary>
    public static class Losses
    {
        /// <summary>
        /// 方策（ソフト教師、合法手マスク付きの交差エントロピー）＋価値（WDL は交差エントロピー、席相対は MSE）＋補助ヘッド（設定の重み）の合計。
        /// 戻り値の要素数 1 のテンソルから <see cref="Tape.Backward"/> する。
        /// </summary>
        public static Tensor Compute(Tape tape, NetworkConfig config, NetworkOutput output, TrainingTargets targets, LossBreakdown breakdown = null)
        {
            if (targets.Policy == null || targets.Value == null) throw new ArgumentException("Policy and Value targets are required");
            var policy = tape.SoftmaxCrossEntropy(output.Policy, targets.Policy, targets.PolicyMask);
            var value = config.ValueHead == ValueHeadKind.Wdl
                ? tape.SoftmaxCrossEntropy(output.Value, targets.Value)
                : tape.MeanSquaredError(output.Value, targets.Value);
            var total = tape.Scale(policy, targets.PolicyWeight);
            total = tape.AddScaled(total, value, targets.ValueWeight);
            if (breakdown != null)
            {
                breakdown.Policy = policy.Data[0];
                breakdown.Value = value.Data[0];
            }
            for (int i = 0; i < config.AuxHeads.Count; i++)
            {
                var t = targets.Aux[i];
                if (t == null) continue;
                var head = config.AuxHeads[i];
                var l = AuxLoss(tape, head.Kind, output.Aux[i], t);
                total = tape.AddScaled(total, l, head.LossWeight);
                if (breakdown != null) breakdown.Aux[i] = l.Data[0];
            }
            if (breakdown != null) breakdown.Total = total.Data[0];
            return total;
        }

        private static Tensor AuxLoss(Tape tape, AuxTargetKind kind, Tensor prediction, Tensor target)
        {
            switch (kind)
            {
                case AuxTargetKind.Categorical: return tape.SoftmaxCrossEntropy(prediction, target);
                case AuxTargetKind.Binary: return tape.BinaryCrossEntropy(prediction, target);
                default: return tape.MeanSquaredError(prediction, target);
            }
        }

        /// <summary>
        /// 蒸留の損失：生徒の出力を教師の出力（推論済み、同じ構成のヘッド）に合わせる。
        /// 方策は温度 T のソフトマックス同士の交差エントロピー × T²（合法手マスク付き）、価値は WDL なら教師の確率への交差エントロピー、
        /// 席相対なら MSE、補助ヘッドは種類ごとの損失（重みは生徒の設定）。学習ループは M4 で使う。
        /// </summary>
        /// <param name="tape">生徒の学習テープ。</param>
        /// <param name="studentConfig">生徒の構成（方策サイズ・価値形式・補助ヘッドが教師と同じであること）。</param>
        /// <param name="student">生徒の出力（tape 上で計算したもの）。</param>
        /// <param name="teacher">教師の出力（別の推論テープで計算したもの）。</param>
        /// <param name="policyMask">合法手マスク [N, PolicySize]（null ならマスクなし）。</param>
        /// <param name="temperature">方策の温度。</param>
        /// <param name="valueWeight">価値損失の重み。</param>
        public static Tensor Distillation(Tape tape, NetworkConfig studentConfig, NetworkOutput student, NetworkOutput teacher, Tensor policyMask,
            float temperature = 1f, float valueWeight = 1f)
        {
            if (temperature <= 0f) throw new ArgumentOutOfRangeException(nameof(temperature));
            if (student.Policy.Length != teacher.Policy.Length || student.Value.Length != teacher.Value.Length)
                throw new ArgumentException("teacher and student heads differ in shape");
            float invT = 1f / temperature;
            var policyTarget = tape.New(teacher.Policy.Rows, teacher.Policy.Cols);
            SoftmaxRows(teacher.Policy, policyMask, invT, policyTarget);
            var scaled = temperature == 1f ? student.Policy : tape.Scale(student.Policy, invT);
            var total = tape.Scale(tape.SoftmaxCrossEntropy(scaled, policyTarget, policyMask), temperature * temperature);

            Tensor valueLoss;
            if (studentConfig.ValueHead == ValueHeadKind.Wdl)
            {
                var vt = tape.New(teacher.Value.Rows, teacher.Value.Cols);
                SoftmaxRows(teacher.Value, null, 1f, vt);
                valueLoss = tape.SoftmaxCrossEntropy(student.Value, vt);
            }
            else
            {
                var vt = tape.New(teacher.Value.Rows, teacher.Value.Cols);
                Array.Copy(teacher.Value.Data, vt.Data, vt.Length);
                valueLoss = tape.MeanSquaredError(student.Value, vt);
            }
            total = tape.AddScaled(total, valueLoss, valueWeight);

            for (int i = 0; i < studentConfig.AuxHeads.Count; i++)
            {
                var head = studentConfig.AuxHeads[i];
                var tOut = teacher.Aux[i];
                var target = tape.New(tOut.Rows, tOut.Cols);
                switch (head.Kind)
                {
                    case AuxTargetKind.Categorical: SoftmaxRows(tOut, null, 1f, target); break;
                    case AuxTargetKind.Binary:
                        for (int j = 0; j < target.Length; j++) target.Data[j] = 1f / (1f + MathF.Exp(-tOut.Data[j]));
                        break;
                    default: Array.Copy(tOut.Data, target.Data, target.Length); break;
                }
                total = tape.AddScaled(total, AuxLoss(tape, head.Kind, student.Aux[i], target), head.LossWeight);
            }
            return total;
        }

        /// <summary>logits の各行を（マスクと逆温度つきで）ソフトマックスして dst に書く。</summary>
        public static void SoftmaxRows(Tensor logits, Tensor mask, float inverseTemperature, Tensor dst)
        {
            int a = logits.Cols, n = logits.Rows;
            float[] z = logits.Data, p = dst.Data;
            float[] m = mask?.Data;
            for (int i = 0; i < n; i++)
            {
                int o = i * a;
                float max = float.NegativeInfinity;
                for (int j = 0; j < a; j++) if ((m == null || m[o + j] != 0f) && z[o + j] * inverseTemperature > max) max = z[o + j] * inverseTemperature;
                float sum = 0f;
                for (int j = 0; j < a; j++)
                {
                    float e = (m == null || m[o + j] != 0f) ? MathF.Exp(z[o + j] * inverseTemperature - max) : 0f;
                    p[o + j] = e;
                    sum += e;
                }
                float inv = sum > 0f ? 1f / sum : 0f;
                for (int j = 0; j < a; j++) p[o + j] *= inv;
            }
        }
    }
}
