using System;

namespace GameMind.Samples.Poker
{
    /// <summary>
    /// Leduc Hold'em の局面。デッキは J・Q・K が 2 枚ずつの 6 枚（カード番号 0〜5、ランク = 番号 / 2）。
    /// 配札時に場札も決めておき、2 ラウンド目に公開する（乱数を Step に持ち込まないので、全列挙による厳密検証がしやすい）。
    /// </summary>
    public sealed class LeducState
    {
        /// <summary>各プレイヤーの手札（0〜5）。</summary>
        public readonly int[] Hole = new int[2];

        /// <summary>場札（0〜5）。<see cref="Round"/> が 1 になるまで見えない。</summary>
        public int Board;

        /// <summary>ラウンド（0 = プリフロップ、1 = 場札公開後）。</summary>
        public int Round;

        /// <summary>手番のプレイヤー。</summary>
        public int Turn;

        /// <summary>各プレイヤーがポットに入れたチップ。</summary>
        public readonly int[] Contrib = { 1, 1 };

        /// <summary>このラウンドのレイズ回数（上限 2）。</summary>
        public int Raises;

        /// <summary>このラウンドの行動数。</summary>
        public int ActionsInRound;

        /// <summary>降りたプレイヤー（−1 = なし）。</summary>
        public int Folded = -1;

        /// <summary>終局したか。</summary>
        public bool Done;

        /// <summary>行動履歴（1 手 2bit、古い順に下位から）。</summary>
        public ulong History;

        /// <summary>履歴の手数。</summary>
        public int HistoryLength;

        public LeducState Copy()
        {
            var s = new LeducState
            {
                Board = Board, Round = Round, Turn = Turn, Raises = Raises, ActionsInRound = ActionsInRound,
                Folded = Folded, Done = Done, History = History, HistoryLength = HistoryLength,
            };
            s.Hole[0] = Hole[0];
            s.Hole[1] = Hole[1];
            s.Contrib[0] = Contrib[0];
            s.Contrib[1] = Contrib[1];
            return s;
        }

        public override string ToString()
        {
            var acts = new char[HistoryLength];
            for (int i = 0; i < HistoryLength; i++) acts[i] = "fcr"[(int)((History >> (2 * i)) & 3)];
            return $"hole={LeducRules.RankName(Hole[0])}/{LeducRules.RankName(Hole[1])} board={(Round > 0 ? LeducRules.RankName(Board).ToString() : "?")} hist={new string(acts)} pot={Contrib[0]}+{Contrib[1]}";
        }
    }

    /// <summary>
    /// Leduc Hold'em（Southey ほか 2005）。2 人、アンティ 1、2 ラウンド（ベット額 2 と 4、各ラウンドのレイズ上限 2）。
    /// 場札とペアなら勝ち、そうでなければランクの高い方が勝つ。行動：0 = 降りる、1 = コール／チェック、2 = レイズ。
    /// 報酬は 13 チップ（1 人が失う最大額）で割って [-1, 1] にする。MCCFR の厳密検証（可搾取量）に使う小さなポーカー。
    /// </summary>
    public sealed class LeducRules : TurnBasedRules<LeducState, int>, IInfoSetKey<LeducState>
    {
        public const int Fold = 0;
        public const int Call = 1;
        public const int Raise = 2;

        /// <summary>1 人が失いうる最大のチップ（報酬の正規化に使う）。</summary>
        public const float MaxChips = 13f;

        public override int PlayerCount => 2;

        public static char RankName(int card) => "JQK"[card / 2];

        /// <summary>カードを配った初期局面を作る（手札 2 枚と場札 1 枚を重複なく）。</summary>
        public static LeducState Deal(IRng rng)
        {
            var s = new LeducState();
            int a = rng.NextInt(6);
            int b = rng.NextInt(5);
            if (b >= a) b++;
            int c = rng.NextInt(4);
            int lo = Math.Min(a, b), hi = Math.Max(a, b);
            if (c >= lo) c++;
            if (c >= hi) c++;
            s.Hole[0] = a;
            s.Hole[1] = b;
            s.Board = c;
            return s;
        }

        /// <summary>指定したカードの初期局面。</summary>
        public static LeducState Deal(int hole0, int hole1, int board)
        {
            var s = new LeducState { Board = board };
            s.Hole[0] = hole0;
            s.Hole[1] = hole1;
            return s;
        }

        public override LeducState Clone(LeducState state) => state.Copy();

        protected override int CurrentPlayer(LeducState state) => state.Turn;

        protected override void GetLegalActions(LeducState s, ActionBuffer<int> result)
        {
            int owed = s.Contrib[1 - s.Turn] - s.Contrib[s.Turn];
            if (owed > 0) result.Add(Fold);
            result.Add(Call);
            if (s.Raises < 2) result.Add(Raise);
        }

