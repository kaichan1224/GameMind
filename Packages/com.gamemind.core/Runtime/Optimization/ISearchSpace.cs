using System;

namespace GameMind.Optimization
{
    /// <summary>
    /// 探索する候補の空間。最適化のアルゴリズムは、この操作だけを使って候補を作る。
    /// <para>候補 T は値として扱う（作った候補を後から書き換えない）。<see cref="Neighbor"/> と <see cref="Crossover"/> は新しい候補を返す。</para>
    /// <para>用意している空間：数値の組（<see cref="VectorSpace"/>）、品目の組み合わせ（<see cref="CombinationSpace"/>）、
    /// 並び順（<see cref="PermutationSpace"/>）。自分のゲームの構造（デッキ＋技構成など）は、このインターフェースを実装して表す。</para>
    /// </summary>
    /// <typeparam name="T">候補の型。</typeparam>
    public interface ISearchSpace<T>
    {
        /// <summary>出発点（今の値・今の編成）。最適化の結果はこれと比べる。</summary>
        T Initial { get; }

        /// <summary>空間から一様に近い形で候補を 1 つ選ぶ。</summary>
        T Sample(IRng rng);

        /// <summary>
        /// candidate の近くの候補を作る。strength（0〜1）が大きいほど遠くまで動かす（数値なら正規化した幅、組み合わせなら入れ替える数）。
        /// candidate と同じ候補を返してもよいが、なるべく違う候補を返す。
        /// </summary>
        T Neighbor(T candidate, double strength, IRng rng);

        /// <summary>2 つの候補の性質を受け継いだ候補を作る（交叉）。</summary>
        T Crossover(T a, T b, IRng rng);

        /// <summary>候補を見分けるキー（同じ候補なら同じ文字列）。同じ候補を何度も評価しないために使う。</summary>
        string Key(T candidate);

        /// <summary>候補を人が読める形にする（結果の表示用）。</summary>
        string Describe(T candidate);
    }

    /// <summary>種（シード）の混ぜ合わせ。同じ入力なら同じ値になる（SplitMix64 の仕上げ）。</summary>
    public static class SeedMix
    {
        /// <summary>a と b から新しい種を作る。</summary>
        public static ulong Mix(ulong a, ulong b)
        {
            unchecked
            {
                ulong z = a + 0x9E3779B97F4A7C15UL * (b + 1);
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }
    }

    internal static class SpaceUtil
    {
        public static double Clamp01(double v) => v < 0 ? 0 : (v > 1 ? 1 : v);

        public static void CheckStrength(double strength)
        {
            if (double.IsNaN(strength) || strength < 0) throw new ArgumentOutOfRangeException(nameof(strength), "strength must be >= 0");
        }
    }
}
