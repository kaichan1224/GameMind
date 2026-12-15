using System;
using System.Collections.Generic;
using System.Text;

namespace GameMind.Optimization
{
    /// <summary>
    /// 品目の組み合わせの空間：N 種類の品目から、合計 <see cref="Size"/> 個を、品目ごとの上限の枚数まで選ぶ
    /// （パーティの編成、デッキ、装備の組み合わせなど）。
    /// <para>候補は <c>int[]</c>（長さ N、品目ごとの枚数、合計は <see cref="Size"/>）。順番は区別しない。</para>
    /// <para>近傍は「1 枚抜いて別の品目を 1 枚入れる」入れ替えを、strength に比例した回数（1 回以上）行う。</para>
    /// </summary>
    public sealed class CombinationSpace : ISearchSpace<int[]>
    {
        private readonly int[] maxCopies;
        private readonly string[] names;
        private readonly int[] initial;

        /// <param name="itemCount">品目の種類の数。</param>
        /// <param name="size">選ぶ合計の数。</param>
        /// <param name="maxCopies">品目ごとの上限の枚数（すべて同じ）。重複なしなら 1。</param>
        /// <param name="names">品目の名前（null なら番号）。</param>
        /// <param name="initial">出発点の枚数（null なら番号の小さい品目から詰めたもの）。</param>
        public CombinationSpace(int itemCount, int size, int maxCopies = 1, IReadOnlyList<string> names = null, int[] initial = null)
            : this(Fill(itemCount, maxCopies), size, names, initial)
        {
        }

        /// <param name="maxCopies">品目ごとの上限の枚数（0 ならその品目は使わない）。</param>
        /// <param name="size">選ぶ合計の数。</param>
        /// <param name="names">品目の名前（null なら番号）。</param>
        /// <param name="initial">出発点の枚数（null なら番号の小さい品目から詰めたもの）。</param>
        public CombinationSpace(int[] maxCopies, int size, IReadOnlyList<string> names = null, int[] initial = null)
        {
            if (maxCopies == null) throw new ArgumentNullException(nameof(maxCopies));
            if (maxCopies.Length == 0) throw new ArgumentException("at least one item is required", nameof(maxCopies));
            long capacity = 0;
            for (int i = 0; i < maxCopies.Length; i++)
            {
                if (maxCopies[i] < 0) throw new ArgumentException("maxCopies must be >= 0", nameof(maxCopies));
                capacity += maxCopies[i];
            }
            if (size <= 0) throw new ArgumentOutOfRangeException(nameof(size), "size must be positive");
            if (size > capacity) throw new ArgumentException("size " + size + " exceeds the total of maxCopies " + capacity, nameof(size));
            if (names != null && names.Count != maxCopies.Length) throw new ArgumentException("names must have one entry per item", nameof(names));
            this.maxCopies = (int[])maxCopies.Clone();
            Size = size;
            this.names = new string[maxCopies.Length];
            for (int i = 0; i < this.names.Length; i++) this.names[i] = names != null ? names[i] : i.ToString();
            if (initial != null)
            {
                if (!IsValid(initial)) throw new ArgumentException("initial is not a valid combination", nameof(initial));
                this.initial = (int[])initial.Clone();
            }
            else
            {
                this.initial = new int[maxCopies.Length];
                int left = size;
                for (int i = 0; i < maxCopies.Length && left > 0; i++)
                {
                    int take = Math.Min(left, maxCopies[i]);
                    this.initial[i] = take;
                    left -= take;
                }
            }
        }

        /// <summary>品目の種類の数。</summary>
        public int ItemCount => maxCopies.Length;

        /// <summary>選ぶ合計の数。</summary>
        public int Size { get; }

        /// <summary>品目 i の上限の枚数。</summary>
        public int MaxCopies(int item) => maxCopies[item];

        /// <summary>品目 i の名前。</summary>
        public string Name(int item) => names[item];

        /// <inheritdoc />
        public int[] Initial => (int[])initial.Clone();

        /// <summary>枚数の組が、長さ・上限・合計の条件を満たすか。</summary>
        public bool IsValid(int[] counts)
        {
            if (counts == null || counts.Length != maxCopies.Length) return false;
            int sum = 0;
            for (int i = 0; i < counts.Length; i++)
            {
                if (counts[i] < 0 || counts[i] > maxCopies[i]) return false;
                sum += counts[i];
            }
            return sum == Size;
        }

        /// <summary>枚数の組を、品目の番号の並び（枚数ぶん繰り返す、番号の小さい順）にする。</summary>
        public int[] ToItems(int[] counts)
        {
            Check(counts);
            var items = new int[Size];
            int k = 0;
            for (int i = 0; i < counts.Length; i++)
                for (int c = 0; c < counts[i]; c++) items[k++] = i;
            return items;
        }

