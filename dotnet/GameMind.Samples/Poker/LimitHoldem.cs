using System;

namespace GameMind.Samples.Poker
{
    /// <summary>
    /// ヘッズアップ・リミット・テキサスホールデムの局面。配札時に場札 5 枚も決めておき、ストリートごとに公開する。
    /// 席 0 がボタン（スモールブラインド、プリフロップで先に行動）、席 1 がビッグブラインド（フロップ以降で先に行動）。
    /// </summary>
    public sealed class HoldemState
    {
        /// <summary>手札（[player * 2 + i]、カード番号 0〜51）。</summary>
        public readonly int[] Hole = new int[4];

        /// <summary>場札 5 枚（<see cref="VisibleBoard"/> 枚だけ公開済み）。</summary>
        public readonly int[] Board = new int[5];

        /// <summary>ストリート（0 = プリフロップ、1 = フロップ、2 = ターン、3 = リバー）。</summary>
        public int Street;

        public int Turn;

        /// <summary>各プレイヤーがポットに入れたチップ。</summary>
        public readonly int[] Contrib = { 1, 2 };

        /// <summary>このストリートのベット・レイズの回数（プリフロップはビッグブラインドを 1 回と数える）。</summary>
        public int Bets = 1;

        public int ActionsInStreet;

        /// <summary>前のストリートまでのベット・レイズの合計（ポットの大きさの目安、抽象化に使う）。</summary>
        public int PreviousBets;

        public int Folded = -1;

        public bool Done;

        /// <summary>このストリートの行動履歴（1 手 2bit）。</summary>
        public uint StreetHistory;

        /// <summary>
        /// 手の強さのバケット（[player * 4 + street]、−1 = 未計算）。同じ配札から複製した局面どうしで共有し、
        /// 最初に必要になったときに 1 回だけ計算する（カードが変わる Determinize では新しく作る）。
        /// </summary>
        internal sbyte[] Buckets = NewBucketCache();

        internal static sbyte[] NewBucketCache() => new sbyte[] { -1, -1, -1, -1, -1, -1, -1, -1 };

        public int VisibleBoard => Street == 0 ? 0 : Street + 2;

        public HoldemState Copy()
        {
            var s = new HoldemState
            {
                Street = Street, Turn = Turn, Bets = Bets, ActionsInStreet = ActionsInStreet, PreviousBets = PreviousBets,
                Folded = Folded, Done = Done, StreetHistory = StreetHistory,
            };
            Array.Copy(Hole, s.Hole, 4);
            Array.Copy(Board, s.Board, 5);
            s.Contrib[0] = Contrib[0];
            s.Contrib[1] = Contrib[1];
            s.Buckets = Buckets; // カードが同じなので共有する
            return s;
        }

        internal void InvalidateBuckets() => Buckets = NewBucketCache();

        public override string ToString()
        {
            string Cards(int[] a, int from, int n)
            {
                var parts = new string[n];
                for (int i = 0; i < n; i++) parts[i] = HandEvaluator.CardName(a[from + i]);
                return string.Join(" ", parts);
            }
            return $"P0[{Cards(Hole, 0, 2)}] P1[{Cards(Hole, 2, 2)}] board[{Cards(Board, 0, VisibleBoard)}] street={Street} pot={Contrib[0]}+{Contrib[1]}";
        }
    }

    /// <summary>
    /// ヘッズアップ・リミット・テキサスホールデム（ブラインド 1/2、ベット額はプリフロップ・フロップ 2、ターン・リバー 4、各ストリートのベット上限 4 回）。
    /// 行動：0 = 降りる、1 = コール／チェック、2 = ベット／レイズ。報酬は 1 人が失いうる最大額（<see cref="MaxChips"/>）で割る。
    /// <see cref="IInfoSetKey{TState}"/> はカードの抽象化（<see cref="HoldemAbstraction"/> のバケット）を使う。
    /// </summary>
    public sealed class HoldemRules : TurnBasedRules<HoldemState, int>, IInfoSetKey<HoldemState>
    {
        public const int Fold = 0;
        public const int Call = 1;
        public const int Raise = 2;
        public const int MaxBetsPerStreet = 4;

        /// <summary>1 人がポットに入れうる最大額（2×4 + 2×4 + 4×4 + 4×4 = 48）。</summary>
        public const float MaxChips = 48f;

