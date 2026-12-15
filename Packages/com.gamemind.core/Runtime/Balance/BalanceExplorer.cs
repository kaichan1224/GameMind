using System;
using System.Collections.Generic;
using GameMind.Explainability;
using GameMind.Training;

namespace GameMind.Balance
{
    /// <summary>数値 1 つを動かしたときの指標の変化。</summary>
    public sealed class SensitivityEntry
    {
        internal SensitivityEntry(string parameter, double low, double high, BalanceReport lowReport, BalanceReport highReport, List<KeyValuePair<string, double>> effects, double lossDelta)
        {
            Parameter = parameter;
            Low = low;
            High = high;
            LowReport = lowReport;
            HighReport = highReport;
            Effects = effects;
            LossDelta = lossDelta;
        }

        /// <summary>数値の名前。</summary>
        public string Parameter { get; }

        /// <summary>下げた値。</summary>
        public double Low { get; }

        /// <summary>上げた値。</summary>
        public double High { get; }

        /// <summary>下げたときのレポート。</summary>
        public BalanceReport LowReport { get; }

        /// <summary>上げたときのレポート。</summary>
        public BalanceReport HighReport { get; }

        /// <summary>指標の変化（上げた − 下げた。変化の大きい順）。</summary>
        public IReadOnlyList<KeyValuePair<string, double>> Effects { get; }

        /// <summary>目的関数の変化（上げた − 下げた。目的関数がなければ NaN）。</summary>
        public double LossDelta { get; }
    }

    /// <summary>境界の探索の結果。</summary>
    public sealed class BoundaryResult
    {
        internal BoundaryResult(string parameter, string metric, double threshold, bool found, double value, List<KeyValuePair<double, double>> points)
        {
            Parameter = parameter;
            Metric = metric;
            Threshold = threshold;
            Found = found;
            Value = value;
            Points = points;
        }

        /// <summary>動かした数値。</summary>
        public string Parameter { get; }

        /// <summary>見た指標。</summary>
        public string Metric { get; }

        /// <summary>しきい値。</summary>
        public double Threshold { get; }

        /// <summary>範囲の中で指標がしきい値をまたいだか。</summary>
        public bool Found { get; }

        /// <summary>またぐ位置（見つからなければ NaN）。</summary>
        public double Value { get; }

        /// <summary>評価した点（数値の値, 指標の値）。</summary>
        public IReadOnlyList<KeyValuePair<double, double>> Points { get; }
    }

    /// <summary>MAP-Elites の格子の 1 マス。</summary>
    public sealed class EliteCell
    {
        internal EliteCell(int x, int y, EvaluatedCandidate candidate, double descriptorX, double descriptorY)
        {
            X = x;
            Y = y;
            Candidate = candidate;
            DescriptorX = descriptorX;
            DescriptorY = descriptorY;
        }

        /// <summary>横の位置。</summary>
        public int X { get; }

        /// <summary>縦の位置。</summary>
        public int Y { get; }

        /// <summary>このマスで最良の候補。</summary>
        public EvaluatedCandidate Candidate { get; }

        /// <summary>横の指標の値。</summary>
        public double DescriptorX { get; }

        /// <summary>縦の指標の値。</summary>
        public double DescriptorY { get; }
    }

    /// <summary>数値の寄与（代理モデルの Shapley 値）。</summary>
    public readonly struct Contribution
    {
        /// <param name="parameter">数値の名前。</param>
        /// <param name="value">寄与。</param>
        public Contribution(string parameter, double value)
        {
            Parameter = parameter;
            Value = value;
        }

        /// <summary>数値の名前。</summary>
        public string Parameter { get; }

        /// <summary>寄与（指標の変化のうち、この数値が受け持つ分）。</summary>
        public double Value { get; }
    }

    /// <summary>
    /// 数値の空間を調べる道具：感度（1 つずつ動かす）、境界（指標がしきい値をまたぐ値）、MAP-Elites（性格の違う良い案を集める）、
    /// 候補の比較（LLM などが出した案の検証）。どれも共通乱数で比べる。
    /// </summary>
    public sealed class BalanceExplorer<TState, TAction>
    {
        private readonly BalanceSimulator<TState, TAction> sim;
        private readonly ParameterSpace space;

