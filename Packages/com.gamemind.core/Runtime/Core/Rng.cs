using System;

namespace GameMind
{
    /// <summary>
    /// GameMind 全体で使う乱数源。ルール・探索・学習はすべてこれを外から受け取り、
    /// シード固定で完全に再現できるようにする（System.Random はランタイムごとに実装が違うため使わない）。
    /// 実装はスレッドセーフではない。スレッドごとに作るか <see cref="Xoshiro256.Fork"/> で分ける。
    /// </summary>
    public interface IRng
    {
        /// <summary>64bit の一様乱数。</summary>
        ulong NextULong();

        /// <summary>[0, maxExclusive) の一様な整数。</summary>
        int NextInt(int maxExclusive);

        /// <summary>[0, 1) の一様な float。</summary>
        float NextFloat();

        /// <summary>[0, 1) の一様な double。</summary>
        double NextDouble();
    }

    /// <summary>
    /// xoshiro256** による高速で高品質な乱数。状態は 4 個の ulong だけで、割り当ては発生しない。
    /// </summary>
    public sealed class Xoshiro256 : IRng
    {
        private ulong s0, s1, s2, s3;

        public Xoshiro256(ulong seed)
        {
            Reseed(seed);
        }

        /// <summary>シードを設定し直す。同じシードからは同じ系列が得られる。</summary>
        public void Reseed(ulong seed)
        {
            ulong x = seed;
            s0 = SplitMix64(ref x);
            s1 = SplitMix64(ref x);
            s2 = SplitMix64(ref x);
            s3 = SplitMix64(ref x);
            if ((s0 | s1 | s2 | s3) == 0) s0 = 1;
        }

        /// <summary>この乱数から独立した系列の新しい乱数を作る（スレッドごとの乱数に使う）。</summary>
        public Xoshiro256 Fork() => new Xoshiro256(NextULong());

        private static ulong SplitMix64(ref ulong x)
        {
            unchecked
            {
                ulong z = (x += 0x9E3779B97F4A7C15UL);
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        private static ulong Rotl(ulong x, int k) => (x << k) | (x >> (64 - k));

        public ulong NextULong()
        {
            unchecked
            {
                ulong result = Rotl(s1 * 5, 7) * 9;
                ulong t = s1 << 17;
                s2 ^= s0;
                s3 ^= s1;
                s1 ^= s2;
                s0 ^= s3;
                s2 ^= t;
                s3 = Rotl(s3, 45);
                return result;
            }
        }

        public int NextInt(int maxExclusive)
        {
            if (maxExclusive <= 0) throw new ArgumentOutOfRangeException(nameof(maxExclusive));
            // Lemire の偏りのない乗算法
            unchecked
            {
                uint range = (uint)maxExclusive;
                ulong m = (ulong)(uint)(NextULong() >> 32) * range;
                uint low = (uint)m;
                if (low < range)
                {
                    uint threshold = (0u - range) % range;
                    while (low < threshold)
                    {
                        m = (ulong)(uint)(NextULong() >> 32) * range;
                        low = (uint)m;
                    }
                }
                return (int)(m >> 32);
            }
        }

        public float NextFloat() => (NextULong() >> 40) * (1.0f / 16777216.0f);

        public double NextDouble() => (NextULong() >> 11) * (1.0 / 9007199254740992.0);
    }

    /// <summary>乱数から各種分布をサンプリングする補助関数。</summary>
    public static class RngExtensions
    {
        /// <summary>標準正規分布（Box-Muller）。</summary>
        public static float NextGaussian(this IRng rng)
        {
            double u1 = 1.0 - rng.NextDouble();
            double u2 = rng.NextDouble();
            return (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
        }

        /// <summary>標準 Gumbel 分布。Gumbel AlphaZero のルート選択で使う。</summary>
        public static float NextGumbel(this IRng rng)
        {
            double u = rng.NextDouble();
            if (u < 1e-300) u = 1e-300;
            return (float)(-Math.Log(-Math.Log(u) + 1e-300));
        }

        /// <summary>Gamma(alpha, 1) 分布（Marsaglia-Tsang 法）。Dirichlet ノイズの生成に使う。</summary>
        public static double NextGamma(this IRng rng, double alpha)
        {
            if (alpha <= 0) throw new ArgumentOutOfRangeException(nameof(alpha));
            if (alpha < 1.0)
            {
                // alpha < 1 は alpha + 1 からサンプリングして補正する
                double u = rng.NextDouble();
                return NextGamma(rng, alpha + 1.0) * Math.Pow(u < 1e-300 ? 1e-300 : u, 1.0 / alpha);
            }
            double d = alpha - 1.0 / 3.0;
            double c = 1.0 / Math.Sqrt(9.0 * d);
            while (true)
            {
                double x, v;
                do
                {
                    x = rng.NextGaussian();
                    v = 1.0 + c * x;
                } while (v <= 0);
                v = v * v * v;
                double u = rng.NextDouble();
                if (u < 1.0 - 0.0331 * x * x * x * x) return d * v;
                if (Math.Log(u) < 0.5 * x * x + d * (1.0 - v + Math.Log(v))) return d * v;
            }
        }

        /// <summary>対称 Dirichlet(alpha) を destination に書き込む。</summary>
        public static void NextDirichlet(this IRng rng, double alpha, Span<float> destination)
        {
            double sum = 0;
            for (int i = 0; i < destination.Length; i++)
            {
                double g = rng.NextGamma(alpha);
                destination[i] = (float)g;
                sum += g;
            }
            if (sum <= 0)
            {
                float u = 1f / destination.Length;
                for (int i = 0; i < destination.Length; i++) destination[i] = u;
                return;
            }
            for (int i = 0; i < destination.Length; i++) destination[i] = (float)(destination[i] / sum);
        }

        /// <summary>Fisher-Yates シャッフル。</summary>
        public static void Shuffle<T>(this IRng rng, Span<T> items)
        {
            for (int i = items.Length - 1; i > 0; i--)
            {
                int j = rng.NextInt(i + 1);
                T tmp = items[i];
                items[i] = items[j];
                items[j] = tmp;
            }
        }
    }
}