        public override int PlayerCount => 2;

        /// <summary>ストリートのベット額。</summary>
        public static int BetSize(int street) => street < 2 ? 2 : 4;

        /// <summary>デッキをシャッフルして手札 4 枚と場札 5 枚を配る。</summary>
        public static HoldemState Deal(IRng rng)
        {
            var s = new HoldemState();
            Span<int> deck = stackalloc int[52];
            for (int i = 0; i < 52; i++) deck[i] = i;
            // 必要な 9 枚だけ部分的に Fisher-Yates
            for (int i = 0; i < 9; i++)
            {
                int j = i + rng.NextInt(52 - i);
                int t = deck[i];
                deck[i] = deck[j];
                deck[j] = t;
            }
            for (int i = 0; i < 4; i++) s.Hole[i] = deck[i];
            for (int i = 0; i < 5; i++) s.Board[i] = deck[4 + i];
            return s;
        }

        public override HoldemState Clone(HoldemState state) => state.Copy();

        protected override int CurrentPlayer(HoldemState s) => s.Turn;

        protected override void GetLegalActions(HoldemState s, ActionBuffer<int> result)
        {
            if (s.Contrib[1 - s.Turn] > s.Contrib[s.Turn]) result.Add(Fold);
            result.Add(Call);
            if (s.Bets < MaxBetsPerStreet) result.Add(Raise);
        }

        protected override void Apply(HoldemState s, int action, IRng rng)
        {
            int p = s.Turn, o = 1 - p;
            s.StreetHistory |= (uint)action << (2 * s.ActionsInStreet);
            s.ActionsInStreet++;
            switch (action)
            {
                case Fold:
                    s.Folded = p;
                    s.Done = true;
                    return;
                case Call:
                    bool facing = s.Contrib[o] > s.Contrib[p];
                    s.Contrib[p] = s.Contrib[o];
                    // プリフロップでスモールブラインドがコールしただけなら、ビッグブラインドに選択権が残る
                    bool limp = s.Street == 0 && s.ActionsInStreet == 1;
                    if ((facing && !limp) || (!facing && s.ActionsInStreet >= 2)) EndStreet(s);
                    else s.Turn = o;
                    return;
                case Raise:
                    if (s.Bets >= MaxBetsPerStreet) throw new InvalidOperationException("Betting cap reached.");
                    s.Contrib[p] = s.Contrib[o] + BetSize(s.Street);
                    s.Bets++;
                    s.Turn = o;
                    return;
                default:
                    throw new ArgumentOutOfRangeException(nameof(action));
            }
        }

        private static void EndStreet(HoldemState s)
        {
            if (s.Street == 3)
            {
                s.Done = true;
                return;
            }
            s.PreviousBets += s.Bets;
            s.Street++;
            s.Bets = 0;
            s.ActionsInStreet = 0;
            s.StreetHistory = 0;
            s.Turn = 1;
        }

        public override bool IsTerminal(HoldemState s) => s.Done;

        public override void GetReturns(HoldemState s, Span<float> result)
        {
            float c0 = Chips(s, 0);
            result[0] = c0 / MaxChips;
            result[1] = -c0 / MaxChips;
        }

        /// <summary>終局での player の損益（チップ）。終局でなければ 0。</summary>
        public static float Chips(HoldemState s, int player)
        {
            if (!s.Done) return 0f;
            int o = 1 - player;
            if (s.Folded == player) return -s.Contrib[player];
            if (s.Folded == o) return s.Contrib[o];
            ulong board = HandEvaluator.Mask(s.Board);
            int a = HandEvaluator.Evaluate(board | HandEvaluator.CardBit(s.Hole[player * 2]) | HandEvaluator.CardBit(s.Hole[player * 2 + 1]));
            int b = HandEvaluator.Evaluate(board | HandEvaluator.CardBit(s.Hole[o * 2]) | HandEvaluator.CardBit(s.Hole[o * 2 + 1]));
            return a > b ? s.Contrib[o] : a < b ? -s.Contrib[player] : 0f;
        }