        /// <param name="sim">対局を回すもの。</param>
        /// <param name="space">調べる空間（<see cref="BalanceSimulator{TState,TAction}.Space"/> か、その部分空間）。</param>
        public BalanceExplorer(BalanceSimulator<TState, TAction> sim, ParameterSpace space)
        {
            this.sim = sim ?? throw new ArgumentNullException(nameof(sim));
            this.space = space ?? throw new ArgumentNullException(nameof(space));
        }

        /// <summary>
        /// 感度：数値を 1 つずつ今の値から ±fraction（割合。整数は最低 1）動かし、同じ種で測って指標の変化を出す（費用は 2 × 項目数 × games 局）。
        /// 変化の大きい数値の順に返す。
        /// </summary>
        public List<SensitivityEntry> Sensitivity(double fraction, int games, ulong seed, BalanceObjective objective = null)
        {
            var list = new List<SensitivityEntry>();
            var cur = space.Defaults();
            for (int i = 0; i < space.Count; i++)
            {
                var p = space[i];
                double delta = Math.Max(Math.Abs(p.Current) * fraction, (p.Max - p.Min) * 0.02);
                if (p.IsInteger) delta = Math.Max(1, Math.Round(delta));
                var lo = (double[])cur.Clone();
                var hi = (double[])cur.Clone();
                lo[i] = p.Clamp(p.Current - delta);
                hi[i] = p.Clamp(p.Current + delta);
                if (lo[i] == hi[i]) continue;
                var rl = sim.Run(space.Expand(lo), games, seed);
                var rh = sim.Run(space.Expand(hi), games, seed);
                var effects = Effects(rl, rh);
                double loss = objective == null ? double.NaN : objective.Evaluate(rh, space, hi).Loss - objective.Evaluate(rl, space, lo).Loss;
                list.Add(new SensitivityEntry(p.Name, lo[i], hi[i], rl, rh, effects, loss));
            }
            list.Sort((a, b) => Magnitude(b).CompareTo(Magnitude(a)));
            return list;
        }

        private static double Magnitude(SensitivityEntry e)
        {
            double m = 0;
            foreach (var kv in e.Effects)
                if (kv.Key.StartsWith("option:", StringComparison.Ordinal) || kv.Key.StartsWith("seat:", StringComparison.Ordinal)) m = Math.Max(m, Math.Abs(kv.Value));
            return m;
        }

        private static List<KeyValuePair<string, double>> Effects(BalanceReport lo, BalanceReport hi)
        {
            var list = new List<KeyValuePair<string, double>>();
            foreach (var o in hi.Options)
            {
                var l = lo.Option(o.Label);
                if (l != null) list.Add(new KeyValuePair<string, double>("option:" + o.Label, o.Score.Mean - l.Score.Mean));
            }
            if (hi.Seats != null && hi.Seats.Length == 2) list.Add(new KeyValuePair<string, double>("seat:0", hi.Seats[0].Mean - lo.Seats[0].Mean));
            foreach (var name in new[] { "leadChanges", "decidedAt", "comebackRate", "trivialDecisionRate", "decisiveRate", "meanLength" })
                list.Add(new KeyValuePair<string, double>(name, BalanceMetrics.Get(hi, name) - BalanceMetrics.Get(lo, name)));
            list.Sort((a, b) => Math.Abs(b.Value).CompareTo(Math.Abs(a.Value)));
            return list;
        }