        protected override void Apply(LeducState s, int action, IRng rng)
        {
            int p = s.Turn;
            int o = 1 - p;
            s.History |= (ulong)action << (2 * s.HistoryLength);
            s.HistoryLength++;
            s.ActionsInRound++;
            switch (action)
            {
                case Fold:
                    s.Folded = p;
                    s.Done = true;
                    return;
                case Call:
                    bool facing = s.Contrib[o] > s.Contrib[p];
                    s.Contrib[p] = s.Contrib[o];
                    if (facing || s.ActionsInRound >= 2) EndRound(s);
                    else s.Turn = o;
                    return;
                case Raise:
                    if (s.Raises >= 2) throw new InvalidOperationException("Raise cap reached.");
                    s.Contrib[p] = s.Contrib[o] + (s.Round == 0 ? 2 : 4);
                    s.Raises++;
                    s.Turn = o;
                    return;
                default:
                    throw new ArgumentOutOfRangeException(nameof(action));
            }
        }

        private static void EndRound(LeducState s)
        {
            if (s.Round == 0)
            {
                s.Round = 1;
                s.Raises = 0;
                s.ActionsInRound = 0;
                s.Turn = 0;
            }
            else
            {
                s.Done = true;
            }
        }

        public override bool IsTerminal(LeducState s) => s.Done;

        public override void GetReturns(LeducState s, Span<float> result)
        {
            float c0 = Chips(s, 0, s.Hole[0], s.Hole[1], s.Board);
            result[0] = c0 / MaxChips;
            result[1] = -c0 / MaxChips;
        }

        /// <summary>
        /// 終局 s で、player の手札が myCard・相手が oppCard・場札が board だったときの player の損益（チップ）。
        /// 終局でなければ 0。
        /// </summary>
        public static float Chips(LeducState s, int player, int myCard, int oppCard, int board)
        {
            if (!s.Done) return 0f;
            int o = 1 - player;
            if (s.Folded == player) return -s.Contrib[player];
            if (s.Folded == o) return s.Contrib[o];
            int cmp = Compare(myCard, oppCard, board);
            return cmp > 0 ? s.Contrib[o] : cmp < 0 ? -s.Contrib[player] : 0f;
        }

        /// <summary>手の強さの比較（正なら a の勝ち）。</summary>
        public static int Compare(int a, int b, int board)
        {
            int ra = a / 2, rb = b / 2, rboard = board / 2;
            bool pa = ra == rboard, pb = rb == rboard;
            if (pa != pb) return pa ? 1 : -1;
            return ra.CompareTo(rb);
        }

        /// <summary>observer から見えないカード（相手の手札と、未公開の場札）を残りのデッキから配り直す。</summary>
        public override LeducState Determinize(LeducState s, int observer, IRng rng)
        {
            var c = s.Copy();
            int mine = s.Hole[observer];
            int o = 1 - observer;
            if (s.Round > 0)
            {
                c.Hole[o] = DrawExcept(rng, mine, s.Board, -1);
            }
            else
            {
                c.Hole[o] = DrawExcept(rng, mine, -1, -1);
                c.Board = DrawExcept(rng, mine, c.Hole[o], -1);
            }
            return c;
        }

        private static int DrawExcept(IRng rng, int a, int b, int c)
        {
            while (true)
            {
                int x = rng.NextInt(6);
                if (x != a && x != b && x != c) return x;
            }
        }

        public ulong InfoSetKey(LeducState s, int player) =>
            InfoSetKey(player, s.Hole[player], s.Round > 0 ? s.Board : -1, s.History, s.HistoryLength);

        /// <summary>情報集合のキー：プレイヤー・手札のランク・公開された場札のランク・行動履歴。</summary>
        public static ulong InfoSetKey(int player, int card, int visibleBoard, ulong history, int historyLength)
        {
            ulong key = history;
            key |= (ulong)historyLength << 32;
            key |= (ulong)(card / 2) << 40;
            key |= (ulong)(visibleBoard < 0 ? 3 : visibleBoard / 2) << 44;
            key |= (ulong)player << 48;
            return key;
        }
    }

    /// <summary>情報集合のキーから戦略（合法手の順の確率）を引く関数。</summary>
    public delegate void StrategyLookup(ulong infoSetKey, Span<float> destination);

    /// <summary>
    /// Leduc Hold'em の厳密な最適反応（best response）と可搾取量（exploitability）。全カードの組み合わせと全行動履歴を列挙する。
    /// 可搾取量 = (最適反応で P0 が得る期待値 + 最適反応で P1 が得る期待値) / 2（チップ）。ナッシュ均衡で 0。
    /// </summary>
    public static class LeducExploitability
    {
        private static readonly LeducRules Rules = new LeducRules();

