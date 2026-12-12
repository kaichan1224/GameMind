using System;
using System.Collections.Generic;
using GameMind.Neural;

namespace GameMind.Training
{
    /// <summary>勝率予測の較正表の 1 行（予測した勝率の区間ごとの、実際の勝率）。</summary>
    public sealed class CalibrationBin
    {
        /// <summary>区間の下端（0〜1）。</summary>
        public double Low { get; internal set; }

        /// <summary>区間の上端（0〜1）。</summary>
        public double High { get; internal set; }

        /// <summary>区間に入った局面の数。</summary>
        public int Count { get; internal set; }

        /// <summary>区間の局面の、予測した勝率の平均。</summary>
        public double Predicted { get; internal set; }

        /// <summary>区間の局面の、実際の結果（勝ち 1・引き分け 0.5・負け 0）の平均。</summary>
        public double Actual { get; internal set; }
    }

    /// <summary>対局の進み具合（序盤・中盤・終盤）ごとの精度。</summary>
    public sealed class PhaseAccuracy
    {
        /// <summary>区間の名前（"opening" / "middle" / "endgame"）。</summary>
        public string Phase { get; internal set; }

        /// <summary>局面の数。</summary>
        public int Count { get; internal set; }

        /// <summary>方策の最大の手が教師の手と一致した割合。</summary>
        public double PolicyTop1 { get; internal set; }

        /// <summary>勝敗を当てた割合（引き分けを除く）。</summary>
        public double WinnerAccuracy { get; internal set; }

        /// <summary>Brier スコア（勝率予測の二乗誤差。0 が最良、常に 50% と答えると 0.25）。</summary>
        public double Brier { get; internal set; }
    }

    /// <summary>
    /// 検証用の対局（.gmr）に対するネットの精度。方策は「教師の手（記録された手）とどれだけ一致するか」、
    /// 価値は「予測した勝率が実際の結果とどれだけ合うか（較正）」で測る。
    /// </summary>
    public sealed class ModelAccuracyReport
    {
        /// <summary>局面の数。</summary>
        public int Samples { get; internal set; }

        /// <summary>対局の数。</summary>
        public int Games { get; internal set; }

        /// <summary>方策の最大の手が教師の手と一致した割合。</summary>
        public double PolicyTop1 { get; internal set; }

        /// <summary>教師の手が方策の上位 3 手に入った割合。</summary>
        public double PolicyTop3 { get; internal set; }

        /// <summary>教師の分布に対する方策の交差エントロピー（自然対数、小さいほど良い）。</summary>
        public double PolicyCrossEntropy { get; internal set; }

        /// <summary>勝敗を当てた割合（予測した勝率が 50% を超えた側が勝ったか。引き分けを除く）。</summary>
        public double WinnerAccuracy { get; internal set; }

        /// <summary>Brier スコア（0 が最良、常に 50% と答えると 0.25）。</summary>
        public double Brier { get; internal set; }

        /// <summary>期待較正誤差（ECE：区間ごとの |予測 − 実際| を局面数で重み付けした平均）。</summary>
        public double CalibrationError { get; internal set; }

        /// <summary>較正表（10 区間）。</summary>
        public IReadOnlyList<CalibrationBin> Calibration { get; internal set; }

        /// <summary>序盤・中盤・終盤ごとの精度（対局の長さを 3 等分）。</summary>
        public IReadOnlyList<PhaseAccuracy> Phases { get; internal set; }

        /// <summary>JSON にする（CLI・ダッシュボード用）。</summary>
        public JsonValue ToJson()
        {
            var o = JsonValue.NewObject();
            o.Set("samples", Samples);
            o.Set("games", Games);
            o.Set("policyTop1", Round(PolicyTop1));
            o.Set("policyTop3", Round(PolicyTop3));
            o.Set("policyCrossEntropy", Round(PolicyCrossEntropy));
            o.Set("winnerAccuracy", Round(WinnerAccuracy));
            o.Set("brier", Round(Brier));
            o.Set("calibrationError", Round(CalibrationError));
            var cal = JsonValue.NewArray();
            foreach (var b in Calibration)
            {
                var x = JsonValue.NewObject();
                x.Set("low", b.Low);
                x.Set("high", b.High);
                x.Set("count", b.Count);
                x.Set("predicted", Round(b.Predicted));
                x.Set("actual", Round(b.Actual));
                cal.Add(x);
            }
            o.Set("calibration", cal);
            var ph = JsonValue.NewArray();
            foreach (var p in Phases)
            {
                var x = JsonValue.NewObject();
                x.Set("phase", p.Phase);
                x.Set("count", p.Count);
                x.Set("policyTop1", Round(p.PolicyTop1));
                x.Set("winnerAccuracy", Round(p.WinnerAccuracy));
                x.Set("brier", Round(p.Brier));
                ph.Add(x);
            }
            o.Set("phases", ph);
            return o;
        }

        private static double Round(double v) => double.IsNaN(v) ? 0 : Math.Round(v, 4);

        public override string ToString() =>
            $"policy top-1 {PolicyTop1:P1}, top-3 {PolicyTop3:P1}, CE {PolicyCrossEntropy:F3}; value winner {WinnerAccuracy:P1}, Brier {Brier:F3}, ECE {CalibrationError:F3} ({Samples} positions, {Games} games)";
    }

