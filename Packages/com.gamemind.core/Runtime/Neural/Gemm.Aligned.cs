using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GameMind.Neural
{
    public static partial class Gemm
    {
        /// <summary>
        /// MethodImplOptions.AggressiveOptimization（値 512）。netstandard2.1 の列挙には名前がないが、.NET の実行時はこのビットを見て
        /// 段階的コンパイル（最初は最適化なしの Tier0）を飛ばし、最初から最適化した機械語にする。Mono・IL2CPP は無視する。
        /// </summary>
        internal const MethodImplOptions Hot = (MethodImplOptions)512;

        /// <summary>ARM64（SIMD レジスタ 32 本）なら 4 行 × 4 ベクトル、それ以外は 4 行 × 2 ベクトルのカーネルを使う。</summary>
        private static readonly bool WideKernel = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

        /// <summary>N がベクトル幅の倍数のときの経路。B と C を Span&lt;Vector&lt;float&gt;&gt; として読み書きする。</summary>
        [MethodImpl(Hot)]
        private static void RunAligned(float[] a, int aOff, float[] b, int bOff, float[] c, int cOff, int k, int n, int r0, int r1, int c0, int c1)
        {
            int V = Vector<float>.Count;
            int nv = n / V;
            var bv = MemoryMarshal.Cast<float, Vector<float>>(new Span<float>(b, bOff, k * n));
            var cv = MemoryMarshal.Cast<float, Vector<float>>(new Span<float>(c, cOff, (r1 > 0 ? r1 : 1) * n));
            int v0 = c0 / V, v1 = c1 / V;
            int rows4End = r0 + ((r1 - r0) & ~3);
            for (int k0 = 0; k0 < k; k0 += KBlock)
            {
                int k1 = Math.Min(k, k0 + KBlock);
                if (rows4End > r0)
                {
                    int j = v0;
                    if (WideKernel)
                    {
                        for (; j + 4 <= v1; j += 4)
                            for (int i = r0; i < rows4End; i += 4) Kernel4x4(a, aOff, k, bv, cv, nv, i, j, k0, k1);
                    }
                    for (; j + 2 <= v1; j += 2)
                        for (int i = r0; i < rows4End; i += 4) Kernel4x2(a, aOff, k, bv, cv, nv, i, j, k0, k1);
                    for (; j < v1; j++)
                        for (int i = r0; i < rows4End; i += 4) Kernel4x1(a, aOff, k, bv, cv, nv, i, j, k0, k1);
                }
                for (int i = rows4End; i < r1; i++) Row1Aligned(a, aOff + i * k, bv, cv, nv, i, v0, v1, k0, k1);
            }
        }

        [MethodImpl(Hot)]
        private static void Kernel4x4(float[] a, int aOff, int k, Span<Vector<float>> bv, Span<Vector<float>> cv, int nv, int i, int j, int k0, int k1)
        {
            int c0 = i * nv + j, c1 = c0 + nv, c2 = c1 + nv, c3 = c2 + nv;
            var s00 = cv[c0]; var s01 = cv[c0 + 1]; var s02 = cv[c0 + 2]; var s03 = cv[c0 + 3];
            var s10 = cv[c1]; var s11 = cv[c1 + 1]; var s12 = cv[c1 + 2]; var s13 = cv[c1 + 3];
            var s20 = cv[c2]; var s21 = cv[c2 + 1]; var s22 = cv[c2 + 2]; var s23 = cv[c2 + 3];
            var s30 = cv[c3]; var s31 = cv[c3 + 1]; var s32 = cv[c3 + 2]; var s33 = cv[c3 + 3];
            int a0 = aOff + i * k, a1 = a0 + k, a2 = a1 + k, a3 = a2 + k;
            int bi = k0 * nv + j;
            for (int kk = k0; kk < k1; kk++, bi += nv)
            {
                var b0 = bv[bi]; var b1 = bv[bi + 1]; var b2 = bv[bi + 2]; var b3 = bv[bi + 3];
                var x = new Vector<float>(a[a0 + kk]);
                s00 += x * b0; s01 += x * b1; s02 += x * b2; s03 += x * b3;
                x = new Vector<float>(a[a1 + kk]);
                s10 += x * b0; s11 += x * b1; s12 += x * b2; s13 += x * b3;
                x = new Vector<float>(a[a2 + kk]);
                s20 += x * b0; s21 += x * b1; s22 += x * b2; s23 += x * b3;
                x = new Vector<float>(a[a3 + kk]);
                s30 += x * b0; s31 += x * b1; s32 += x * b2; s33 += x * b3;
            }
            cv[c0] = s00; cv[c0 + 1] = s01; cv[c0 + 2] = s02; cv[c0 + 3] = s03;
            cv[c1] = s10; cv[c1 + 1] = s11; cv[c1 + 2] = s12; cv[c1 + 3] = s13;
            cv[c2] = s20; cv[c2 + 1] = s21; cv[c2 + 2] = s22; cv[c2 + 3] = s23;
            cv[c3] = s30; cv[c3 + 1] = s31; cv[c3 + 2] = s32; cv[c3 + 3] = s33;
        }

        [MethodImpl(Hot)]
        private static void Kernel4x2(float[] a, int aOff, int k, Span<Vector<float>> bv, Span<Vector<float>> cv, int nv, int i, int j, int k0, int k1)
        {
            int c0 = i * nv + j, c1 = c0 + nv, c2 = c1 + nv, c3 = c2 + nv;
            var s00 = cv[c0]; var s01 = cv[c0 + 1];
            var s10 = cv[c1]; var s11 = cv[c1 + 1];
            var s20 = cv[c2]; var s21 = cv[c2 + 1];
            var s30 = cv[c3]; var s31 = cv[c3 + 1];
            int a0 = aOff + i * k, a1 = a0 + k, a2 = a1 + k, a3 = a2 + k;
            int bi = k0 * nv + j;
            for (int kk = k0; kk < k1; kk++, bi += nv)
            {
                var b0 = bv[bi]; var b1 = bv[bi + 1];
                var x = new Vector<float>(a[a0 + kk]);
                s00 += x * b0; s01 += x * b1;
                x = new Vector<float>(a[a1 + kk]);
                s10 += x * b0; s11 += x * b1;
                x = new Vector<float>(a[a2 + kk]);
                s20 += x * b0; s21 += x * b1;
                x = new Vector<float>(a[a3 + kk]);
                s30 += x * b0; s31 += x * b1;
            }
            cv[c0] = s00; cv[c0 + 1] = s01;
            cv[c1] = s10; cv[c1 + 1] = s11;
            cv[c2] = s20; cv[c2 + 1] = s21;
            cv[c3] = s30; cv[c3 + 1] = s31;
        }

        [MethodImpl(Hot)]
        private static void Kernel4x1(float[] a, int aOff, int k, Span<Vector<float>> bv, Span<Vector<float>> cv, int nv, int i, int j, int k0, int k1)
        {
            int c0 = i * nv + j, c1 = c0 + nv, c2 = c1 + nv, c3 = c2 + nv;
            var s0 = cv[c0]; var s1 = cv[c1]; var s2 = cv[c2]; var s3 = cv[c3];
            int a0 = aOff + i * k, a1 = a0 + k, a2 = a1 + k, a3 = a2 + k;
            int bi = k0 * nv + j;
            for (int kk = k0; kk < k1; kk++, bi += nv)
            {
                var b0 = bv[bi];
                s0 += new Vector<float>(a[a0 + kk]) * b0;
                s1 += new Vector<float>(a[a1 + kk]) * b0;
                s2 += new Vector<float>(a[a2 + kk]) * b0;
                s3 += new Vector<float>(a[a3 + kk]) * b0;
            }
            cv[c0] = s0; cv[c1] = s1; cv[c2] = s2; cv[c3] = s3;
        }

        /// <summary>1 行（行列ベクトル積）。4 ベクトル幅のパネルごとに 4 本の累積で K を走査する。</summary>
        [MethodImpl(Hot)]
        private static void Row1Aligned(float[] a, int ai, Span<Vector<float>> bv, Span<Vector<float>> cv, int nv, int i, int v0, int v1, int k0, int k1)
        {
            int ci = i * nv;
            int j = v0;
            for (; j + 4 <= v1; j += 4)
            {
                var s0 = cv[ci + j]; var s1 = cv[ci + j + 1]; var s2 = cv[ci + j + 2]; var s3 = cv[ci + j + 3];
                int bi = k0 * nv + j;
                for (int kk = k0; kk < k1; kk++, bi += nv)
                {
                    var x = new Vector<float>(a[ai + kk]);
                    s0 += x * bv[bi];
                    s1 += x * bv[bi + 1];
                    s2 += x * bv[bi + 2];
                    s3 += x * bv[bi + 3];
                }
                cv[ci + j] = s0; cv[ci + j + 1] = s1; cv[ci + j + 2] = s2; cv[ci + j + 3] = s3;
            }
            for (; j < v1; j++)
            {
                var s = cv[ci + j];
                int bi = k0 * nv + j;
                for (int kk = k0; kk < k1; kk++, bi += nv) s += new Vector<float>(a[ai + kk]) * bv[bi];
                cv[ci + j] = s;
            }
        }
    }
}