        /// <summary>strategy に対する可搾取量（チップ / ハンド）。</summary>
        public static double Compute(StrategyLookup strategy)
        {
            return (BestResponseValue(strategy, 0) + BestResponseValue(strategy, 1)) / 2.0;
        }

        /// <summary>br が strategy（相手側）に最適反応したときの期待値（チップ）。</summary>
        public static double BestResponseValue(StrategyLookup strategy, int br)
        {
            double total = 0;
            for (int ci = 0; ci < 6; ci++)
            {
                // w[oc, b]：br の手札が ci のとき、相手の手札 oc・場札 b になる確率（相手の到達確率は再帰で掛ける）
                var w = new double[6, 6];
                for (int oc = 0; oc < 6; oc++)
                {
                    if (oc == ci) continue;
                    for (int b = 0; b < 6; b++)
                    {
                        if (b == ci || b == oc) continue;
                        w[oc, b] = 1.0 / 20.0;
                    }
                }
                var root = LeducRules.Deal(br == 0 ? ci : 0, br == 1 ? ci : 0, 0);
                double[] v = Recurse(root, br, ci, w, strategy);
                double sum = 0;
                for (int b = 0; b < 6; b++) sum += v[b];
                total += sum / 6.0;
            }
            return total;
        }

        private static double[] Recurse(LeducState s, int br, int ci, double[,] w, StrategyLookup strategy)
        {
            var v = new double[6];
            if (s.Done)
            {
                for (int oc = 0; oc < 6; oc++)
                {
                    for (int b = 0; b < 6; b++)
                    {
                        if (w[oc, b] != 0) v[b] += w[oc, b] * LeducRules.Chips(s, br, ci, oc, b);
                    }
                }
                return v;
            }
            var legal = new ActionBuffer<int>(3);
            Rules.GetLegalActions(s, s.Turn, legal);
            int n = legal.Count;
            if (s.Turn == br)
            {
                var children = new double[n][];
                for (int a = 0; a < n; a++) children[a] = Recurse(Child(s, legal[a]), br, ci, w, strategy);
                if (s.Round == 0)
                {
                    // 場札が見えない：全場札をまとめて 1 つの判断
                    int best = 0;
                    double bestSum = double.NegativeInfinity;
                    for (int a = 0; a < n; a++)
                    {
                        double sum = 0;
                        for (int b = 0; b < 6; b++) sum += children[a][b];
                        if (sum > bestSum) { bestSum = sum; best = a; }
                    }
                    return children[best];
                }
                for (int b = 0; b < 6; b++)
                {
                    double m = double.NegativeInfinity;
                    for (int a = 0; a < n; a++) m = Math.Max(m, children[a][b]);
                    v[b] = m;
                }
                return v;
            }

            // 相手の手番：手札（と見えている場札）ごとの戦略で到達確率を掛ける
            int opp = s.Turn;
            var probs = new float[n];
            var wa = new double[n][,];
            for (int a = 0; a < n; a++) wa[a] = new double[6, 6];
            for (int oc = 0; oc < 6; oc++)
            {
                if (s.Round == 0)
                {
                    bool any = false;
                    for (int b = 0; b < 6; b++) any |= w[oc, b] != 0;
                    if (!any) continue;
                    strategy(LeducRules.InfoSetKey(opp, oc, -1, s.History, s.HistoryLength), probs);
                    for (int a = 0; a < n; a++)
                    {
                        for (int b = 0; b < 6; b++) wa[a][oc, b] = w[oc, b] * probs[a];
                    }
                }
                else
                {
                    for (int b = 0; b < 6; b++)
                    {
                        if (w[oc, b] == 0) continue;
                        strategy(LeducRules.InfoSetKey(opp, oc, b, s.History, s.HistoryLength), probs);
                        for (int a = 0; a < n; a++) wa[a][oc, b] = w[oc, b] * probs[a];
                    }
                }
            }
            for (int a = 0; a < n; a++)
            {
                double[] c = Recurse(Child(s, legal[a]), br, ci, wa[a], strategy);
                for (int b = 0; b < 6; b++) v[b] += c[b];
            }
            return v;
        }

        private static LeducState Child(LeducState s, int action)
        {
            var c = s.Copy();
            Rules.Step(c, new[] { action }, null);
            return c;
        }

        /// <summary>一様ランダム戦略。</summary>
        public static void Uniform(ulong key, Span<float> dest)
        {
            for (int i = 0; i < dest.Length; i++) dest[i] = 1f / dest.Length;
        }
    }
}