        /// <summary>品目の番号の並びを枚数の組にする（条件を満たさなければ例外）。</summary>
        public int[] FromItems(IReadOnlyList<int> items)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            var counts = new int[maxCopies.Length];
            for (int i = 0; i < items.Count; i++)
            {
                int it = items[i];
                if (it < 0 || it >= counts.Length) throw new ArgumentOutOfRangeException(nameof(items), "item out of range: " + it);
                counts[it]++;
            }
            if (!IsValid(counts)) throw new ArgumentException("the items do not form a valid combination", nameof(items));
            return counts;
        }

        /// <summary>
        /// すべての組み合わせを列挙する（番号の辞書順）。limit を超えるなら例外（総当たりの答え合わせ用。数が多い空間では使わない）。
        /// </summary>
        public List<int[]> EnumerateAll(int limit = 100000)
        {
            var list = new List<int[]>();
            var counts = new int[maxCopies.Length];
            Enumerate(0, Size, counts, list, limit);
            return list;
        }

        private void Enumerate(int item, int left, int[] counts, List<int[]> list, int limit)
        {
            if (left == 0)
            {
                if (list.Count >= limit) throw new InvalidOperationException("more than " + limit + " combinations");
                list.Add((int[])counts.Clone());
                return;
            }
            if (item >= counts.Length) return;
            int max = Math.Min(left, maxCopies[item]);
            for (int c = max; c >= 0; c--)
            {
                counts[item] = c;
                Enumerate(item + 1, left - c, counts, list, limit);
            }
            counts[item] = 0;
        }

        /// <inheritdoc />
        public int[] Sample(IRng rng)
        {
            var counts = new int[maxCopies.Length];
            for (int k = 0; k < Size; k++) AddRandom(counts, -1, rng);
            return counts;
        }

        /// <inheritdoc />
        public int[] Neighbor(int[] candidate, double strength, IRng rng)
        {
            Check(candidate);
            SpaceUtil.CheckStrength(strength);
            var counts = (int[])candidate.Clone();
            int swaps = Math.Max(1, (int)Math.Round(Math.Min(1.0, strength) * Size));
            for (int s = 0; s < swaps; s++)
            {
                int removed = PickWeighted(counts, rng);
                counts[removed]--;
                if (!AddRandom(counts, removed, rng)) counts[removed]++;
            }
            return counts;
        }

        /// <summary>両親に共通の枚数を残し、残りを両親のどちらかにある品目から、それでも足りなければ全体から埋める。</summary>
        public int[] Crossover(int[] a, int[] b, IRng rng)
        {
            Check(a);
            Check(b);
            var counts = new int[maxCopies.Length];
            var extra = new int[maxCopies.Length];
            int total = 0, extraTotal = 0;
            for (int i = 0; i < counts.Length; i++)
            {
                counts[i] = Math.Min(a[i], b[i]);
                total += counts[i];
                extra[i] = Math.Max(a[i], b[i]) - counts[i];
                extraTotal += extra[i];
            }
            while (total < Size && extraTotal > 0)
            {
                int i = PickWeighted(extra, rng);
                extra[i]--;
                extraTotal--;
                if (counts[i] >= maxCopies[i]) continue;
                counts[i]++;
                total++;
            }
            while (total < Size)
            {
                AddRandom(counts, -1, rng);
                total++;
            }
            return counts;
        }

        /// <inheritdoc />
        public string Key(int[] candidate)
        {
            Check(candidate);
            var sb = new StringBuilder();
            for (int i = 0; i < candidate.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(candidate[i]);
            }
            return sb.ToString();
        }

        /// <inheritdoc />
        public string Describe(int[] candidate)
        {
            Check(candidate);
            var sb = new StringBuilder();
            for (int i = 0; i < candidate.Length; i++)
            {
                if (candidate[i] == 0) continue;
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(names[i]);
                if (candidate[i] > 1) sb.Append(" ×").Append(candidate[i]);
            }
            return sb.ToString();
        }

        /// <summary>上限に達していない品目（exclude 以外）から一様に 1 枚足す。足せなければ偽。</summary>
        private bool AddRandom(int[] counts, int exclude, IRng rng)
        {
            int open = 0;
            for (int i = 0; i < counts.Length; i++)
                if (i != exclude && counts[i] < maxCopies[i]) open++;
            if (open == 0) return false;
            int r = rng.NextInt(open);
            for (int i = 0; i < counts.Length; i++)
            {
                if (i == exclude || counts[i] >= maxCopies[i]) continue;
                if (r-- == 0)
                {
                    counts[i]++;
                    return true;
                }
            }
            return false;
        }

        /// <summary>枚数に比例して品目を 1 つ選ぶ（合計は 1 以上）。</summary>
        private static int PickWeighted(int[] counts, IRng rng)
        {
            int total = 0;
            for (int i = 0; i < counts.Length; i++) total += counts[i];
            int r = rng.NextInt(total);
            for (int i = 0; i < counts.Length; i++)
            {
                r -= counts[i];
                if (r < 0) return i;
            }
            return counts.Length - 1;
        }

