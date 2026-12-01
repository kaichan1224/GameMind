using System.Numerics;

namespace GameMind.Neural
{
    /// <summary>
    /// 活性化関数用の速い近似。MathF.Tanh は 1 要素ずつの呼び出しになり、バッチ推論で GELU が行列積より重くなるため、
    /// tanh を連分数の [9/8] Padé 近似（|x| ≤ 9 でクランプ、最大誤差 6.8e-6）で計算し、<see cref="Vector{T}"/> で並列化する。
    /// スカラー版とベクトル版は同じ式・同じ演算順なので同じ値になる。
    /// </summary>
    public static class FastMath
    {
        private const float Clamp = 9f;
        private const float P0 = 34459425f, P1 = 4729725f, P2 = 135135f, P3 = 990f;
        private const float Q0 = 34459425f, Q1 = 16216200f, Q2 = 945945f, Q3 = 13860f, Q4 = 45f;

        /// <summary>tanh の近似（最大絶対誤差 6.8e-6）。</summary>
        public static float Tanh(float x)
        {
            if (x > Clamp) x = Clamp;
            else if (x < -Clamp) x = -Clamp;
            float x2 = x * x;
            float p = x * (P0 + x2 * (P1 + x2 * (P2 + x2 * (P3 + x2))));
            float q = Q0 + x2 * (Q1 + x2 * (Q2 + x2 * (Q3 + x2 * Q4)));
            float t = p / q;
            if (t > 1f) t = 1f;
            else if (t < -1f) t = -1f;
            return t;
        }

        /// <summary>シグモイド 1 / (1 + e^-x) の近似（0.5 + 0.5·tanh(x/2)）。</summary>
        public static float Sigmoid(float x) => 0.5f + 0.5f * Tanh(0.5f * x);

        /// <summary>tanh の近似のベクトル版。</summary>
        public static Vector<float> Tanh(Vector<float> x)
        {
            var c = new Vector<float>(Clamp);
            x = Vector.Min(Vector.Max(x, -c), c);
            var x2 = x * x;
            var p = x * (new Vector<float>(P0) + x2 * (new Vector<float>(P1) + x2 * (new Vector<float>(P2) + x2 * (new Vector<float>(P3) + x2))));
            var q = new Vector<float>(Q0) + x2 * (new Vector<float>(Q1) + x2 * (new Vector<float>(Q2) + x2 * (new Vector<float>(Q3) + x2 * new Vector<float>(Q4))));
            var one = Vector<float>.One;
            return Vector.Min(Vector.Max(p / q, -one), one);
        }
    }
}
