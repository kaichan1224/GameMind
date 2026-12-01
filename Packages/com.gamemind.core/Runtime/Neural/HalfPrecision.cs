using System;

namespace GameMind.Neural
{
    /// <summary>
    /// IEEE 754 半精度（fp16）と float の変換。netstandard2.1 には System.Half がないため自前で実装する。
    /// 丸めは最近接偶数、範囲外は ±∞、非正規化数と NaN も扱う。
    /// </summary>
    public static class HalfPrecision
    {
        /// <summary>float を fp16 のビット列にする。</summary>
        public static ushort FromFloat(float value)
        {
            uint f = (uint)BitConverter.SingleToInt32Bits(value);
            uint sign = (f >> 16) & 0x8000u;
            int exp = (int)((f >> 23) & 0xFF);
            uint mant = f & 0x7FFFFFu;
            if (exp == 0xFF) return (ushort)(sign | 0x7C00u | (mant != 0 ? 0x200u : 0u)); // Inf / NaN
            int e = exp - 127 + 15;
            if (e >= 0x1F) return (ushort)(sign | 0x7C00u); // オーバーフロー → ∞
            if (e <= 0)
            {
                // 非正規化数（または 0）
                if (e < -10) return (ushort)sign;
                mant |= 0x800000u;
                int shift = 14 - e;
                uint half = mant >> shift;
                uint rem = mant & ((1u << shift) - 1);
                uint mid = 1u << (shift - 1);
                if (rem > mid || (rem == mid && (half & 1) != 0)) half++;
                return (ushort)(sign | half);
            }
            uint h = sign | ((uint)e << 10) | (mant >> 13);
            uint r = mant & 0x1FFFu;
            if (r > 0x1000u || (r == 0x1000u && (h & 1) != 0)) h++; // 繰り上がりで指数も正しく進む
            return (ushort)h;
        }

        /// <summary>fp16 のビット列を float にする。</summary>
        public static float ToFloat(ushort bits)
        {
            uint sign = (uint)(bits & 0x8000) << 16;
            int exp = (bits >> 10) & 0x1F;
            uint mant = (uint)(bits & 0x3FF);
            uint f;
            if (exp == 0)
            {
                if (mant == 0) f = sign;
                else
                {
                    // 非正規化数を正規化する
                    int e = -1;
                    do
                    {
                        e++;
                        mant <<= 1;
                    } while ((mant & 0x400) == 0);
                    f = sign | (uint)(127 - 15 - e << 23) | ((mant & 0x3FF) << 13);
                }
            }
            else if (exp == 0x1F) f = sign | 0x7F800000u | (mant << 13);
            else f = sign | (uint)(exp - 15 + 127) << 23 | (mant << 13);
            return BitConverter.Int32BitsToSingle((int)f);
        }
    }
}