    /// <summary>ネットの精度を検証用の対局で測る。</summary>
    public static class ModelAccuracy
    {
        /// <summary>
        /// 対局の列 games（<see cref="GmrFormat.ReadAll(string, out GmrHeader)"/> で読んだもの）でネット net の精度を測る。
        /// 方策の教師は記録された方策（あれば）か選んだ手、価値の教師はその手を選んだプレイヤーの最終結果。
        /// </summary>
        public static ModelAccuracyReport Evaluate(Network net, GmrHeader header, IReadOnlyList<GmrGame> games)
        {
            if (net == null) throw new ArgumentNullException(nameof(net));
            if (header == null) throw new ArgumentNullException(nameof(header));
            var data = OfflineDataset.Build(header, games, new OfflineConfig { UseRecordedPolicy = true }, null);
            var buffer = data.Buffer;
            int n = buffer.Count;

            // 局面ごとの対局の長さ（序盤・中盤・終盤の区分に使う）
            var length = new int[n];
            int slot = 0;
            foreach (var g in games)
            {
                int maxPly = 0;
                foreach (var d in g.Decisions) maxPly = Math.Max(maxPly, d.Ply);
                for (int k = 0; k < g.Decisions.Count && slot < n; k++) length[slot++] = maxPly + 1;
            }

            const int bins = 10;
            var binCount = new int[bins];
            var binPred = new double[bins];
            var binActual = new double[bins];
            var phCount = new int[3];
            var phPolicy = new int[3];
            var phTop1 = new int[3];
            var phDecided = new int[3];
            var phWinner = new int[3];
            var phBrier = new double[3];
            int top1 = 0, top3 = 0, policyCount = 0, decided = 0, winner = 0;
            double ce = 0, brier = 0;

            var all = new int[n];
            for (int i = 0; i < n; i++) all[i] = i;
            Metrics.ForEachOutput(net, buffer, all, (s, logits, value) =>
            {
                var mask = buffer.MaskSpan(s);
                var target = buffer.PolicySpan(s);
                // 合法手の中でソフトマックス
                float mx = float.NegativeInfinity;
                int bestT = -1;
                for (int j = 0; j < mask.Length; j++)
                {
                    if (mask[j] == 0) continue;
                    if (logits[j] > mx) mx = logits[j];
                    if (bestT < 0 || target[j] > target[bestT]) bestT = j;
                }
                // 合法手がない・方策の教師が空の局面は方策の指標から除く（価値の指標には数える）
                bool hasPolicy = bestT >= 0 && target[bestT] > 0;
                bool hit1 = false;
                if (hasPolicy)
                {
                    double z = 0;
                    for (int j = 0; j < mask.Length; j++) if (mask[j] != 0) z += Math.Exp(logits[j] - mx);
                    double logZ = Math.Log(z) + mx;
                    double tsum = 0, cross = 0;
                    int rank = 0;
                    for (int j = 0; j < mask.Length; j++)
                    {
                        if (mask[j] == 0) continue;
                        if (logits[j] > logits[bestT]) rank++;
                        if (target[j] > 0) { tsum += target[j]; cross -= target[j] * (logits[j] - logZ); }
                    }
                    ce += cross / tsum;
                    policyCount++;
                    hit1 = rank == 0;
                    if (hit1) top1++;
                    if (rank < 3) top3++;
                }

                double p = Math.Max(0, Math.Min(1, (value + 1) * 0.5));
                double outcome = (buffer.ZSpan(s)[0] + 1) * 0.5;
                double err = (p - outcome) * (p - outcome);
                brier += err;
                int b = Math.Min(bins - 1, (int)(p * bins));
                binCount[b]++;
                binPred[b] += p;
                binActual[b] += outcome;
                bool isDecided = Math.Abs(outcome - 0.5) > 1e-6;
                bool right = isDecided && (p > 0.5) == (outcome > 0.5);
                if (isDecided) { decided++; if (right) winner++; }

                int phase = Math.Min(2, buffer.Ply(s) * 3 / Math.Max(1, length[s]));
                phCount[phase]++;
                if (hasPolicy) phPolicy[phase]++;
                if (hit1) phTop1[phase]++;
                if (isDecided) { phDecided[phase]++; if (right) phWinner[phase]++; }
                phBrier[phase] += err;
            });

            var cal = new List<CalibrationBin>();
            double ece = 0;
            for (int b = 0; b < bins; b++)
            {
                var bin = new CalibrationBin { Low = b / (double)bins, High = (b + 1) / (double)bins, Count = binCount[b] };
                if (binCount[b] > 0)
                {
                    bin.Predicted = binPred[b] / binCount[b];
                    bin.Actual = binActual[b] / binCount[b];
                    ece += binCount[b] * Math.Abs(bin.Predicted - bin.Actual);
                }
                cal.Add(bin);
            }
            string[] names = { "opening", "middle", "endgame" };
            var phases = new List<PhaseAccuracy>();
            for (int k = 0; k < 3; k++)
            {
                phases.Add(new PhaseAccuracy
                {
                    Phase = names[k],
                    Count = phCount[k],
                    PolicyTop1 = phPolicy[k] > 0 ? phTop1[k] / (double)phPolicy[k] : double.NaN,
                    WinnerAccuracy = phDecided[k] > 0 ? phWinner[k] / (double)phDecided[k] : double.NaN,
                    Brier = phCount[k] > 0 ? phBrier[k] / phCount[k] : double.NaN,
                });
            }
            return new ModelAccuracyReport
            {
                Samples = n,
                Games = games.Count,
                PolicyTop1 = policyCount > 0 ? top1 / (double)policyCount : double.NaN,
                PolicyTop3 = policyCount > 0 ? top3 / (double)policyCount : double.NaN,
                PolicyCrossEntropy = policyCount > 0 ? ce / policyCount : double.NaN,
                WinnerAccuracy = decided > 0 ? winner / (double)decided : double.NaN,
                Brier = n > 0 ? brier / n : double.NaN,
                CalibrationError = n > 0 ? ece / n : double.NaN,
                Calibration = cal,
                Phases = phases,
            };
        }
    }
}