        /// <summary>
        /// 境界：数値 parameter を範囲の中で動かし、指標 metric（<see cref="BalanceMetrics"/> の名前）がしきい値 threshold をまたぐ値を二分法で探す
        /// （今の値から、またぐ側の端へ。費用は (2 + steps) × games 局）。
        /// 「この技の威力が何を超えると、この選択肢の勝率が 55% を超えるか」を見る。
        /// </summary>
        public BoundaryResult Boundary(string parameter, string metric, double threshold, int games, ulong seed, int steps = 6)
        {
            int i = space.IndexOf(parameter);
            if (i < 0) throw new ArgumentException("unknown parameter: " + parameter, nameof(parameter));
            var p = space[i];
            var points = new List<KeyValuePair<double, double>>();
            Func<double, double> f = x =>
            {
                var v = space.Defaults();
                v[i] = p.Clamp(x);
                double m = BalanceMetrics.Get(sim.Run(space.Expand(v), games, seed), metric);
                points.Add(new KeyValuePair<double, double>(v[i], m));
                return m;
            };
            double x0 = p.Current;
            double f0 = f(x0) - threshold;
            double lo = x0, flo = f0, hi = double.NaN, fhi = double.NaN;
            foreach (double end in new[] { p.Max, p.Min })
            {
                if (end == x0) continue;
                double fe = f(end) - threshold;
                if (Math.Sign(fe) != Math.Sign(f0) || fe == 0)
                {
                    hi = end;
                    fhi = fe;
                    break;
                }
            }
            if (double.IsNaN(hi) || f0 == 0)
            {
                points.Sort((a, b) => a.Key.CompareTo(b.Key));
                return new BoundaryResult(parameter, metric, threshold, f0 == 0, f0 == 0 ? x0 : double.NaN, points);
            }
            for (int s = 0; s < steps; s++)
            {
                double mid = p.Clamp(0.5 * (lo + hi));
                if (mid == lo || mid == hi) break;
                double fm = f(mid) - threshold;
                if (Math.Sign(fm) == Math.Sign(flo))
                {
                    lo = mid;
                    flo = fm;
                }
                else
                {
                    hi = mid;
                    fhi = fm;
                }
            }
            // 線形補間で境界の位置を推定する
            double value = Math.Abs(fhi - flo) > 1e-12 ? lo + (hi - lo) * (0 - flo) / (fhi - flo) : 0.5 * (lo + hi);
            points.Sort((a, b) => a.Key.CompareTo(b.Key));
            return new BoundaryResult(parameter, metric, threshold, true, value, points);
        }

        /// <summary>
        /// MAP-Elites：2 つの指標（descriptorX・descriptorY、<see cref="BalanceMetrics"/> の名前）で格子を作り、マスごとに目的関数の最良の案を集める。
        /// 「短期決戦で公平な案」「長期戦で逆転が多い案」のように、性格の違う良い案を並べてデザイナーが選べるようにする（費用は iterations × games 局）。
        /// </summary>
        public List<EliteCell> MapElites(BalanceObjective objective, string descriptorX, double minX, double maxX, string descriptorY, double minY, double maxY,
            int bins, int iterations, int games, ulong seed, double step = 0.15)
        {
            if (objective == null) throw new ArgumentNullException(nameof(objective));
            if (bins < 1) throw new ArgumentOutOfRangeException(nameof(bins));
            var archive = new Dictionary<int, EliteCell>();
            var rng = new Xoshiro256(GameLog.Mix(seed, 0xE11E));
            int d = space.Count;
            for (int it = 0; it < iterations; it++)
            {
                double[] u;
                if (it == 0) u = space.Normalize(space.Defaults());
                else if (archive.Count == 0 || it < Math.Min(4, iterations / 4 + 1))
                {
                    u = space.Normalize(space.Defaults());
                    for (int i = 0; i < d; i++) u[i] = Math.Max(0, Math.Min(1, u[i] + 2 * step * rng.NextGaussian()));
                }
                else
                {
                    var keys = new List<int>(archive.Keys);
                    keys.Sort();
                    var parent = archive[keys[rng.NextInt(keys.Count)]].Candidate;
                    u = space.Normalize(parent.Values);
                    for (int i = 0; i < d; i++) u[i] = Math.Max(0, Math.Min(1, u[i] + step * rng.NextGaussian()));
                }
                var v = space.Denormalize(u);
                var report = sim.Run(space.Expand(v), games, seed);
                var cand = new EvaluatedCandidate(v, objective.Evaluate(report, space, v), report, it, false);
                double dx = BalanceMetrics.Get(report, descriptorX), dy = BalanceMetrics.Get(report, descriptorY);
                if (double.IsNaN(dx) || double.IsNaN(dy)) continue;
                int bx = Bin(dx, minX, maxX, bins), by = Bin(dy, minY, maxY, bins);
                int key = by * bins + bx;
                if (!archive.TryGetValue(key, out var cell) || cand.Loss < cell.Candidate.Loss)
                    archive[key] = new EliteCell(bx, by, cand, dx, dy);
            }
            var list = new List<EliteCell>(archive.Values);
            list.Sort((a, b) => a.Candidate.Loss.CompareTo(b.Candidate.Loss));
            return list;
        }

