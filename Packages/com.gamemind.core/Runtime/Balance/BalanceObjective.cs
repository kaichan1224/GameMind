using System;
using System.Collections.Generic;
using GameMind.Neural;

namespace GameMind.Balance
{
    /// <summary>
    /// レポートの指標を名前で読む。名前：<c>leadChanges</c>・<c>comebackRate</c>・<c>excitement</c>・<c>uncertainty</c>・<c>decidedAt</c>・
    /// <c>trivialDecisionRate</c>・<c>meanWinRateGap</c>・<c>branching</c>・<c>meanLength</c>・<c>gameRefinement</c>・<c>decisiveRate</c>・
    /// <c>truncatedRate</c>・<c>nashSupport</c>・<c>nashEntropy</c>・<c>cyclicShare</c>・<c>skill</c>・<c>seat:0</c>（席の得点）・
    /// <c>option:名前</c>（選択肢の得点）・<c>action:名前</c>（行動の使用割合）・<c>imbalance</c>（選択肢の得点の 0.5 からのずれの最大）。
    /// </summary>
    public static class BalanceMetrics
    {
        /// <summary>名前で読める指標（選択肢・席・行動を除く）。</summary>
        public static readonly string[] Names =
        {
            "leadChanges", "comebackRate", "excitement", "uncertainty", "decidedAt", "trivialDecisionRate", "meanWinRateGap",
            "branching", "meanLength", "gameRefinement", "decisiveRate", "truncatedRate", "nashSupport", "nashEntropy", "cyclicShare", "skill", "imbalance",
        };

