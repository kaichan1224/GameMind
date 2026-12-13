namespace GameMind.Neural
{
    /// <summary>
    /// 行列積を肩代わりする計算装置（GPU など）。<see cref="Gemm.Accelerator"/> に設定すると、大きな行列積がここに渡る。
    /// <para>
    /// 配列はすべて行優先で、C[M,N] = (accumulate ? C : 0) + op(A) · op(B)。op(A) は transA なら A[K,M] の転置、そうでなければ A[M,K]。
    /// op(B) は transB なら B[N,K] の転置、そうでなければ B[K,N]。範囲の検査は呼び出し側（<see cref="Gemm"/>）が済ませている。
    /// </para>
    /// <para>
    /// 複数のスレッドから同時に呼ばれることがある（自己対戦のワーカー、Parallel.For）。実装はスレッド安全にする。
    /// 計算できないとき（装置が失われた、大きすぎる）は false を返せば CPU で計算する。
    /// </para>
    /// </summary>
    public interface IGemmAccelerator
    {
        /// <summary>装置の名前（ログ・表示用。例："Metal: Apple M2"）。</summary>
        string Name { get; }

        /// <summary>行列積を計算する。計算したら true、CPU に任せるなら false（c は変えない）。</summary>
        bool TryMatMul(float[] a, int aOffset, bool transA, float[] b, int bOffset, bool transB, float[] c, int cOffset,
            int m, int k, int n, bool accumulate);
    }
}
