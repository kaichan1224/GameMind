using System;

namespace GameMind.Samples.Poker
{
    /// <summary>
    /// 5〜7 枚のポーカーの役判定（ルックアップテーブル方式）。
    /// <para>
    /// カードは 0〜51（ランク × 4 + スート、ランク 0 = 2 … 12 = A）。手は 64bit のマスク（ビット = スート × 16 + ランク）で表し、
    /// スートごとの 13bit のランク集合に分けて判定する。13bit の全パターン（8192 通り）について
    /// 「最上位ランク」「ビット数」「ストレートの最上位」「上位 5 ランクの詰め合わせ」を事前計算した表を引くだけで、
    /// 分岐の少ない数十命令で 7 枚の役が決まる。割り当てはない。
    /// </para>
    /// 戻り値は大きいほど強い整数（役の種類 × 2^20 ＋ 同じ役の中の比較用のランク列）。
    /// </summary>
    public static class HandEvaluator
    {
        public const int HighCard = 0, Pair = 1, TwoPair = 2, Trips = 3, Straight = 4, Flush = 5, FullHouse = 6, Quads = 7, StraightFlush = 8;

        private const int CategoryShift = 20;
        private static readonly byte[] HighBit = new byte[8192];
        private static readonly byte[] BitCount = new byte[8192];
        private static readonly byte[] StraightTop = new byte[8192]; // ストレートの最上位ランク + 1（なければ 0）
        private static readonly int[] Top5 = new int[8192];          // 上位 5 ランクを 4bit ずつ詰めた値

        static HandEvaluator()
        {
            for (int m = 1; m < 8192; m++)
            {
                int hb = 0, cnt = 0;
                for (int r = 0; r < 13; r++)
                {
                    if ((m & (1 << r)) != 0)
                    {
                        hb = r;
                        cnt++;
                    }
                }
                HighBit[m] = (byte)hb;
                BitCount[m] = (byte)cnt;
                int top = 0;
                for (int hi = 12; hi >= 4 && top == 0; hi--)
                {
                    int need = 0x1F << (hi - 4);
                    if ((m & need) == need) top = hi + 1;
                }
                if (top == 0 && (m & 0x100F) == 0x100F) top = 3 + 1; // A-2-3-4-5（最上位は 5）
                StraightTop[m] = (byte)top;
                int packed = 0, taken = 0;
                for (int r = 12; r >= 0 && taken < 5; r--)
                {
                    if ((m & (1 << r)) == 0) continue;
                    packed = (packed << 4) | r;
                    taken++;
                }
                packed <<= 4 * (5 - taken);
                Top5[m] = packed;
            }
        }

        /// <summary>カード番号 → マスクのビット。</summary>
        public static ulong CardBit(int card) => 1UL << ((card & 3) * 16 + (card >> 2));

        /// <summary>役の種類（<see cref="HighCard"/>〜<see cref="StraightFlush"/>）。</summary>
        public static int Category(int value) => value >> CategoryShift;

        /// <summary>手（5〜7 枚のマスク）の強さ。</summary>
        public static int Evaluate(ulong cards)
        {
            int c = (int)(cards & 0x1FFF);
            int d = (int)((cards >> 16) & 0x1FFF);
            int h = (int)((cards >> 32) & 0x1FFF);
            int s = (int)((cards >> 48) & 0x1FFF);

            int flushSuit = BitCount[c] >= 5 ? c : BitCount[d] >= 5 ? d : BitCount[h] >= 5 ? h : BitCount[s] >= 5 ? s : 0;
            if (flushSuit != 0)
            {
                int sf = StraightTop[flushSuit];
                if (sf != 0) return (StraightFlush << CategoryShift) | sf;
            }

            int ranks = c | d | h | s;
            int quads = c & d & h & s;
            if (quads != 0)
            {
                int q = HighBit[quads];
                return (Quads << CategoryShift) | (q << 4) | HighBit[ranks & ~(1 << q)];
            }
            int ge3 = (c & d & h) | (c & d & s) | (c & h & s) | (d & h & s);
            int ge2 = (c & d) | (c & h) | (c & s) | (d & h) | (d & s) | (h & s);
            if (ge3 != 0)
            {
                int t = HighBit[ge3];
                int rest = ge2 & ~(1 << t);
                if (rest != 0) return (FullHouse << CategoryShift) | (t << 4) | HighBit[rest];
            }
            if (flushSuit != 0) return (Flush << CategoryShift) | Top5[flushSuit];
            int st = StraightTop[ranks];
            if (st != 0) return (Straight << CategoryShift) | st;
            if (ge3 != 0)
            {
                int t = HighBit[ge3];
                return (Trips << CategoryShift) | (t << 8) | (Top5[ranks & ~(1 << t)] >> 12);
            }
            if (BitCount[ge2] >= 2)
            {
                int p1 = HighBit[ge2];
                int p2 = HighBit[ge2 & ~(1 << p1)];
                return (TwoPair << CategoryShift) | (p1 << 8) | (p2 << 4) | HighBit[ranks & ~(1 << p1) & ~(1 << p2)];
            }
            if (ge2 != 0)
            {
                int p = HighBit[ge2];
                return (Pair << CategoryShift) | (p << 12) | (Top5[ranks & ~(1 << p)] >> 8);
            }
            return (HighCard << CategoryShift) | Top5[ranks];
        }

        /// <summary>カードの文字列（例 "As", "Td"）。</summary>
        public static string CardName(int card) => "23456789TJQKA"[card >> 2].ToString() + "cdhs"[card & 3];

        /// <summary>"As Kd" のような文字列からカード番号の配列を作る。</summary>
        public static int[] ParseCards(string text)
        {
            var parts = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var cards = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                int r = "23456789TJQKA".IndexOf(parts[i][0]);
                int s = "cdhs".IndexOf(parts[i][1]);
                if (r < 0 || s < 0) throw new ArgumentException($"Bad card '{parts[i]}'.");
                cards[i] = r * 4 + s;
            }
            return cards;
        }

        /// <summary>カード番号の並びのマスク。</summary>
        public static ulong Mask(ReadOnlySpan<int> cards)
        {
            ulong m = 0;
            for (int i = 0; i < cards.Length; i++) m |= CardBit(cards[i]);
            return m;
        }
    }
}