        private static int Bin(double v, double min, double max, int bins)
        {
            if (!(max > min)) return 0;
            int b = (int)Math.Floor((v - min) / (max - min) * bins);
            return Math.Max(0, Math.Min(bins - 1, b));
        }

        /// <summary>候補の値の組（この空間の並び）を同じ種で測り、目的関数の小さい順に返す（LLM などが出した案の検証）。</summary>
        public List<EvaluatedCandidate> Compare(BalanceObjective objective, IReadOnlyList<double[]> candidates, int games, ulong seed)
        {
            if (objective == null) throw new ArgumentNullException(nameof(objective));
            var list = new List<EvaluatedCandidate>();
            for (int k = 0; k < candidates.Count; k++)
            {
                var v = space.Clamp(candidates[k]);
                var report = sim.Run(space.Expand(v), games, seed);
                list.Add(new EvaluatedCandidate(v, objective.Evaluate(report, space, v), report, k, true));
            }
            list.Sort((a, b) => a.Loss.CompareTo(b.Loss));
            return list;
        }
    }

    /// <summary>
    /// 代理モデル：評価済みの候補（数値の組 → 指標）に 2 次の多項式（項目数が少なければ 2 項の積も）をリッジ回帰で当てはめる。
    /// 対局なしで指標を予測し、<see cref="Explain"/> で「今の値からの変化のうち、どの数値がどれだけ効いたか」を Shapley 値で分ける。
    /// </summary>
    public sealed class BalanceSurrogate : IScalarFunction
    {
        private readonly ParameterSpace space;
        private readonly double[] weights;
        private readonly bool interactions;
        private readonly double[] feat;

        private BalanceSurrogate(ParameterSpace space, double[] weights, bool interactions, string metric, double r2)
        {
            this.space = space;
            this.weights = weights;
            this.interactions = interactions;
            Metric = metric;
            RSquared = r2;
            feat = new double[weights.Length];
        }

        /// <summary>予測する指標（<see cref="BalanceMetrics"/> の名前、または "loss"）。</summary>
        public string Metric { get; }

        /// <summary>当てはまりの良さ R²（学習に使った点で）。</summary>
        public double RSquared { get; }

        /// <inheritdoc />
        public int InputSize => space.Count;

        /// <summary>
        /// 評価済みの候補 candidates から指標 metric（"loss" なら目的関数の値）を予測するモデルを作る。点が項の数より少なければ 2 項の積は使わない。
        /// </summary>
        public static BalanceSurrogate Fit(ParameterSpace space, IReadOnlyList<EvaluatedCandidate> candidates, string metric, double ridge = 1e-3)
        {
            if (space == null) throw new ArgumentNullException(nameof(space));
            if (candidates == null || candidates.Count < 2) throw new ArgumentException("at least 2 evaluated candidates are needed", nameof(candidates));
            int d = space.Count;
            int pairs = d * (d - 1) / 2;
            bool inter = candidates.Count >= 2 * (1 + 2 * d + pairs) && d <= 10;
            int m = 1 + 2 * d + (inter ? pairs : 0);
            var xtx = new double[m, m];
            var xty = new double[m];
            var ys = new List<double>();
            var f = new double[m];
            var dummy = new BalanceSurrogate(space, new double[m], inter, metric, 0);
            foreach (var c in candidates)
            {
                double y = metric == "loss" ? c.Loss : BalanceMetrics.Get(c.Report, metric);
                if (double.IsNaN(y)) continue;
                ys.Add(y);
                dummy.Features(space.Normalize(c.Values), f);
                for (int i = 0; i < m; i++)
                {
                    xty[i] += f[i] * y;
                    for (int j = 0; j < m; j++) xtx[i, j] += f[i] * f[j];
                }
            }
            if (ys.Count < 2) throw new ArgumentException("the metric '" + metric + "' is not available in the candidates", nameof(metric));
            for (int i = 1; i < m; i++) xtx[i, i] += ridge * ys.Count;
            var w = Solve(xtx, xty);
            var model = new BalanceSurrogate(space, w, inter, metric, 0);
            double mean = 0;
            foreach (var y in ys) mean += y;
            mean /= ys.Count;
            double ssr = 0, sst = 0;
            int k = 0;
            foreach (var c in candidates)
            {
                double y = metric == "loss" ? c.Loss : BalanceMetrics.Get(c.Report, metric);
                if (double.IsNaN(y)) continue;
                double p = model.Predict(c.Values);
                ssr += (y - p) * (y - p);
                sst += (y - mean) * (y - mean);
                k++;
            }
            return new BalanceSurrogate(space, w, inter, metric, sst > 1e-12 ? 1 - ssr / sst : 1);
        }