        /// <summary>observer から見えないカード（相手の手札と未公開の場札）を残りのデッキから配り直す。</summary>
        public override HoldemState Determinize(HoldemState s, int observer, IRng rng)
        {
            var c = s.Copy();
            ulong used = HandEvaluator.CardBit(s.Hole[observer * 2]) | HandEvaluator.CardBit(s.Hole[observer * 2 + 1]);
            int visible = s.VisibleBoard;
            for (int i = 0; i < visible; i++) used |= HandEvaluator.CardBit(s.Board[i]);
            int o = 1 - observer;
            c.Hole[o * 2] = Draw(rng, ref used);
            c.Hole[o * 2 + 1] = Draw(rng, ref used);
            for (int i = visible; i < 5; i++) c.Board[i] = Draw(rng, ref used);
            c.InvalidateBuckets();
            return c;
        }

        private static int Draw(IRng rng, ref ulong used)
        {
            while (true)
            {
                int card = rng.NextInt(52);
                ulong bit = HandEvaluator.CardBit(card);
                if ((used & bit) != 0) continue;
                used |= bit;
                return card;
            }
        }

        /// <summary>
        /// 抽象化した情報集合のキー：席・ストリート・手の強さのバケット・このストリートのベット回数・ベットを受けているか・
        /// 前のストリートまでのベット回数の段階（0〜2 / 3〜5 / 6〜8 / 9 以上）。
        /// 細かい行動の順序は忘れる（不完全記憶の抽象化）。自己対戦ではまれな「何度もレイズされた大きなポット」の局面も、
        /// よく現れる局面と情報集合を共有するので、少ない反復でも学習が行き届く。合法手はベット回数と「受けているか」で決まるので、
        /// 同じキーの局面では合法手が一致する。
        /// </summary>
        public ulong InfoSetKey(HoldemState s, int player)
        {
            int bucket = HoldemAbstraction.Bucket(s, player);
            if (DetailedHistory)
            {
                ulong k = s.StreetHistory;
                k |= (ulong)s.ActionsInStreet << 20;
                k |= (ulong)s.Street << 26;
                k |= (ulong)bucket << 28;
                k |= (ulong)Math.Min(s.PreviousBets, 15) << 36;
                k |= (ulong)player << 42;
                return k;
            }
            bool facing = s.Contrib[1 - player] > s.Contrib[player];
            ulong key = (ulong)s.Bets;
            key |= (facing ? 1UL : 0UL) << 3;
            key |= (ulong)Math.Min(s.PreviousBets / 3, 3) << 4;
            key |= (ulong)s.Street << 6;
            key |= (ulong)bucket << 8;
            key |= (ulong)player << 16;
            return key;
        }

        /// <param name="detailedHistory">
        /// true なら情報集合のキーにこのストリートの行動の順序と前のストリートまでのベット回数そのものを入れる（細かい抽象化）。
        /// false（既定）ならベット回数・受けているか・ポットの段階だけ（粗い抽象化、学習が速い）。
        /// </param>
        public HoldemRules(bool detailedHistory = false)
        {
            DetailedHistory = detailedHistory;
        }

        /// <summary>情報集合のキーに行動の順序まで入れるか。</summary>
        public bool DetailedHistory { get; }
    }

    /// <summary>
    /// カードの抽象化：手の強さを <see cref="BucketCount"/> 個のバケットに分ける。
    /// <list type="bullet">
    /// <item>プリフロップ：169 種類の手（ペア・スーテッド・オフスート）を、ランダムな手に対する勝率（起動時にモンテカルロで計算）の
    /// 順位（組み合わせ数で重み付けた百分位）でバケットに分ける。</item>
    /// <item>フロップ・ターン：残りの場札とランダムな相手手札をサンプリングした勝率（ドローの可能性を含む）。乱数のシードはカードから決めるので決定的。</item>
    /// <item>リバー：相手のありうる手札に対する勝率（<see cref="Stride"/> ごとに間引いた列挙）。</item>
    /// </list>
    /// バケットは同じ配札の局面どうしで共有するキャッシュに入れ、必要になったときに 1 回だけ計算する。
    /// </summary>
    public static class HoldemAbstraction
    {
        public const int BucketCount = 10;

        /// <summary>リバーの Hand Strength で相手の手札を間引く間隔（1 なら全列挙）。</summary>
        public const int Stride = 3;

        /// <summary>フロップ・ターンの勝率のサンプル数。</summary>
        public const int Rollouts = 150;