        /// <summary>指標を読む（ない名前は例外、ない選択肢・行動は NaN）。</summary>
        public static double Get(BalanceReport r, string name)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("metric name is required", nameof(name));
            if (name.StartsWith("option:", StringComparison.Ordinal))
            {
                var o = r.Option(name.Substring(7));
                return o == null ? double.NaN : o.Score.Mean;
            }
            if (name.StartsWith("action:", StringComparison.Ordinal)) return r.ActionShare(name.Substring(7));
            if (name.StartsWith("seat:", StringComparison.Ordinal))
            {
                if (!int.TryParse(name.Substring(5), out int s) || r.Seats == null || s < 0 || s >= r.Seats.Length) throw new ArgumentException("unknown seat: " + name, nameof(name));
                return r.Seats[s].Mean;
            }
            var f = r.Fun;
            switch (name)
            {
                case "leadChanges": return f.LeadChanges;
                case "comebackRate": return f.ComebackRate;
                case "excitement": return f.Excitement;
                case "uncertainty": return f.Uncertainty;
                case "decidedAt": return f.DecidedAt;
                case "trivialDecisionRate": return f.TrivialDecisionRate;
                case "meanWinRateGap": return f.MeanWinRateGap;
                case "branching": return f.Branching;
                case "meanLength": return f.MeanLength;
                case "gameRefinement": return f.GameRefinement;
                case "decisiveRate": return r.DecisiveRate;
                case "truncatedRate": return r.TruncatedRate;
                case "nashSupport": return r.NashSupport;
                case "nashEntropy": return r.NashEntropy;
                case "cyclicShare": return r.CyclicShare;
                case "skill": return r.Skill.Count > 0 ? r.Skill.Mean : double.NaN;
                case "imbalance":
                {
                    double m = 0;
                    foreach (var o in r.Options) m = Math.Max(m, Math.Abs(o.Score.Mean - 0.5));
                    return m;
                }
            }
            throw new ArgumentException("unknown metric: " + name + " (known: " + string.Join(", ", Names) + ", seat:N, option:NAME, action:NAME)", nameof(name));
        }
    }

    /// <summary>目的関数の項 1 つの値。</summary>
    public readonly struct ObjectiveTerm
    {
        /// <param name="name">項の名前。</param>
        /// <param name="penalty">重みを掛けた罰の値（0 なら満たしている）。</param>
        public ObjectiveTerm(string name, double penalty)
        {
            Name = name;
            Penalty = penalty;
        }

        /// <summary>項の名前。</summary>
        public string Name { get; }

        /// <summary>重みを掛けた罰の値。</summary>
        public double Penalty { get; }
    }

    /// <summary>目的関数の値（小さいほど良い）と内訳。</summary>
    public sealed class ObjectiveResult
    {
        internal ObjectiveResult(double loss, List<ObjectiveTerm> terms)
        {
            Loss = loss;
            Terms = terms;
        }

        /// <summary>罰の合計（小さいほど良い）。</summary>
        public double Loss { get; }

        /// <summary>内訳。</summary>
        public IReadOnlyList<ObjectiveTerm> Terms { get; }
    }

    /// <summary>
    /// 「良いバランス」の定義：レポートの指標と目標のずれを罰にした重みつきの和（小さいほど良い）。
    /// <list type="bullet">
    /// <item>公平さ：選択肢・席の得点を 0.5 に（許容幅の外だけを罰する）、相性を目標の表に（Metagame Autobalancing）。</item>
    /// <item>面白さ：逆転の回数・勝負が決まる位置などの下限・上限。</item>
    /// <item>変更の小ささ：今の値からの変更量（正規化した値の 2 乗和）。デザイナーの意図から離れすぎないように。</item>
    /// </list>
    /// 罰の尺度：割合の指標は 0.1 のずれで 1。
    /// </summary>
    public sealed class BalanceObjective
    {
        private readonly List<Func<BalanceReport, ParameterSpace, double[], ObjectiveTerm>> terms = new List<Func<BalanceReport, ParameterSpace, double[], ObjectiveTerm>>();

        /// <summary>項の数。</summary>
        public int Count => terms.Count;

        /// <summary>既定：選択肢と席の得点を 50% ± 2% に、逆転 0.8 回以上、勝負が決まる位置 50% 以上、勝敗がつく割合 85% 以上、変更は小さく。</summary>
        public static BalanceObjective Default() => new BalanceObjective()
            .OptionWinRates(1.0, 0.02)
            .SeatFairness(1.0, 0.02)
            .AtLeast("leadChanges", 0.8, 0.5)
            .AtLeast("decidedAt", 0.5, 0.5)
            .AtLeast("decisiveRate", 0.85, 0.5)
            .ChangePenalty(0.05);

        /// <summary>選択肢ごとの得点を 0.5 に近づける（許容幅 tolerance の外のずれの 2 乗平均、件数 minSamples 未満の選択肢は除く）。</summary>
        public BalanceObjective OptionWinRates(double weight = 1.0, double tolerance = 0.02, int minSamples = 10)
        {
            terms.Add((r, s, v) =>
            {
                double sum = 0;
                int n = 0;
                foreach (var o in r.Options)
                {
                    if (o.Picks < minSamples) continue;
                    double e = Math.Max(0, Math.Abs(o.Score.Mean - 0.5) - tolerance) * 10;
                    sum += e * e;
                    n++;
                }
                return new ObjectiveTerm("optionWinRates", n > 0 ? weight * sum / n : 0);
            });
            return this;
        }

        /// <summary>席 0 の得点を 0.5 に近づける（2 人のゲーム）。</summary>
        public BalanceObjective SeatFairness(double weight = 1.0, double tolerance = 0.02)
        {
            terms.Add((r, s, v) =>
            {
                if (r.Seats == null || r.Seats.Length != 2) return new ObjectiveTerm("seatFairness", 0);
                double e = Math.Max(0, Math.Abs(r.Seats[0].Mean - 0.5) - tolerance) * 10;
                return new ObjectiveTerm("seatFairness", weight * e * e);
            });
            return this;
        }

        /// <summary>選択肢 a が b から得る得点の目標を足す（相性の表。三すくみを残したいときなど）。</summary>
        public BalanceObjective MatchupTarget(string a, string b, double score, double weight = 1.0)
        {
            string name = "matchup:" + a + ">" + b;
            terms.Add((r, s, v) =>
            {
                int ia = Array.IndexOf(r.OptionLabels, a), ib = Array.IndexOf(r.OptionLabels, b);
                if (ia < 0 || ib < 0 || r.MatchupCounts[ia, ib] == 0) return new ObjectiveTerm(name, 0);
                double e = (r.Matchups[ia, ib] - score) * 10;
                return new ObjectiveTerm(name, weight * e * e);
            });
            return this;
        }

        /// <summary>指標 metric（<see cref="BalanceMetrics"/> の名前）を min 以上にする。</summary>
        public BalanceObjective AtLeast(string metric, double min, double weight = 1.0)
        {
            BalanceMetrics.Get(EmptyReport.Value, metric.StartsWith("option:", StringComparison.Ordinal) || metric.StartsWith("action:", StringComparison.Ordinal) ? "leadChanges" : metric);
            double scale = Scale(metric, min);
            terms.Add((r, s, v) =>
            {
                double x = BalanceMetrics.Get(r, metric);
                if (double.IsNaN(x) || x >= min) return new ObjectiveTerm(metric + ">=", 0);
                double e = (min - x) / scale;
                return new ObjectiveTerm(metric + ">=", weight * e * e);
            });
            return this;
        }

        /// <summary>指標 metric（<see cref="BalanceMetrics"/> の名前）を max 以下にする。</summary>
        public BalanceObjective AtMost(string metric, double max, double weight = 1.0)
        {
            BalanceMetrics.Get(EmptyReport.Value, metric.StartsWith("option:", StringComparison.Ordinal) || metric.StartsWith("action:", StringComparison.Ordinal) ? "leadChanges" : metric);
            double scale = Scale(metric, max);
            terms.Add((r, s, v) =>
            {
                double x = BalanceMetrics.Get(r, metric);
                if (double.IsNaN(x) || x <= max) return new ObjectiveTerm(metric + "<=", 0);
                double e = (x - max) / scale;
                return new ObjectiveTerm(metric + "<=", weight * e * e);
            });
            return this;
        }

        /// <summary>今の値からの変更量（正規化した値の差の 2 乗の和）を罰する。</summary>
        public BalanceObjective ChangePenalty(double weight = 0.05)
        {
            terms.Add((r, s, v) =>
            {
                if (s == null || v == null || s.Count == 0) return new ObjectiveTerm("change", 0);
                double sum = 0;
                for (int i = 0; i < s.Count; i++)
                {
                    double d = (s[i].Normalize(v[i]) - s[i].Normalize(s[i].Current)) * 10;
                    sum += d * d;
                }
                return new ObjectiveTerm("change", weight * sum / 100);
            });
            return this;
        }

        /// <summary>
        /// 評価する。space と values は調整している空間とその値の組（変更量の罰に使う。null なら変更量は 0）。
        /// </summary>
        public ObjectiveResult Evaluate(BalanceReport report, ParameterSpace space = null, double[] values = null)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            var list = new List<ObjectiveTerm>(terms.Count);
            double loss = 0;
            foreach (var t in terms)
            {
                var term = t(report, space, values);
                list.Add(term);
                loss += term.Penalty;
            }
            return new ObjectiveResult(loss, list);
        }

        /// <summary>
        /// JSON から作る。形：<c>{"optionWinRates": {"weight": 1, "tolerance": 0.02}, "seatFairness": {...},
        /// "matchups": [{"a": "Solwing", "b": "Lunaroc", "score": 0.6, "weight": 1}], "atLeast": {"leadChanges": 0.8},
        /// "atMost": {"trivialDecisionRate": 0.5}, "funWeight": 0.5, "change": 0.05}</c>。書いていない項は使わない（null なら既定）。
        /// </summary>
        public static BalanceObjective FromJson(JsonValue json)
        {
            if (json == null || json.Kind == JsonKind.Null) return Default();
            if (json.Kind != JsonKind.Object) throw new FormatException("objective must be an object");
            var o = new BalanceObjective();
            foreach (var key in json.Keys)
            {
                var v = json[key];
                switch (key)
                {
                    case "optionWinRates":
                        o.OptionWinRates(v.GetNumber("weight", 1), v.GetNumber("tolerance", 0.02), v.GetInt("minSamples", 10));
                        break;
                    case "seatFairness":
                        o.SeatFairness(v.GetNumber("weight", 1), v.GetNumber("tolerance", 0.02));
                        break;
                    case "matchups":
                        for (int i = 0; i < v.Count; i++)
                        {
                            var m = v[i];
                            o.MatchupTarget(m.GetString("a", ""), m.GetString("b", ""), m.GetNumber("score", 0.5), m.GetNumber("weight", 1));
                        }
                        break;
                    case "atLeast":
                    case "atMost":
                    {
                        double w = json.GetNumber("funWeight", 0.5);
                        foreach (var name in v.Keys)
                        {
                            var x = v[name];
                            double target = x.Kind == JsonKind.Object ? x.GetNumber("value", 0) : x.NumberValue;
                            double weight = x.Kind == JsonKind.Object ? x.GetNumber("weight", w) : w;
                            if (key == "atLeast") o.AtLeast(name, target, weight);
                            else o.AtMost(name, target, weight);
                        }
                        break;
                    }
                    case "change":
                        o.ChangePenalty(v.NumberValue);
                        break;
                    case "funWeight":
                        break;
                    default:
                        throw new FormatException("unknown objective term: " + key + " (optionWinRates, seatFairness, matchups, atLeast, atMost, change, funWeight)");
                }
            }
            return o;
        }

        private static double Scale(string metric, double target)
        {
            switch (metric)
            {
                case "leadChanges":
                case "excitement":
                case "meanLength":
                case "branching":
                case "nashSupport":
                    return Math.Max(0.1, Math.Abs(target));
                default:
                    return 0.1; // 割合の指標
            }
        }

        private static class EmptyReport
        {
            public static readonly BalanceReport Value = BalanceReport.Compute("", Array.Empty<MatchRecord>(), 2);
        }
    }
}
