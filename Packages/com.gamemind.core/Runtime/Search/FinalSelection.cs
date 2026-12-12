using System;

namespace GameMind
{
    /// <summary>最終手の選び方の共通部品（<see cref="Mcts{TState,TAction,TRules,TEval}"/> とルート並列探索で共有する）。</summary>
    internal static class FinalSelection
    {
        /// <summary>
        /// visits[start..start+count) から、訪問回数の 1/t 乗に比例して 1 つ選び、start からの位置を返す（訪問がなければ −1）。
        /// 最大の訪問回数で割ってから累乗するので、t が小さく訪問が多くても double を超えない
        /// （そのまま累乗すると無限大になり、NaN の比較で最後の手を選んでいた）。
        /// </summary>
        public static int SampleByVisits(int[] visits, int start, int count, double t, IRng rng)
        {
            int maxN = 0;
            for (int i = 0; i < count; i++) maxN = Math.Max(maxN, visits[start + i]);
            if (maxN <= 0) return -1;
            double inv = 1.0 / t;
            double total = 0;
            for (int i = 0; i < count; i++)
            {
                int v = visits[start + i];
                if (v > 0) total += Math.Pow((double)v / maxN, inv);
            }
            double r = rng.NextDouble() * total;
            int last = -1;
            for (int i = 0; i < count; i++)
            {
                int v = visits[start + i];
                if (v <= 0) continue;
                last = i;
                r -= Math.Pow((double)v / maxN, inv);
                if (r < 0) return i;
            }
            return last;
        }

        /// <summary>
        /// 意図的なミス：best 以外の訪問済みの手を訪問回数に比例して選び、その位置を返す（候補がなければ best）。
        /// </summary>
        public static int Mistake(int[] visits, int start, int count, int best, IRng rng)
        {
            int total = 0;
            for (int i = 0; i < count; i++)
            {
                if (i != best) total += visits[start + i];
            }
            if (total <= 0) return best;
            int r = rng.NextInt(total);
            for (int i = 0; i < count; i++)
            {
                if (i == best) continue;
                r -= visits[start + i];
                if (r < 0) return i;
            }
            return best;
        }
    }
}
