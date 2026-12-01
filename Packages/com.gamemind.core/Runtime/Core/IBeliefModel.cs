using System;

namespace GameMind
{
    /// <summary>
    /// 信念モデル：観測者から見えない情報を「もっともらしく」サンプリングする。
    /// <see cref="IGameRules{TState,TAction}.Determinize"/>（多くは一様ランダム）の代わりに探索の決定化で使われる。
    /// 使用率などの統計（<see cref="UsageStatistics"/>）や、学習した隠し情報予測ヘッドから実装する。
    /// <para>実装はスレッドセーフ（読み取り専用）にする。ルート並列探索では複数スレッドから同時に呼ばれる。</para>
    /// </summary>
    public interface IBeliefModel<TState>
    {
        /// <summary>
        /// observer から見えない情報をサンプリングし直したコピーを返す。元の state を変更してはいけない。
        /// observer の合法手と観測できる情報は保たなければならない。
        /// </summary>
        TState Sample(TState state, int observer, IRng rng);
    }

    /// <summary>
    /// 統計による信念モデルの部品。グループ（例：キャラクターの種類）ごとに、項目（例：技）が使われた回数を数え、
    /// 「まだ見えていない項目」を使用率に比例してサンプリングする。
    /// <para>記録（<see cref="Record"/>）は探索の外で行い、探索中は読み取りだけにする（スレッドセーフ）。</para>
    /// </summary>
    public sealed class UsageStatistics
    {
        private readonly float[] counts; // [group * itemCount + item]
        private readonly float prior;

        /// <param name="groupCount">グループの数。</param>
        /// <param name="itemCount">項目の数（全グループ共通の番号）。</param>
        /// <param name="prior">観測がない項目にも与える仮の回数（ラプラス平滑化）。</param>
        public UsageStatistics(int groupCount, int itemCount, float prior = 1f)
        {
            if (groupCount <= 0) throw new ArgumentOutOfRangeException(nameof(groupCount));
            if (itemCount <= 0) throw new ArgumentOutOfRangeException(nameof(itemCount));
            GroupCount = groupCount;
            ItemCount = itemCount;
            this.prior = prior;
            counts = new float[groupCount * itemCount];
        }

        public int GroupCount { get; }

        public int ItemCount { get; }

        /// <summary>group で item が使われた（持っていた）ことを weight 回分記録する。</summary>
        public void Record(int group, int item, float weight = 1f)
        {
            counts[group * ItemCount + item] += weight;
        }

        /// <summary>group における item の重み（記録回数 + 平滑化）。</summary>
        public float Weight(int group, int item) => counts[group * ItemCount + item] + prior;

        /// <summary>
        /// candidates の中から、known に含まれない項目を destination.Length 個、重複なしで重みに比例してサンプリングする。
        /// 割り当ては発生しない（scratch は candidates.Length 以上の長さの作業領域）。
        /// </summary>
        /// <returns>書き込んだ個数（候補が足りなければ destination.Length より少ない）。</returns>
        public int SampleDistinct(int group, ReadOnlySpan<int> candidates, ReadOnlySpan<int> known, Span<int> destination, Span<float> scratch, IRng rng)
        {
            int n = candidates.Length;
            if (scratch.Length < n) throw new ArgumentException("scratch is too small.", nameof(scratch));
            float total = 0f;
            for (int i = 0; i < n; i++)
            {
                int item = candidates[i];
                bool isKnown = false;
                for (int k = 0; k < known.Length; k++)
                {
                    if (known[k] == item) { isKnown = true; break; }
                }
                float w = isKnown ? 0f : Weight(group, item);
                scratch[i] = w;
                total += w;
            }
            int written = 0;
            while (written < destination.Length && total > 0f)
            {
                float r = rng.NextFloat() * total;
                int pick = -1;
                for (int i = 0; i < n; i++)
                {
                    if (scratch[i] <= 0f) continue;
                    pick = i;
                    r -= scratch[i];
                    if (r < 0f) break;
                }
                if (pick < 0) break;
                destination[written++] = candidates[pick];
                total -= scratch[pick];
                scratch[pick] = 0f;
            }
            return written;
        }
    }
}