        private static readonly float[] PreflopEquity = ComputePreflopEquity();
        private static readonly sbyte[] PreflopBucket = ComputePreflopBuckets(PreflopEquity);

        /// <summary>player の現在のストリートでのバケット（0〜BucketCount−1、強いほど大きい）。</summary>
        public static int Bucket(HoldemState s, int player)
        {
            int idx = player * 4 + s.Street;
            int b = s.Buckets[idx];
            if (b >= 0) return b;
            b = ComputeBucket(s, player, s.Street);
            s.Buckets[idx] = (sbyte)b;
            return b;
        }

        /// <summary>全ストリート・両プレイヤーのバケットを先に計算して局面に入れる（並列に読む前などに使う）。</summary>
        public static void ComputeAllBuckets(HoldemState s)
        {
            for (int p = 0; p < 2; p++)
            {
                for (int street = 0; street < 4; street++) s.Buckets[p * 4 + street] = (sbyte)ComputeBucket(s, p, street);
            }
        }

        private static int ComputeBucket(HoldemState s, int player, int street)
        {
            int a = s.Hole[player * 2], b = s.Hole[player * 2 + 1];
            if (street == 0) return PreflopBucket[PreflopClass(a, b)];
            float e = Equity(a, b, s.Board, street + 2);
            return Math.Min(BucketCount - 1, (int)(e * BucketCount));
        }

        /// <summary>手札の勝率の目安（プリフロップは事前計算の値、それ以降は <see cref="Equity"/>）。</summary>
        public static float Strength(HoldemState s, int player)
        {
            int a = s.Hole[player * 2], b = s.Hole[player * 2 + 1];
            return s.Street == 0 ? PreflopEquity[PreflopClass(a, b)] : Equity(a, b, s.Board, s.VisibleBoard);
        }

        /// <summary>169 種類のプリフロップの手の番号（高いランク × 13 + 低いランク、スーテッドなら上下を入れ替える）。</summary>
        public static int PreflopClass(int a, int b)
        {
            int ra = a >> 2, rb = b >> 2;
            int hi = Math.Max(ra, rb), lo = Math.Min(ra, rb);
            bool suited = (a & 3) == (b & 3);
            return suited ? lo * 13 + hi : hi * 13 + lo;
        }

        /// <summary>公開済みの場札 visible 枚での勝率（リバーは列挙、それ以前はサンプリング）。</summary>
        public static float Equity(int h0, int h1, int[] board, int visible)
        {
            if (visible >= 5) return HandStrength(h0, h1, board, 5);
            ulong boardMask = 0;
            for (int i = 0; i < visible; i++) boardMask |= HandEvaluator.CardBit(board[i]);
            ulong mine = HandEvaluator.CardBit(h0) | HandEvaluator.CardBit(h1);
            var rng = new Xoshiro256(boardMask * 0x9E3779B97F4A7C15UL ^ mine);
            float score = 0f;
            for (int t = 0; t < Rollouts; t++)
            {
                ulong used = mine | boardMask;
                ulong opp = DrawMask(rng, ref used, 2);
                ulong rest = DrawMask(rng, ref used, 5 - visible);
                int v0 = HandEvaluator.Evaluate(boardMask | rest | mine);
                int v1 = HandEvaluator.Evaluate(boardMask | rest | opp);
                score += v0 > v1 ? 1f : v0 == v1 ? 0.5f : 0f;
            }
            return score / Rollouts;
        }

        /// <summary>今の場札で、相手のありうる手札（<see cref="Stride"/> ごとに間引く）に対する勝率（引き分けは半分）。</summary>
        public static float HandStrength(int h0, int h1, int[] board, int visible)
        {
            ulong boardMask = 0;
            for (int i = 0; i < visible; i++) boardMask |= HandEvaluator.CardBit(board[i]);
            ulong mine = HandEvaluator.CardBit(h0) | HandEvaluator.CardBit(h1);
            int myValue = HandEvaluator.Evaluate(boardMask | mine);
            ulong dead = boardMask | mine;
            int win = 0, tie = 0, total = 0, k = 0;
            for (int x = 0; x < 52; x++)
            {
                ulong bx = HandEvaluator.CardBit(x);
                if ((dead & bx) != 0) continue;
                for (int y = x + 1; y < 52; y++)
                {
                    ulong by = HandEvaluator.CardBit(y);
                    if ((dead & by) != 0) continue;
                    if (k++ % Stride != 0) continue; // 決まった間隔で間引く（乱数を使わないので決定的）
                    int v = HandEvaluator.Evaluate(boardMask | bx | by);
                    if (myValue > v) win++;
                    else if (myValue == v) tie++;
                    total++;
                }
            }
            return (win + 0.5f * tie) / total;
        }

