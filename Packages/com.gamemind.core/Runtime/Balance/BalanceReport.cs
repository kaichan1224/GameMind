using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using GameMind.Neural;
using GameMind.Training;

namespace GameMind.Balance
{
    /// <summary>得点の平均と 95% 区間。</summary>
    public readonly struct ScoreEstimate
    {
        /// <param name="mean">平均の得点 [0, 1]。</param>
        /// <param name="count">件数。</param>
        public ScoreEstimate(double mean, int count)
        {
            Mean = mean;
            Count = count;
            BalanceMath.Wilson(mean, count, out double lo, out double hi);
            Low = lo;
            High = hi;
        }

        /// <summary>平均の得点。</summary>
        public double Mean { get; }

        /// <summary>件数。</summary>
        public int Count { get; }

        /// <summary>95% 区間の下端。</summary>
        public double Low { get; }

        /// <summary>95% 区間の上端。</summary>
        public double High { get; }

        /// <summary>区間が 0.5 を含まず、かつ 0.5 から tolerance より離れているか。</summary>
        public bool Deviates(double tolerance) => (Low > 0.5 || High < 0.5) && Math.Abs(Mean - 0.5) > tolerance;

        /// <inheritdoc />
        public override string ToString() => Pct(Mean) + " (" + Pct(Low) + "〜" + Pct(High) + ", n=" + Count + ")";

        internal static string Pct(double v) => (v * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>選択肢（キャラクター・デッキなど）1 つの集計。</summary>
    public sealed class OptionStats
    {
        /// <summary>名前。</summary>
        public string Label { get; internal set; }

        /// <summary>選ばれた席の数。</summary>
        public int Picks { get; internal set; }

        /// <summary>選ばれた割合（席あたり）。</summary>
        public double PickRate { get; internal set; }

        /// <summary>選んだ席の得点。</summary>
        public ScoreEstimate Score { get; internal set; }

        /// <summary>Bradley–Terry の強さ（Elo の尺度、平均 0）。</summary>
        public double Strength { get; internal set; }

        /// <summary>相性の行列のナッシュ均衡での重み。</summary>
        public double NashWeight { get; internal set; }
    }

    /// <summary>行動 1 つの使用回数。</summary>
    public readonly struct ActionUsage
    {
        /// <param name="name">行動の名前。</param>
        /// <param name="count">回数。</param>
        /// <param name="share">全行動に占める割合。</param>
        public ActionUsage(string name, int count, double share)
        {
            Name = name;
            Count = count;
            Share = share;
        }

        /// <summary>行動の名前。</summary>
        public string Name { get; }

        /// <summary>回数。</summary>
        public int Count { get; }

        /// <summary>全行動に占める割合。</summary>
        public double Share { get; }
    }

    /// <summary>面白さの指標（対局中の推定勝率の推移と、探索の手の分布から計算する）。</summary>
    public sealed class FunMetrics
    {
        /// <summary>1 局あたりの逆転の回数（推定勝率が 0.5±0.05 をまたいで優勢な側が入れ替わった回数。結果も含む）。</summary>
        public double LeadChanges { get; internal set; }

        /// <summary>勝った側が一度でも推定勝率 30% を下回っていた割合（勝敗がついた対局のうち）。</summary>
        public double ComebackRate { get; internal set; }

        /// <summary>1 局あたりの推定勝率の変化 |Δp| の合計（揺れの量、Excitement Index）。</summary>
        public double Excitement { get; internal set; }

        /// <summary>推定勝率の不確かさの平均 4p(1−p)（1 なら最後まで五分）。</summary>
        public double Uncertainty { get; internal set; }

        /// <summary>
        /// 勝敗が事実上決まった時点（勝った側の推定勝率が 90% を超えて最後まで下がらなくなった手）の、対局の長さに対する位置の平均（0〜1。大きいほど終盤まで分からない）。
        /// </summary>
        public double DecidedAt { get; internal set; }

        /// <summary>考える余地のない手番（探索の 9 割が 1 つの手に集中）の割合。</summary>
        public double TrivialDecisionRate { get; internal set; }

        /// <summary>最善手と次善手の推定勝率の差の平均（選択の重さ）。</summary>
        public double MeanWinRateGap { get; internal set; }

        /// <summary>平均の合法手の数。</summary>
        public double Branching { get; internal set; }

        /// <summary>対局の長さ（手数）の平均。</summary>
        public double MeanLength { get; internal set; }

        /// <summary>対局の長さの標準偏差。</summary>
        public double LengthStd { get; internal set; }

        /// <summary>ゲーム洗練度 GR = √(平均の合法手数) ÷ 平均の手数（盤上ゲームでは 0.07〜0.08 前後が報告されている）。</summary>
        public double GameRefinement { get; internal set; }
    }

    /// <summary>
    /// バランスのレポート：公平さ（席・選択肢ごとの得点、相性、均衡）、面白さ（揺れ・逆転・選択の重さ）、腕前の差、
    /// それに自動で見つけた問題点。<see cref="ToJson"/>・<see cref="ToText"/> で書き出す。
    /// </summary>
    public sealed class BalanceReport
    {
        private readonly List<OptionStats> options = new List<OptionStats>();
        private readonly List<ActionUsage> actions = new List<ActionUsage>();
        private readonly List<KeyValuePair<string, ScoreEstimate>> compositions = new List<KeyValuePair<string, ScoreEstimate>>();

        private BalanceReport()
        {
        }

        /// <summary>ゲームの名前。</summary>
        public string Game { get; private set; }

        /// <summary>対局数。</summary>
        public int Games { get; private set; }

        /// <summary>測った数値の組（いちばん上の空間の並び。数値のないゲームは空）。</summary>
        public double[] Values { get; internal set; }

        /// <summary>席ごとの得点。</summary>
        public ScoreEstimate[] Seats { get; private set; }

        /// <summary>勝敗がついた対局の割合（残りは引き分け・時間切れの判定・打ち切り）。</summary>
        public double DecisiveRate { get; private set; }

        /// <summary>最大手数で打ち切られた対局の割合。</summary>
        public double TruncatedRate { get; private set; }

        /// <summary>選択肢ごとの集計（得点の高い順）。</summary>
        public IReadOnlyList<OptionStats> Options => options;

        /// <summary>選択肢の名前の並び（<see cref="Matchups"/> の行と列）。</summary>
        public string[] OptionLabels { get; private set; } = Array.Empty<string>();

        /// <summary>相性の行列：[a, b] は a を選んだ席が b を選んだ相手から得た得点の平均（対戦がなければ NaN）。</summary>
        public double[,] Matchups { get; private set; } = new double[0, 0];

        /// <summary>相性の行列の対戦数。</summary>
        public int[,] MatchupCounts { get; private set; } = new int[0, 0];

        /// <summary>ナッシュ均衡で 2% 以上の重みを持つ選択肢の数。</summary>
        public int NashSupport { get; private set; }

        /// <summary>ナッシュ均衡の正規化エントロピー（1 なら全選択肢が同じ重み）。</summary>
        public double NashEntropy { get; private set; }

        /// <summary>相性のうちじゃんけん的な循環の割合（0〜1）。</summary>
        public double CyclicShare { get; private set; }

        /// <summary>編成（席の選択肢の組）ごとの得点（件数の多い順、最大 40）。</summary>
        public IReadOnlyList<KeyValuePair<string, ScoreEstimate>> Compositions => compositions;

        /// <summary>行動の使用回数（多い順）。</summary>
        public IReadOnlyList<ActionUsage> Actions => actions;

        /// <summary>面白さの指標。</summary>
        public FunMetrics Fun { get; private set; } = new FunMetrics();

        /// <summary>腕前の差を測った AI の名前（測っていなければ null）。</summary>
        public string SkillPlayer { get; private set; }

        /// <summary>腕前の差を測った相手の名前。</summary>
        public string SkillRival { get; private set; }

        /// <summary>強い AI が弱い AI から得た得点（測っていなければ NaN）。</summary>
        public ScoreEstimate Skill { get; private set; }

        /// <summary>腕前の差（Elo）。測っていなければ NaN。</summary>
        public double SkillElo { get; private set; } = double.NaN;

        /// <summary>問題点を見つけるしきい値（<see cref="Issues"/>・<see cref="ToJson"/>・<see cref="ToText"/> が使う）。</summary>
        public BalanceThresholds Thresholds { get; set; } = new BalanceThresholds();

        /// <summary>自動で見つけた問題点（<see cref="Thresholds"/> のしきい値）。</summary>
        public IReadOnlyList<BalanceIssue> Issues => FindIssues(Thresholds ?? new BalanceThresholds());

        /// <summary>名前の選択肢の集計（なければ null）。</summary>
        public OptionStats Option(string label)
        {
            foreach (var o in options)
                if (o.Label == label) return o;
            return null;
        }

        /// <summary>行動の使用割合（使われていなければ 0）。</summary>
        public double ActionShare(string name)
        {
            foreach (var a in actions)
                if (a.Name == name) return a.Share;
            return 0;
        }

        internal void SetSkill(string player, string rival, double score, int games)
        {
            SkillPlayer = player;
            SkillRival = rival;
            Skill = new ScoreEstimate(score, games);
            SkillElo = Elo.FromScore(score);
        }

        /// <summary>対局の記録からレポートを作る。</summary>
        public static BalanceReport Compute(string game, IReadOnlyList<MatchRecord> records, int playerCount)
        {
            if (records == null) throw new ArgumentNullException(nameof(records));
            var r = new BalanceReport { Game = game ?? "", Games = records.Count, Values = Array.Empty<double>() };
            int n = records.Count;
            int pc = Math.Max(1, playerCount);

            // 席
            var seatSum = new double[pc];
            int decisive = 0, truncated = 0;
            foreach (var m in records)
            {
                for (int s = 0; s < pc; s++) seatSum[s] += m.Score(s);
                if (m.Decisive) decisive++;
                if (m.Truncated) truncated++;
            }
            r.Seats = new ScoreEstimate[pc];
            for (int s = 0; s < pc; s++) r.Seats[s] = new ScoreEstimate(n > 0 ? seatSum[s] / n : 0.5, n);
            r.DecisiveRate = n > 0 ? (double)decisive / n : 0;
            r.TruncatedRate = n > 0 ? (double)truncated / n : 0;

            ComputeOptions(r, records, pc);
            ComputeActions(r, records);
            ComputeFun(r, records);
            return r;
        }

        /// <summary>相性の行列を均衡・循環の計算に使う前に 0.5 へ寄せる仮想の対戦数。</summary>
        private const double PayoffPrior = 20;

        private static void ComputeOptions(BalanceReport r, IReadOnlyList<MatchRecord> records, int pc)
        {
            var index = new Dictionary<string, int>();
            var names = new List<string>();
            foreach (var m in records)
            {
                if (m.Labels == null) continue;
                foreach (var seat in m.Labels)
                {
                    if (seat == null) continue;
                    foreach (var l in seat)
                    {
                        if (index.ContainsKey(l)) continue;
                        index[l] = names.Count;
                        names.Add(l);
                    }
                }
            }
            int k = names.Count;
            if (k == 0) return;
            var picks = new int[k];
            var sum = new double[k];
            var wins = new double[k, k];
            var games = new double[k, k];
            var comp = new Dictionary<string, double[]>();
            foreach (var m in records)
            {
                if (m.Labels == null) continue;
                for (int s = 0; s < m.Labels.Length && s < pc; s++)
                {
                    var mine = m.Labels[s];
                    if (mine == null || mine.Length == 0) continue;
                    double score = m.Score(s);
                    foreach (var l in mine)
                    {
                        int a = index[l];
                        picks[a]++;
                        sum[a] += score;
                    }
                    var sorted = (string[])mine.Clone();
                    Array.Sort(sorted, StringComparer.Ordinal);
                    string key = string.Join("+", sorted);
                    if (!comp.TryGetValue(key, out var c)) comp[key] = c = new double[2];
                    c[0] += score;
                    c[1] += 1;
                    for (int o = 0; o < m.Labels.Length && o < pc; o++)
                    {
                        if (o == s || m.Labels[o] == null) continue;
                        foreach (var l in mine)
                        {
                            int a = index[l];
                            foreach (var l2 in m.Labels[o])
                            {
                                int b = index[l2];
                                wins[a, b] += score;
                                games[a, b] += 1;
                            }
                        }
                    }
                }
            }
            int seats = records.Count * pc;
            var strength = BalanceMath.BradleyTerry(wins, games);
            var payoff = new double[k, k];
            var mu = new double[k, k];
            var mc = new int[k, k];
            for (int a = 0; a < k; a++)
            {
                for (int b = 0; b < k; b++)
                {
                    mc[a, b] = (int)games[a, b];
                    mu[a, b] = games[a, b] > 0 ? wins[a, b] / games[a, b] : double.NaN;
                    // 件数の少ないマスは 0.5 に寄せる（雑音で均衡が 1 つの選択肢に偏らないように）
                    payoff[a, b] = (wins[a, b] + 0.5 * PayoffPrior) / (games[a, b] + PayoffPrior) - 0.5;
                }
            }
            var nash = BalanceMath.Nash(payoff);
            int support = 0;
            for (int a = 0; a < k; a++) if (nash[a] >= 0.02) support++;
            for (int a = 0; a < k; a++)
            {
                r.options.Add(new OptionStats
                {
                    Label = names[a],
                    Picks = picks[a],
                    PickRate = seats > 0 ? (double)picks[a] / seats : 0,
                    Score = new ScoreEstimate(picks[a] > 0 ? sum[a] / picks[a] : 0.5, picks[a]),
                    Strength = strength[a],
                    NashWeight = nash[a],
                });
            }
            r.options.Sort((x, y) => y.Score.Mean.CompareTo(x.Score.Mean));
            r.OptionLabels = names.ToArray();
            r.Matchups = mu;
            r.MatchupCounts = mc;
            r.NashSupport = support;
            r.NashEntropy = BalanceMath.NormalizedEntropy(nash);
            r.CyclicShare = BalanceMath.CyclicShare(payoff);
            var list = new List<KeyValuePair<string, double[]>>(comp);
            list.Sort((x, y) =>
            {
                int c = y.Value[1].CompareTo(x.Value[1]);
                return c != 0 ? c : string.CompareOrdinal(x.Key, y.Key);
            });
            for (int i = 0; i < list.Count && i < 40; i++)
                r.compositions.Add(new KeyValuePair<string, ScoreEstimate>(list[i].Key, new ScoreEstimate(list[i].Value[0] / list[i].Value[1], (int)list[i].Value[1])));
        }

        private static void ComputeActions(BalanceReport r, IReadOnlyList<MatchRecord> records)
        {
            var counts = new Dictionary<string, int>();
            int total = 0;
            foreach (var m in records)
            {
                foreach (var a in m.Actions)
                {
                    counts.TryGetValue(a.Value ?? "", out int c);
                    counts[a.Value ?? ""] = c + 1;
                    total++;
                }
            }
            foreach (var kv in counts) r.actions.Add(new ActionUsage(kv.Key, kv.Value, total > 0 ? (double)kv.Value / total : 0));
            r.actions.Sort((x, y) =>
            {
                int c = y.Count.CompareTo(x.Count);
                return c != 0 ? c : string.CompareOrdinal(x.Name, y.Name);
            });
        }

        private static void ComputeFun(BalanceReport r, IReadOnlyList<MatchRecord> records)
        {
            const double h = 0.05;
            double leads = 0, excite = 0, unc = 0, decidedAt = 0;
            int uncN = 0, decisiveN = 0, comebacks = 0;
            long decisions = 0, trivial = 0, searches = 0;
            double gap = 0, branching = 0;
            var lengths = new List<double>(records.Count);
            foreach (var m in records)
            {
                lengths.Add(m.Steps);
                decisions += m.Decisions;
                trivial += m.TrivialDecisions;
                gap += m.WinRateGapSum;
                branching += m.BranchingSum;
                searches += m.Searches;
                var t = m.Trace;
                if (t == null || t.Length == 0) continue;
                int leader = 0, changes = 0;
                for (int i = 0; i < t.Length; i++)
                {
                    int now = t[i] > 0.5 + h ? 1 : t[i] < 0.5 - h ? -1 : 0;
                    if (now != 0)
                    {
                        if (leader != 0 && now != leader) changes++;
                        leader = now;
                    }
                    if (i > 0) excite += Math.Abs(t[i] - t[i - 1]);
                    if (i < t.Length - 1)
                    {
                        unc += 4.0 * t[i] * (1 - t[i]);
                        uncN++;
                    }
                }
                leads += changes;
                if (!m.Decisive) continue;
                decisiveN++;
                bool zeroWon = m.Returns[0] > 0;
                double worst = 1;
                for (int i = 0; i < t.Length - 1; i++) worst = Math.Min(worst, zeroWon ? t[i] : 1 - t[i]);
                if (worst < 0.3) comebacks++;
                // 最後まで 90% を下回らなくなった最初の手
                int decided = t.Length - 1;
                for (int i = t.Length - 2; i >= 0; i--)
                {
                    double pw = zeroWon ? t[i] : 1 - t[i];
                    if (pw < 0.9) break;
                    decided = i;
                }
                decidedAt += t.Length > 1 ? (double)decided / (t.Length - 1) : 1;
            }
            int n = Math.Max(1, records.Count);
            var f = r.Fun;
            f.LeadChanges = leads / n;
            f.Excitement = excite / n;
            f.Uncertainty = uncN > 0 ? unc / uncN : 0;
            f.ComebackRate = decisiveN > 0 ? (double)comebacks / decisiveN : 0;
            f.DecidedAt = decisiveN > 0 ? decidedAt / decisiveN : 1;
            f.TrivialDecisionRate = decisions > 0 ? (double)trivial / decisions : 0;
            f.MeanWinRateGap = decisions > 0 ? gap / decisions : 0;
            f.Branching = searches > 0 ? branching / searches : 0;
            BalanceMath.MeanStd(lengths, out double mean, out double std);
            f.MeanLength = mean;
            f.LengthStd = std;
            f.GameRefinement = mean > 0 ? Math.Sqrt(f.Branching) / mean : 0;
        }

        /// <summary>しきい値 t で問題点を探す（重要な順）。</summary>
        public List<BalanceIssue> FindIssues(BalanceThresholds t)
        {
            if (t == null) throw new ArgumentNullException(nameof(t));
            var list = new List<BalanceIssue>();
            if (Seats != null && Seats.Length == 2 && Seats[0].Deviates(t.WinRateTolerance))
            {
                list.Add(new BalanceIssue(BalanceIssueKind.SeatAdvantage, "seat0", Seats[0].Mean - 0.5,
                    (Seats[0].Mean > 0.5 ? "先手（席 0）が有利" : "後手（席 1）が有利") + "：席 0 の得点 " + Seats[0]));
            }
            foreach (var o in options)
            {
                if (o.Picks < t.MinSamples || !o.Score.Deviates(t.WinRateTolerance)) continue;
                bool strong = o.Score.Mean > 0.5;
                list.Add(new BalanceIssue(strong ? BalanceIssueKind.OverpoweredOption : BalanceIssueKind.UnderpoweredOption, o.Label, o.Score.Mean - 0.5,
                    o.Label + " が" + (strong ? "強すぎる" : "弱すぎる") + "：得点 " + o.Score));
            }
            bool anySignificant = false;
            foreach (var o in options) anySignificant |= o.Picks >= t.MinSamples && o.Score.Deviates(t.WinRateTolerance);
            if (anySignificant && options.Count >= 3 && NashSupport > 0 && NashSupport * 2 <= options.Count)
            {
                list.Add(new BalanceIssue(BalanceIssueKind.NarrowMeta, "nash", NashSupport,
                    "均衡で使われる選択肢が " + NashSupport + " / " + options.Count + " だけ（強い選択肢に集中しやすい）"));
            }
            int totalActions = 0;
            foreach (var a in actions) totalActions += a.Count;
            if (t.DetectDeadActions && totalActions >= t.MinSamples * 10)
            {
                foreach (var a in actions)
                {
                    if (a.Share < t.DeadActionShare && !a.Name.StartsWith(t.IgnoreActionPrefix ?? "\u0000", StringComparison.Ordinal))
                        list.Add(new BalanceIssue(BalanceIssueKind.DeadAction, a.Name, a.Share, "ほとんど使われない行動：" + a.Name + "（" + ScoreEstimate.Pct(a.Share) + "）"));
                }
            }
            var f = Fun;
            if (Games > 0 && f.LeadChanges < t.MinLeadChanges)
                list.Add(new BalanceIssue(BalanceIssueKind.OneSided, "leadChanges", f.LeadChanges, "逆転が少ない：1 局あたり " + Num(f.LeadChanges) + " 回"));
            if (Games > 0 && f.DecidedAt < t.MinDecidedAt)
                list.Add(new BalanceIssue(BalanceIssueKind.EarlyDecision, "decidedAt", f.DecidedAt, "勝負が早く決まる：対局の " + ScoreEstimate.Pct(f.DecidedAt) + " の時点で勝ちがほぼ確定"));
            if (f.TrivialDecisionRate > t.MaxTrivialDecisionRate)
                list.Add(new BalanceIssue(BalanceIssueKind.TrivialDecisions, "trivial", f.TrivialDecisionRate, "考える余地のない手番が多い：" + ScoreEstimate.Pct(f.TrivialDecisionRate)));
            if (Games > 0 && DecisiveRate < t.MinDecisiveRate)
                list.Add(new BalanceIssue(BalanceIssueKind.Indecisive, "decisive", DecisiveRate, "勝敗がつかない対局が多い：勝敗がついたのは " + ScoreEstimate.Pct(DecisiveRate)));
            if (!double.IsNaN(SkillElo) && Skill.Count > 0 && Skill.Mean < t.MinSkillScore)
                list.Add(new BalanceIssue(BalanceIssueKind.LowSkillExpression, "skill", Skill.Mean, "腕前の差が出にくい：" + SkillPlayer + " が " + SkillRival + " から得た得点 " + Skill));
            list.Sort((a, b) => a.Kind.CompareTo(b.Kind));
            return list;
        }

        /// <summary>JSON にする（数値の名前は space から。null なら値の並びだけ）。</summary>
        public JsonValue ToJson(ParameterSpace space = null)
        {
            var o = JsonValue.NewObject().Set("game", Game).Set("games", Games);
            if (Values != null && Values.Length > 0)
            {
                if (space != null && space.Count == Values.Length) o.Set("values", space.ToJson(Values));
                else
                {
                    var arr = JsonValue.NewArray();
                    foreach (var v in Values) arr.Add(JsonValue.From(v));
                    o.Set("values", arr);
                }
            }
            var seats = JsonValue.NewArray();
            if (Seats != null) foreach (var s in Seats) seats.Add(Est(s));
            o.Set("seats", seats).Set("decisiveRate", Round(DecisiveRate)).Set("truncatedRate", Round(TruncatedRate));
            var opts = JsonValue.NewArray();
            foreach (var x in options)
            {
                opts.Add(JsonValue.NewObject().Set("label", x.Label).Set("picks", x.Picks).Set("pickRate", Round(x.PickRate))
                    .Set("score", Est(x.Score)).Set("strengthElo", Math.Round(x.Strength, 1)).Set("nashWeight", Round(x.NashWeight)));
            }
            o.Set("options", opts);
            if (OptionLabels.Length > 0)
            {
                var mat = JsonValue.NewObject();
                for (int a = 0; a < OptionLabels.Length; a++)
                {
                    var row = JsonValue.NewObject();
                    for (int b = 0; b < OptionLabels.Length; b++)
                    {
                        if (MatchupCounts[a, b] > 0) row.Set(OptionLabels[b], Round(Matchups[a, b]));
                    }
                    mat.Set(OptionLabels[a], row);
                }
                o.Set("matchups", mat).Set("nashSupport", NashSupport).Set("nashEntropy", Round(NashEntropy)).Set("cyclicShare", Round(CyclicShare));
            }
            var comps = JsonValue.NewArray();
            foreach (var c in compositions) comps.Add(JsonValue.NewObject().Set("composition", c.Key).Set("score", Est(c.Value)));
            if (compositions.Count > 0) o.Set("compositions", comps);
            var acts = JsonValue.NewArray();
            foreach (var a in actions) acts.Add(JsonValue.NewObject().Set("name", a.Name).Set("count", a.Count).Set("share", Round(a.Share)));
            if (actions.Count > 0) o.Set("actions", acts);
            var f = Fun;
            o.Set("fun", JsonValue.NewObject()
                .Set("leadChanges", Round(f.LeadChanges)).Set("comebackRate", Round(f.ComebackRate)).Set("excitement", Round(f.Excitement))
                .Set("uncertainty", Round(f.Uncertainty)).Set("decidedAt", Round(f.DecidedAt)).Set("trivialDecisionRate", Round(f.TrivialDecisionRate))
                .Set("meanWinRateGap", Round(f.MeanWinRateGap)).Set("branching", Round(f.Branching)).Set("meanLength", Round(f.MeanLength))
                .Set("lengthStd", Round(f.LengthStd)).Set("gameRefinement", Round(f.GameRefinement)));
            if (!double.IsNaN(SkillElo))
                o.Set("skill", JsonValue.NewObject().Set("player", SkillPlayer).Set("rival", SkillRival).Set("score", Est(Skill)).Set("elo", Math.Round(SkillElo, 1)));
            var issues = JsonValue.NewArray();
            foreach (var i in Issues) issues.Add(JsonValue.NewObject().Set("kind", i.Kind.ToString()).Set("subject", i.Subject).Set("value", Round(i.Value)).Set("message", i.Message));
            o.Set("issues", issues);
            return o;
        }

        /// <summary>人が読む日本語の要約にする。</summary>
        public string ToText()
        {
            var sb = new StringBuilder();
            sb.Append("■ バランスのレポート：").Append(Game).Append("（").Append(Games).AppendLine(" 局）");
            var issues = Issues;
            sb.AppendLine();
            sb.AppendLine("問題点：" + (issues.Count == 0 ? "見つかりませんでした" : issues.Count + " 件"));
            foreach (var i in issues) sb.Append("  - ").AppendLine(i.Message);
            sb.AppendLine();
            sb.AppendLine("公平さ");
            if (Seats != null)
                for (int s = 0; s < Seats.Length; s++) sb.Append("  席 ").Append(s).Append(" の得点     ").AppendLine(Seats[s].ToString());
            sb.Append("  勝敗がついた割合 ").AppendLine(ScoreEstimate.Pct(DecisiveRate) + (TruncatedRate > 0 ? "（打ち切り " + ScoreEstimate.Pct(TruncatedRate) + "）" : ""));
            if (options.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("選択肢（得点の高い順）       得点                       強さ(Elo)  均衡の重み  選択率");
                foreach (var o in options)
                {
                    sb.Append("  ").Append(Pad(o.Label, 22)).Append(Pad(o.Score.ToString(), 28))
                        .Append(Pad(o.Strength.ToString("+0;-0;0", CultureInfo.InvariantCulture), 11))
                        .Append(Pad(ScoreEstimate.Pct(o.NashWeight), 12)).AppendLine(ScoreEstimate.Pct(o.PickRate));
                }
                sb.Append("  均衡で使われる選択肢 ").Append(NashSupport).Append(" / ").Append(options.Count)
                    .Append("、相性の循環の割合 ").AppendLine(ScoreEstimate.Pct(CyclicShare));
            }
            if (actions.Count > 0)
            {
                sb.AppendLine();
                sb.Append("行動の使用率（上位）：");
                for (int i = 0; i < actions.Count && i < 8; i++) sb.Append(i == 0 ? "" : "、").Append(actions[i].Name).Append(' ').Append(ScoreEstimate.Pct(actions[i].Share));
                sb.AppendLine();
            }
            var f = Fun;
            sb.AppendLine();
            sb.AppendLine("面白さ");
            sb.Append("  逆転の回数（1 局）   ").AppendLine(Num(f.LeadChanges));
            sb.Append("  劣勢からの勝ち       ").AppendLine(ScoreEstimate.Pct(f.ComebackRate));
            sb.Append("  揺れの量（Σ|Δp|）   ").AppendLine(Num(f.Excitement));
            sb.Append("  不確かさの平均       ").AppendLine(Num(f.Uncertainty));
            sb.Append("  勝負が決まる位置     ").AppendLine(ScoreEstimate.Pct(f.DecidedAt));
            sb.Append("  考える余地のない手番 ").AppendLine(ScoreEstimate.Pct(f.TrivialDecisionRate));
            sb.Append("  最善と次善の差       ").AppendLine(ScoreEstimate.Pct(f.MeanWinRateGap));
            sb.Append("  手数                 ").Append(Num(f.MeanLength)).Append(" ± ").AppendLine(Num(f.LengthStd));
            sb.Append("  洗練度 GR            ").AppendLine(f.GameRefinement.ToString("0.000", CultureInfo.InvariantCulture));
            if (!double.IsNaN(SkillElo))
            {
                sb.AppendLine();
                sb.Append("腕前の差：").Append(SkillPlayer).Append(" 対 ").Append(SkillRival).Append(" の得点 ").Append(Skill.ToString())
                    .Append("（Elo ").Append(SkillElo.ToString("+0;-0;0", CultureInfo.InvariantCulture)).AppendLine("）");
            }
            return sb.ToString();
        }

        private static JsonValue Est(ScoreEstimate s) =>
            JsonValue.NewObject().Set("mean", Round(s.Mean)).Set("low", Round(s.Low)).Set("high", Round(s.High)).Set("n", s.Count);

        private static double Round(double v) => double.IsNaN(v) ? 0 : Math.Round(v, 4);

        private static string Num(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);

        private static string Pad(string s, int width)
        {
            int w = 0;
            foreach (char c in s) w += c > 0x2E7F ? 2 : 1;
            return w >= width ? s + " " : s + new string(' ', width - w);
        }
    }

    /// <summary>問題点の種類（並びは重要度の順）。</summary>
    public enum BalanceIssueKind
    {
        /// <summary>強すぎる選択肢。</summary>
        OverpoweredOption,

        /// <summary>席による有利。</summary>
        SeatAdvantage,

        /// <summary>弱すぎる選択肢。</summary>
        UnderpoweredOption,

        /// <summary>均衡で使われる選択肢が少ない。</summary>
        NarrowMeta,

        /// <summary>一方的（逆転が少ない）。</summary>
        OneSided,

        /// <summary>序盤で勝負が決まる。</summary>
        EarlyDecision,

        /// <summary>勝敗がつかない。</summary>
        Indecisive,

        /// <summary>考える余地のない手番が多い。</summary>
        TrivialDecisions,

        /// <summary>腕前の差が出にくい。</summary>
        LowSkillExpression,

        /// <summary>ほとんど使われない行動。</summary>
        DeadAction,
    }

    /// <summary>自動で見つけた問題点 1 つ。</summary>
    public sealed class BalanceIssue
    {
        /// <param name="kind">種類。</param>
        /// <param name="subject">対象（選択肢・行動の名前、指標の名前）。</param>
        /// <param name="value">値（勝率の偏り・割合など）。</param>
        /// <param name="message">日本語の説明。</param>
        public BalanceIssue(BalanceIssueKind kind, string subject, double value, string message)
        {
            Kind = kind;
            Subject = subject ?? "";
            Value = value;
            Message = message ?? "";
        }

        /// <summary>種類。</summary>
        public BalanceIssueKind Kind { get; }

        /// <summary>対象。</summary>
        public string Subject { get; }

        /// <summary>値。</summary>
        public double Value { get; }

        /// <summary>日本語の説明。</summary>
        public string Message { get; }

        /// <inheritdoc />
        public override string ToString() => Message;
    }

    /// <summary>問題点を見つけるしきい値。</summary>
    public sealed class BalanceThresholds
    {
        /// <summary>勝率の許容幅（0.5 からこれ以上離れ、かつ区間が 0.5 を含まなければ問題）。</summary>
        public double WinRateTolerance { get; set; } = 0.04;

        /// <summary>選択肢を判定する最小の件数。</summary>
        public int MinSamples { get; set; } = 30;

        /// <summary>
        /// ほとんど使われない行動（死に要素）を探すか。行動が技・カードのような「中身」のゲーム向け。盤のマスのような行動では意味がないので既定は偽。
        /// </summary>
        public bool DetectDeadActions { get; set; }

        /// <summary>この割合より使われない行動を「死に要素」とみなす。</summary>
        public double DeadActionShare { get; set; } = 0.01;

        /// <summary>死に要素の判定から外す行動の名前の接頭辞（交代など。null なら外さない）。</summary>
        public string IgnoreActionPrefix { get; set; }

        /// <summary>1 局あたりの逆転の回数の下限。</summary>
        public double MinLeadChanges { get; set; } = 0.5;

        /// <summary>勝負が決まる位置の下限。</summary>
        public double MinDecidedAt { get; set; } = 0.4;

        /// <summary>考える余地のない手番の割合の上限。</summary>
        public double MaxTrivialDecisionRate { get; set; } = 0.6;

        /// <summary>勝敗がついた割合の下限。</summary>
        public double MinDecisiveRate { get; set; } = 0.8;

        /// <summary>強い AI が弱い AI から得る得点の下限（下回れば運の要素が強い）。</summary>
        public double MinSkillScore { get; set; } = 0.6;
    }
}
