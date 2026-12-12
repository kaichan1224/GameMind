using System;
using System.Collections.Generic;

namespace GameMind.Balance
{
    /// <summary>バランスの集計に使う統計の道具（区間推定・Bradley–Terry・ナッシュ均衡・相性の分解）。</summary>
    public static class BalanceMath
    {
        /// <summary>結果 [-1, 1] を得点 [0, 1] にする。</summary>
        public static float Score(float value) => Math.Max(0f, Math.Min(1f, (value + 1f) * 0.5f));

        /// <summary>結果 [-1, 1] を得点 [0, 1] にする。</summary>
        public static double Score(double value) => Math.Max(0.0, Math.Min(1.0, (value + 1.0) * 0.5));

        /// <summary>
        /// 割合 p（n 件）の Wilson の 95% 区間。得点の平均（引き分け 0.5 を含む）にも近似として使う。n が 0 なら [0, 1]。
        /// </summary>
        public static void Wilson(double p, int n, out double low, out double high, double z = 1.96)
        {
            if (n <= 0)
            {
                low = 0;
                high = 1;
                return;
            }
            p = Math.Max(0, Math.Min(1, p));
            double z2 = z * z;
            double d = 1 + z2 / n;
            double c = (p + z2 / (2 * n)) / d;
            double h = z * Math.Sqrt(p * (1 - p) / n + z2 / (4.0 * n * n)) / d;
            low = Math.Max(0, c - h);
            high = Math.Min(1, c + h);
        }

        /// <summary>
        /// Bradley–Terry の強さ（Elo の尺度、平均 0）。wins[a, b] は a が b から得た得点の合計、games[a, b] は対戦数。
        /// どの選択肢にも仮想の相手との 1 試合（0.5 点）を足して、全勝・全敗でも有限にする。
        /// </summary>
        public static double[] BradleyTerry(double[,] wins, double[,] games, int iterations = 200)
        {
            int k = wins.GetLength(0);
            var pi = new double[k];
            for (int i = 0; i < k; i++) pi[i] = 1;
            var next = new double[k];
            for (int it = 0; it < iterations; it++)
            {
                for (int a = 0; a < k; a++)
                {
                    double w = 0.5, denom = 1.0 / (pi[a] + 1.0); // 仮想の相手（強さ 1）との 1 試合
                    for (int b = 0; b < k; b++)
                    {
                        if (a == b || games[a, b] <= 0) continue;
                        w += wins[a, b];
                        denom += games[a, b] / (pi[a] + pi[b]);
                    }
                    next[a] = Math.Max(1e-9, w / denom);
                }
                double logMean = 0;
                for (int a = 0; a < k; a++) logMean += Math.Log(next[a]);
                logMean /= Math.Max(1, k);
                double scale = Math.Exp(-logMean);
                for (int a = 0; a < k; a++) pi[a] = next[a] * scale;
            }
            var elo = new double[k];
            for (int a = 0; a < k; a++) elo[a] = 400.0 * Math.Log10(pi[a]);
            return elo;
        }

        /// <summary>
        /// 2 人零和の行列ゲーム（行の利得 payoff[a, b]、列の利得はその符号反転）のナッシュ均衡の行の混合戦略を、Regret Matching⁺ の平均戦略で近似する。
        /// </summary>
        public static double[] Nash(double[,] payoff, int iterations = 4000)
        {
            int k = payoff.GetLength(0), m = payoff.GetLength(1);
            var rr = new double[k];
            var rc = new double[m];
            var sr = new double[k];
            var sc = new double[m];
            var avg = new double[k];
            var ur = new double[k];
            var uc = new double[m];
            for (int it = 0; it < iterations; it++)
            {
                Strategy(rr, sr);
                Strategy(rc, sc);
                double vr = 0;
                for (int a = 0; a < k; a++)
                {
                    double u = 0;
                    for (int b = 0; b < m; b++) u += payoff[a, b] * sc[b];
                    ur[a] = u;
                    vr += sr[a] * u;
                }
                double vc = 0;
                for (int b = 0; b < m; b++)
                {
                    double u = 0;
                    for (int a = 0; a < k; a++) u -= payoff[a, b] * sr[a];
                    uc[b] = u;
                    vc += sc[b] * u;
                }
                for (int a = 0; a < k; a++) rr[a] = Math.Max(0, rr[a] + ur[a] - vr);
                for (int b = 0; b < m; b++) rc[b] = Math.Max(0, rc[b] + uc[b] - vc);
                double w = it + 1; // 線形重み
                for (int a = 0; a < k; a++) avg[a] += w * sr[a];
            }
            double total = 0;
            for (int a = 0; a < k; a++) total += avg[a];
            for (int a = 0; a < k; a++) avg[a] = total > 0 ? avg[a] / total : 1.0 / k;
            return avg;
        }

        private static void Strategy(double[] regret, double[] strategy)
        {
            double sum = 0;
            for (int i = 0; i < regret.Length; i++) sum += regret[i];
            for (int i = 0; i < regret.Length; i++) strategy[i] = sum > 0 ? regret[i] / sum : 1.0 / regret.Length;
        }

        /// <summary>
        /// 相性の行列（反対称化した利得 A）を「強さの差」（推移的な成分 r_a − r_b）と「じゃんけん的な循環」に分け、
        /// 循環の割合 ‖C‖² / ‖A‖²（0〜1）を返す。0 なら強さだけで決まり、1 に近いほど相性で回る（Balduzzi ら、Spinning Tops）。
        /// </summary>
        public static double CyclicShare(double[,] payoff)
        {
            int k = payoff.GetLength(0);
            if (k < 3) return 0;
            var a = new double[k, k];
            for (int i = 0; i < k; i++)
                for (int j = 0; j < k; j++) a[i, j] = 0.5 * (payoff[i, j] - payoff[j, i]);
            var r = new double[k];
            for (int i = 0; i < k; i++)
            {
                double s = 0;
                for (int j = 0; j < k; j++) s += a[i, j];
                r[i] = s / k;
            }
            double total = 0, cyc = 0;
            for (int i = 0; i < k; i++)
            {
                for (int j = 0; j < k; j++)
                {
                    double c = a[i, j] - (r[i] - r[j]);
                    total += a[i, j] * a[i, j];
                    cyc += c * c;
                }
            }
            return total > 1e-12 ? cyc / total : 0;
        }

        /// <summary>分布の正規化エントロピー（0〜1。一様なら 1）。</summary>
        public static double NormalizedEntropy(IReadOnlyList<double> p)
        {
            if (p.Count < 2) return 0;
            double h = 0;
            for (int i = 0; i < p.Count; i++) if (p[i] > 0) h -= p[i] * Math.Log(p[i]);
            return h / Math.Log(p.Count);
        }

        /// <summary>平均と標準偏差。</summary>
        public static void MeanStd(IReadOnlyList<double> xs, out double mean, out double std)
        {
            mean = 0;
            std = 0;
            if (xs.Count == 0) return;
            for (int i = 0; i < xs.Count; i++) mean += xs[i];
            mean /= xs.Count;
            double v = 0;
            for (int i = 0; i < xs.Count; i++) v += (xs[i] - mean) * (xs[i] - mean);
            std = xs.Count > 1 ? Math.Sqrt(v / (xs.Count - 1)) : 0;
        }
    }
}
