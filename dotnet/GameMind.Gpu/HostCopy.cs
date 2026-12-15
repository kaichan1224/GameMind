using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace GameMind.Gpu
{
    /// <summary>
    /// managed の配列と GPU と共有するメモリの間の写し。大きいときは複数のスレッドで分けて写す
    /// （1 スレッドの memcpy ではメモリの帯域を使い切れず、学習の大きな行列では写す時間が計算と同じくらいかかるため）。
    /// </summary>
    internal static class HostCopy
    {
        /// <summary>この要素数以上なら分けて写す。</summary>
        private const int ParallelThreshold = 1 << 20;

        /// <summary>1 つの塊の要素数の下限。</summary>
        private const int ChunkMin = 1 << 18;

        public static void ToDevice(float[] src, int offset, IntPtr dst, int count)
        {
            if (count < ParallelThreshold)
            {
                Marshal.Copy(src, offset, dst, count);
                return;
            }
            int chunks = Chunks(count);
            int size = (count + chunks - 1) / chunks;
            Parallel.For(0, chunks, i =>
            {
                int start = i * size;
                int len = Math.Min(size, count - start);
                if (len > 0) Marshal.Copy(src, offset + start, dst + start * sizeof(float), len);
            });
        }

        public static void FromDevice(IntPtr src, float[] dst, int offset, int count)
        {
            if (count < ParallelThreshold)
            {
                Marshal.Copy(src, dst, offset, count);
                return;
            }
            int chunks = Chunks(count);
            int size = (count + chunks - 1) / chunks;
            Parallel.For(0, chunks, i =>
            {
                int start = i * size;
                int len = Math.Min(size, count - start);
                if (len > 0) Marshal.Copy(src + start * sizeof(float), dst, offset + start, len);
            });
        }

        private static int Chunks(int count) => Math.Max(1, Math.Min(Environment.ProcessorCount, count / ChunkMin));
    }
}