        private static float[] ComputePreflopEquity()
        {
            // 169 種類それぞれについて、ランダムな相手と場札で 600 回対戦した勝率（固定シードで決定的）
            var equity = new float[169];
            var rng = new Xoshiro256(0x5EED0FE00DUL);
            for (int hi = 0; hi < 13; hi++)
            {
                for (int lo = 0; lo <= hi; lo++)
                {
                    for (int suited = 0; suited < 2; suited++)
                    {
                        if (hi == lo && suited == 1) continue;
                        int a = hi * 4, b = lo * 4 + (suited == 1 ? 0 : 1);
                        equity[PreflopClass(a, b)] = Rollout(a, b, 600, rng);
                    }
                }
            }
            return equity;
        }

        private static sbyte[] ComputePreflopBuckets(float[] equity)
        {
            // 組み合わせ数（ペア 6、スーテッド 4、オフスート 12）で重み付けた百分位でバケットに分ける
            var order = new int[169];
            var weight = new int[169];
            for (int i = 0; i < 169; i++)
            {
                order[i] = i;
                int hi = i / 13, lo = i % 13;
                weight[i] = hi == lo ? 6 : hi < lo ? 4 : 12;
            }
            Array.Sort(order, (x, y) => equity[x].CompareTo(equity[y]));
            var buckets = new sbyte[169];
            int cumulative = 0;
            for (int k = 0; k < 169; k++)
            {
                int c = order[k];
                buckets[c] = (sbyte)Math.Min(BucketCount - 1, (cumulative + weight[c] / 2) * BucketCount / 1326);
                cumulative += weight[c];
            }
            return buckets;
        }

        private static float Rollout(int a, int b, int trials, IRng rng)
        {
            ulong mine = HandEvaluator.CardBit(a) | HandEvaluator.CardBit(b);
            float score = 0f;
            for (int t = 0; t < trials; t++)
            {
                ulong used = mine;
                ulong opp = DrawMask(rng, ref used, 2);
                ulong board = DrawMask(rng, ref used, 5);
                int v0 = HandEvaluator.Evaluate(board | mine);
                int v1 = HandEvaluator.Evaluate(board | opp);
                score += v0 > v1 ? 1f : v0 == v1 ? 0.5f : 0f;
            }
            return score / trials;
        }

        private static ulong DrawMask(IRng rng, ref ulong used, int n)
        {
            ulong m = 0;
            while (n > 0)
            {
                ulong bit = HandEvaluator.CardBit(rng.NextInt(52));
                if ((used & bit) != 0) continue;
                used |= bit;
                m |= bit;
                n--;
            }
            return m;
        }
    }

    /// <summary>比較用の固定戦略ボット。</summary>
    public static class HoldemBots
    {
        /// <summary>常にコール（チェック）する。</summary>
        public static int AlwaysCall(HoldemState s) => HoldemRules.Call;

        /// <summary>常にレイズ（上限ならコール）する。</summary>
        public static int AlwaysRaise(HoldemState s) => s.Bets < HoldemRules.MaxBetsPerStreet ? HoldemRules.Raise : HoldemRules.Call;

        /// <summary>手役の強さだけで判断する：強ければレイズ、中くらいならコール、弱ければ（ベットされていれば）降りる。</summary>
        public static int HandStrengthOnly(HoldemState s)
        {
            float hs = HoldemAbstraction.Strength(s, s.Turn);
            bool facing = s.Contrib[1 - s.Turn] > s.Contrib[s.Turn];
            if (hs > 0.75f && s.Bets < HoldemRules.MaxBetsPerStreet) return HoldemRules.Raise;
            if (hs > 0.45f || !facing) return HoldemRules.Call;
            return HoldemRules.Fold;
        }
    }
}
