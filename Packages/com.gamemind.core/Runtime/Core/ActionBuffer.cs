using System;
using System.Collections.Generic;

namespace GameMind
{
    /// <summary>
    /// 探索のホットパスで使い回す可変長バッファ。<see cref="List{T}"/> と違い、
    /// 要素への ref アクセスと Span 化ができ、Clear しても容量を保つ。
    /// 合法手・アクティブプレイヤーなどの受け渡しに使う。
    /// </summary>
    public sealed class ActionBuffer<T>
    {
        private T[] items;
        private int count;

        public ActionBuffer(int capacity = 16)
        {
            items = new T[capacity < 1 ? 1 : capacity];
        }

        /// <summary>要素数。</summary>
        public int Count => count;

        /// <summary>確保済みの容量。</summary>
        public int Capacity => items.Length;

        /// <summary>i 番目の要素への参照。</summary>
        public ref T this[int index]
        {
            get
            {
                if ((uint)index >= (uint)count) ThrowIndex(index);
                return ref items[index];
            }
        }

        /// <summary>末尾に追加する。容量が足りないときだけ配列を拡張する。</summary>
        public void Add(T item)
        {
            if (count == items.Length) Array.Resize(ref items, items.Length * 2);
            items[count++] = item;
        }

        /// <summary>要素数を 0 にする（容量は保つ）。</summary>
        public void Clear() => count = 0;

        /// <summary>先頭の newCount 個だけを残す（容量は保つ）。newCount が要素数以上なら何もしない。</summary>
        public void Truncate(int newCount)
        {
            if (newCount < 0) throw new ArgumentOutOfRangeException(nameof(newCount));
            if (newCount < count) count = newCount;
        }

        /// <summary>少なくとも capacity 個を割り当てなしで保持できるようにする。</summary>
        public void EnsureCapacity(int capacity)
        {
            if (items.Length < capacity)
            {
                int n = items.Length;
                while (n < capacity) n *= 2;
                Array.Resize(ref items, n);
            }
        }

        public Span<T> AsSpan() => new Span<T>(items, 0, count);

        public ReadOnlySpan<T> AsReadOnlySpan() => new ReadOnlySpan<T>(items, 0, count);

        /// <summary>等価な要素の位置。見つからなければ -1。</summary>
        public int IndexOf(T item)
        {
            var eq = EqualityComparer<T>.Default;
            for (int i = 0; i < count; i++)
            {
                if (eq.Equals(items[i], item)) return i;
            }
            return -1;
        }

        /// <summary>他のバッファの内容で置き換える。</summary>
        public void CopyFrom(ActionBuffer<T> other)
        {
            EnsureCapacity(other.count);
            Array.Copy(other.items, items, other.count);
            count = other.count;
        }

        private void ThrowIndex(int index)
        {
            throw new ArgumentOutOfRangeException(nameof(index), $"index {index} is out of range (Count = {count}).");
        }
    }
}