        /// <summary>数値の組（この空間の並び、元の尺度）から指標を予測する。</summary>
        public double Predict(double[] values)
        {
            var u = space.Normalize(space.Clamp(values));
            var x = new float[u.Length];
            for (int i = 0; i < u.Length; i++) x[i] = (float)u[i];
            return Evaluate(x);
        }

        /// <inheritdoc />
        public float Evaluate(ReadOnlySpan<float> input)
        {
            var u = new double[input.Length];
            for (int i = 0; i < u.Length; i++) u[i] = input[i];
            lock (feat)
            {
                Features(u, feat);
                double y = 0;
                for (int i = 0; i < weights.Length; i++) y += weights[i] * feat[i];
                return (float)y;
            }
        }

        /// <summary>
        /// from（既定は今の値）から to への指標の変化を、数値ごとの寄与（Shapley 値）に分ける。寄与の絶対値の大きい順。
        /// </summary>
        public List<Contribution> Explain(double[] to, double[] from = null)
        {
            var a = space.Normalize(space.Clamp(from ?? space.Defaults()));
            var b = space.Normalize(space.Clamp(to));
            var input = new float[b.Length];
            var baseline = new float[a.Length];
            for (int i = 0; i < b.Length; i++)
            {
                input[i] = (float)b[i];
                baseline[i] = (float)a[i];
            }
            AttributionResult res = space.Count <= 12
                ? ShapleyValues.Exact(this, input, baseline)
                : ShapleyValues.Sample(this, input, baseline, null, 64, new Xoshiro256(0x5A5A));
            var list = new List<Contribution>();
            for (int i = 0; i < space.Count; i++) list.Add(new Contribution(space[i].Name, res.Attributions[i]));
            list.Sort((x, y) => Math.Abs(y.Value).CompareTo(Math.Abs(x.Value)));
            return list;
        }

        private void Features(double[] u, double[] f)
        {
            int d = u.Length;
            int k = 0;
            f[k++] = 1;
            for (int i = 0; i < d; i++) f[k++] = u[i] - 0.5;
            for (int i = 0; i < d; i++) f[k++] = (u[i] - 0.5) * (u[i] - 0.5);
            if (!interactions) return;
            for (int i = 0; i < d; i++)
                for (int j = i + 1; j < d; j++) f[k++] = (u[i] - 0.5) * (u[j] - 0.5);
        }

        private static double[] Solve(double[,] a, double[] b)
        {
            int n = b.Length;
            var m = (double[,])a.Clone();
            var x = (double[])b.Clone();
            for (int c = 0; c < n; c++)
            {
                int piv = c;
                for (int r = c + 1; r < n; r++) if (Math.Abs(m[r, c]) > Math.Abs(m[piv, c])) piv = r;
                if (Math.Abs(m[piv, c]) < 1e-12) continue;
                if (piv != c)
                {
                    for (int j = 0; j < n; j++)
                    {
                        double t = m[c, j];
                        m[c, j] = m[piv, j];
                        m[piv, j] = t;
                    }
                    double tb = x[c];
                    x[c] = x[piv];
                    x[piv] = tb;
                }
                for (int r = 0; r < n; r++)
                {
                    if (r == c) continue;
                    double f = m[r, c] / m[c, c];
                    if (f == 0) continue;
                    for (int j = c; j < n; j++) m[r, j] -= f * m[c, j];
                    x[r] -= f * x[c];
                }
            }
            var w = new double[n];
            for (int i = 0; i < n; i++) w[i] = Math.Abs(m[i, i]) < 1e-12 ? 0 : x[i] / m[i, i];
            return w;
        }
    }
}