        private static int[] Fill(int n, int value)
        {
            if (n <= 0) throw new ArgumentOutOfRangeException(nameof(n), "itemCount must be positive");
            if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value), "maxCopies must be positive");
            var a = new int[n];
            for (int i = 0; i < n; i++) a[i] = value;
            return a;
        }

        private void Check(int[] counts)
        {
            if (!IsValid(counts)) throw new ArgumentException("not a valid combination for this space", nameof(counts));
        }
    }

    /// <summary>
    /// 並び順の空間：0〜N−1 の順列（行動の順番、ステージの並び、ビルド順など）。
    /// 近傍は 2 点の入れ替えか 1 つの挿し直しを、strength に比例した回数（1 回以上）行う。交叉は順序交叉（OX）。
    /// </summary>
    public sealed class PermutationSpace : ISearchSpace<int[]>
    {
        private readonly int[] initial;
        private readonly string[] names;

        /// <param name="length">並べる要素の数（2 以上）。</param>
        /// <param name="names">要素の名前（null なら番号）。</param>
        /// <param name="initial">出発点の並び（null なら 0, 1, 2, …）。</param>
        public PermutationSpace(int length, IReadOnlyList<string> names = null, int[] initial = null)
        {
            if (length < 2) throw new ArgumentOutOfRangeException(nameof(length), "length must be >= 2");
            if (names != null && names.Count != length) throw new ArgumentException("names must have one entry per element", nameof(names));
            Length = length;
            this.names = new string[length];
            for (int i = 0; i < length; i++) this.names[i] = names != null ? names[i] : i.ToString();
            if (initial != null)
            {
                if (!IsValid(initial)) throw new ArgumentException("initial is not a permutation", nameof(initial));
                this.initial = (int[])initial.Clone();
            }
            else
            {
                this.initial = new int[length];
                for (int i = 0; i < length; i++) this.initial[i] = i;
            }
        }

        /// <summary>要素の数。</summary>
        public int Length { get; }

        /// <inheritdoc />
        public int[] Initial => (int[])initial.Clone();

        /// <summary>0〜N−1 をちょうど 1 回ずつ含むか。</summary>
        public bool IsValid(int[] order)
        {
            if (order == null || order.Length != Length) return false;
            var seen = new bool[Length];
            for (int i = 0; i < order.Length; i++)
            {
                int v = order[i];
                if (v < 0 || v >= Length || seen[v]) return false;
                seen[v] = true;
            }
            return true;
        }

        /// <inheritdoc />
        public int[] Sample(IRng rng)
        {
            var p = Initial;
            rng.Shuffle(new Span<int>(p));
            return p;
        }

        /// <inheritdoc />
        public int[] Neighbor(int[] candidate, double strength, IRng rng)
        {
            Check(candidate);
            SpaceUtil.CheckStrength(strength);
            var p = (int[])candidate.Clone();
            int moves = Math.Max(1, (int)Math.Round(Math.Min(1.0, strength) * Length / 2.0));
            for (int m = 0; m < moves; m++)
            {
                int i = rng.NextInt(Length);
                int j = rng.NextInt(Length - 1);
                if (j >= i) j++;
                if (rng.NextInt(2) == 0)
                {
                    int t = p[i];
                    p[i] = p[j];
                    p[j] = t;
                }
                else
                {
                    // i の要素を抜いて j の位置に挿し直す
                    int v = p[i];
                    if (i < j) Array.Copy(p, i + 1, p, i, j - i);
                    else Array.Copy(p, j, p, j + 1, i - j);
                    p[j] = v;
                }
            }
            return p;
        }

        /// <summary>順序交叉（OX）：a の連続した区間をそのまま残し、残りを b の順に埋める。</summary>
        public int[] Crossover(int[] a, int[] b, IRng rng)
        {
            Check(a);
            Check(b);
            int lo = rng.NextInt(Length), hi = rng.NextInt(Length);
            if (lo > hi)
            {
                int t = lo;
                lo = hi;
                hi = t;
            }
            var child = new int[Length];
            var used = new bool[Length];
            for (int i = lo; i <= hi; i++)
            {
                child[i] = a[i];
                used[a[i]] = true;
            }
            int k = (hi + 1) % Length;
            for (int n = 0; n < Length; n++)
            {
                int v = b[(hi + 1 + n) % Length];
                if (used[v]) continue;
                child[k] = v;
                used[v] = true;
                k = (k + 1) % Length;
            }
            return child;
        }

        /// <inheritdoc />
        public string Key(int[] candidate)
        {
            Check(candidate);
            return string.Join(",", candidate);
        }

        /// <inheritdoc />
        public string Describe(int[] candidate)
        {
            Check(candidate);
            var sb = new StringBuilder();
            for (int i = 0; i < candidate.Length; i++)
            {
                if (i > 0) sb.Append(" → ");
                sb.Append(names[candidate[i]]);
            }
            return sb.ToString();
        }

        private void Check(int[] order)
        {
            if (!IsValid(order)) throw new ArgumentException("not a permutation of this length", nameof(order));
        }
    }
}
